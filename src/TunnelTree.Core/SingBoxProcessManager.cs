using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TunnelTree.Core;

/// <summary>One owned sing-box process per active profile, with cancellation of preflight and run.</summary>
public sealed class SingBoxProcessManager : IDisposable, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly string _runtimeDirectory;
    private bool _disposed;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly HashSet<TaskCompletionSource> _checks = new();

    public SingBoxProcessManager(string? runtimeDirectory = null) =>
        _runtimeDirectory = runtimeDirectory ?? Path.Combine(Path.GetTempPath(), "TunnelTree", "runtime");

    public event EventHandler<SingBoxProcessInfo>? StateChanged;
    public event EventHandler<SingBoxLogEventArgs>? LogReceived;

    public SingBoxProcessInfo GetState(string profileId)
    {
        lock (_gate) return _sessions.TryGetValue(profileId, out var s) ? s.Info : new(profileId, SingBoxProcessState.Stopped, null, null, null, null);
    }

    public IReadOnlyList<SingBoxProcessInfo> GetAllStates()
    {
        lock (_gate) return _sessions.Values.Select(s => s.Info).ToArray();
    }

    public async Task StartAsync(string profileId, string enginePath, string configJson, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(enginePath);
        Session session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sessions.TryGetValue(profileId, out var old) && (!old.Finished.Task.IsCompleted || old.PendingProcess is not null))
                throw new InvalidOperationException($"Profile '{profileId}' already has an active session.");
            session = new Session(profileId, cancellationToken);
            _sessions[profileId] = session;
        }
        Notify(session);
        _ = RunSessionAsync(session, enginePath, configJson);
        await session.Ready.Task.ConfigureAwait(false);
    }

    public async Task StopAsync(string profileId, CancellationToken cancellationToken = default)
    {
        Session? session;
        lock (_gate) _sessions.TryGetValue(profileId, out session);
        if (session is not null) await StopSessionAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        Session[] sessions;
        lock (_gate) sessions = _sessions.Values.ToArray();
        await Task.WhenAll(sessions.Select(s => StopSessionAsync(s, cancellationToken))).ConfigureAwait(false);
    }

    private async Task StopSessionAsync(Session session, CancellationToken cancellationToken)
    {
        bool running;
        lock (_gate)
        {
            running = !session.Finished.Task.IsCompleted;
            if (running)
            {
                var info = session.Info;
                session.Info = new(info.ProfileId, SingBoxProcessState.Stopping, info.ProcessId, info.StartedAtUtc, info.ExitCode, null);
                session.Stop.Cancel();
            }
        }
        if (running)
        {
            Notify(session);
            await session.Finished.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        // If Windows refused termination, keep the actual process handle and try again.
        await session.RetryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Process? retained;
            lock (_gate) retained = session.PendingProcess;
            if (retained is null) return;
            await TerminateAsync(retained).ConfigureAwait(false);
            int exit = retained.ExitCode;
            retained.Dispose();
            string? path;
            lock (_gate)
            {
                session.PendingProcess = null;
                path = session.PendingPath;
                session.PendingPath = null;
                session.Info = new(session.Id, SingBoxProcessState.Stopped, null, session.Info.StartedAtUtc, exit, null);
            }
            if (path is not null) File.Delete(path);
            Notify(session);
            Log(session, "manager", "Retained process stopped.");
        }
        finally { session.RetryGate.Release(); }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        Task[] checks;
        lock (_gate)
        {
            _disposed = true; // reject new starts and checks
            _lifetime.Cancel();
            checks = _checks.Select(x => x.Task).ToArray();
        }
        await Task.WhenAll(StopAllAsync(), Task.WhenAll(checks)).ConfigureAwait(false);
    }

    private async Task RunSessionAsync(Session session, string enginePath, string configJson)
    {
        string? path = null;
        Process? process = null;
        Task? stdout = null, stderr = null;
        int? exitCode = null;
        Exception? failure = null;
        DateTimeOffset? started = null;
        int? retainedPid = null;
        try
        {
            var config = JsonNode.Parse(configJson) as JsonObject ?? throw new InvalidOperationException("Configuration must be a JSON object.");
            session.Redact = SingBoxDiagnostics.CreateLogRedactor(config);
            SingBoxRuntimePolicy.ValidateRuntimeConfig(config);
            enginePath = Path.GetFullPath(enginePath);
            if (!File.Exists(enginePath)) throw new FileNotFoundException("sing-box executable was not found.", enginePath);
            path = await WriteConfigAsync(configJson, session.Stop.Token).ConfigureAwait(false);
            Log(session, "manager", "Checking configuration...");
            var check = await RunCheckAsync(enginePath, path, session.Stop.Token).ConfigureAwait(false);
            Log(session, "check", $"ExitCode={check.ExitCode}");
            if (!string.IsNullOrWhiteSpace(check.Output)) Log(session, "check/stdout", check.Output.Trim());
            if (!string.IsNullOrWhiteSpace(check.Error)) Log(session, "check/stderr", check.Error.Trim());
            if (check.ExitCode != 0) throw new InvalidOperationException($"sing-box check failed with ExitCode={check.ExitCode}.");
            session.Stop.Token.ThrowIfCancellationRequested();

            process = StartProcess(enginePath, "run", path);
            started = DateTimeOffset.UtcNow;
            stdout = ReadStreamAsync(session, process.StandardOutput, "stdout");
            stderr = ReadStreamAsync(session, process.StandardError, "stderr");
            lock (_gate)
            {
                session.Stop.Token.ThrowIfCancellationRequested();
                session.Info = new(session.Id, SingBoxProcessState.Running, process.Id, started, null, null);
            }
            Notify(session);
            Log(session, "manager", $"Process started. PID={process.Id}; VPN connectivity is not yet verified.");
            session.Ready.TrySetResult();
            await process.WaitForExitAsync(session.Stop.Token).ConfigureAwait(false);
            exitCode = process.ExitCode;
            if (exitCode != 0) failure = new InvalidOperationException($"sing-box exited with code {exitCode}.");
        }
        catch (OperationCanceledException) when (session.Stop.IsCancellationRequested) { }
        catch (Exception ex) { failure = ex; }
        finally
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        Log(session, "manager", "Stopping owned process.");
                        await TerminateAsync(process).ConfigureAwait(false);
                    }
                    exitCode = process.ExitCode;
                    if (stdout is not null && stderr is not null)
                        await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failure ??= ex;
                    if (!process.HasExited)
                    {
                        retainedPid = process.Id;
                        lock (_gate) { session.PendingProcess = process; session.PendingPath = path; }
                        path = null;
                    }
                }
                finally { if (retainedPid is null) process.Dispose(); }
            }
            if (path is not null)
            {
                try { File.Delete(path); }
                catch (Exception ex) { failure ??= ex; Log(session, "manager", "Could not delete temporary config: " + ex.Message); }
            }
            string? error = failure is null ? null : session.Redact(failure.Message);
            if (error is not null) Log(session, "manager", error);
            lock (_gate)
            {
                session.Info = new(session.Id, failure is null ? SingBoxProcessState.Stopped : SingBoxProcessState.Failed, retainedPid, started, exitCode, error);
                if (failure is not null) session.Ready.TrySetException(new InvalidOperationException(error));
                else session.Ready.TrySetCanceled();
                session.Finished.TrySetResult();
                session.Stop.Dispose();
            }
            Notify(session);
            Log(session, "manager", $"Session ended. ExitCode={exitCode?.ToString() ?? "n/a"}.");
        }
    }

    /// <summary>Same preflight as StartAsync, with timeout and redacted stdout/stderr.</summary>
    public async Task<SingBoxCheckResult> CheckAsync(string enginePath, string configJson, CancellationToken cancellationToken = default)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenSource linked;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            _checks.Add(finished);
        }
        string? path = null;
        try
        {
            var config = JsonNode.Parse(configJson) as JsonObject ?? throw new InvalidOperationException("Invalid configuration.");
            SingBoxRuntimePolicy.ValidateRuntimeConfig(config);
            var redact = SingBoxDiagnostics.CreateLogRedactor(config);
            path = await WriteConfigAsync(configJson, linked.Token).ConfigureAwait(false);
            var result = await RunCheckAsync(Path.GetFullPath(enginePath), path, linked.Token).ConfigureAwait(false);
            return new(result.ExitCode, redact(result.Output), redact(result.Error));
        }
        finally
        {
            try { if (path is not null) File.Delete(path); }
            finally
            {
                linked.Dispose();
                lock (_gate) { _checks.Remove(finished); finished.TrySetResult(); }
            }
        }
    }

    private async Task<string> WriteConfigAsync(string json, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_runtimeDirectory);
        string path = Path.Combine(_runtimeDirectory, "config-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var stream = new FileStream(path, options);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(json), cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return path;
        }
        catch { File.Delete(path); throw; }
    }

    private static Process StartProcess(string enginePath, string command, string path)
    {
        var info = new ProcessStartInfo
        {
            FileName = enginePath, WorkingDirectory = Path.GetDirectoryName(enginePath)!,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add(command);
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(path);
        var process = new Process { StartInfo = info };
        try { if (!process.Start()) throw new InvalidOperationException("Could not start sing-box."); return process; }
        catch { process.Dispose(); throw; }
    }

    private static async Task<SingBoxCheckResult> RunCheckAsync(string enginePath, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = StartProcess(enginePath, "check", path);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await TerminateAsync(process).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("sing-box check timed out.");
        }
        return new(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static async Task TerminateAsync(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
    }

    private async Task ReadStreamAsync(Session session, StreamReader reader, string stream)
    {
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is string line) Log(session, stream, line);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    // Subscriber failures must not interrupt process cleanup.
    private void Log(Session s, string stream, string line)
    {
        try { LogReceived?.Invoke(this, new SingBoxLogEventArgs(s.Id, stream, s.Redact(line))); } catch { }
    }
    private void Notify(Session s)
    {
        SingBoxProcessInfo info;
        lock (_gate) info = s.Info;
        try { StateChanged?.Invoke(this, info); } catch { }
    }

    private sealed class Session
    {
        public string Id { get; }
        public CancellationTokenSource Stop { get; }
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SingBoxProcessInfo Info { get; set; }
        public Process? PendingProcess { get; set; }
        public string? PendingPath { get; set; }
        public SemaphoreSlim RetryGate { get; } = new(1, 1);
        public Func<string, string> Redact { get; set; } = s => s;
        public Session(string id, CancellationToken token)
        {
            Id = id;
            Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            Info = new(id, SingBoxProcessState.Starting, null, null, null, null);
        }
    }
}

public sealed record SingBoxCheckResult(int ExitCode, string Output, string Error);
