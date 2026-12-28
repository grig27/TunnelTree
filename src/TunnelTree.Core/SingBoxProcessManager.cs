using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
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

    public string RuntimePreview(string profileId)
    {
        lock (_gate) return _sessions.TryGetValue(profileId, out var s) ? s.RuntimeJson : "";
    }

    public IReadOnlyList<SingBoxProcessInfo> GetAllStates()
    {
        lock (_gate) return _sessions.Values.Select(s => s.Info).ToArray();
    }

    public async Task StartAsync(string profileId, string enginePath, string configJson, CancellationToken cancellationToken = default, SingBoxRuntimeMode mode = SingBoxRuntimeMode.Proxy, bool enableDiagnostics = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        ArgumentException.ThrowIfNullOrWhiteSpace(enginePath);
        Session session;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_sessions.TryGetValue(profileId, out var old) && (!old.Finished.Task.IsCompleted || old.PendingProcess is not null))
                throw new InvalidOperationException($"Profile '{profileId}' already has an active session.");
            if (_sessions.Values.Any(s => (!s.Finished.Task.IsCompleted || s.PendingProcess is not null) &&
                (mode == SingBoxRuntimeMode.Tun || s.Mode == SingBoxRuntimeMode.Tun)))
                throw new InvalidOperationException("TUN is exclusive; stop all other profiles first.");
            session = new Session(profileId, cancellationToken, mode, enableDiagnostics);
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
                session.Info = new(info.ProfileId, SingBoxProcessState.Stopping, info.ProcessId, info.StartedAtUtc, info.ExitCode, null, session.Mode);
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
            await TerminateSessionAsync(session, retained).ConfigureAwait(false);
            int exit = retained.ExitCode;
            retained.Dispose();
            string? path;
            lock (_gate)
            {
                session.PendingProcess = null;
                session.Api = null;
                path = session.PendingPath;
                session.PendingPath = null;
                session.Info = new(session.Id, SingBoxProcessState.Stopped, null, session.Info.StartedAtUtc, exit, null, session.Mode);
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
            SingBoxRuntimePolicy.ValidateRuntimeConfig(config, session.Mode);
            if (session.Mode == SingBoxRuntimeMode.Tun)
            {
                if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("TUN runtime is currently supported on Windows only.");
                if (!SingBoxRuntimePolicy.HasTunPrivileges()) throw new InvalidOperationException("TUN requires administrator rights. Restart TunnelTree as administrator.");
            }
            if (session.EnableDiagnostics)
            {
                lock (_gate)
                {
                    session.Api = AllocateApi(config);
                    session.Api.Apply(config);
                }
                configJson = config.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact);
                session.Redact = SingBoxDiagnostics.CreateLogRedactor(config);
            }
            session.Traffic = new SingBoxTrafficAccumulator(config);
            session.RuntimeJson = SingBoxDiagnostics.Redact(config)!.ToJsonString(TunnelTree.Core.TunnelTreeJson.Indented);
            enginePath = Path.GetFullPath(enginePath);
            if (!File.Exists(enginePath)) throw new FileNotFoundException("sing-box executable was not found.", enginePath);
            session.EnginePath = enginePath;
            path = await WriteConfigAsync(configJson, session.Stop.Token).ConfigureAwait(false);
            Log(session, "manager", "Checking configuration...");
            var check = await RunCheckAsync(enginePath, path, session.Stop.Token).ConfigureAwait(false);
            session.Preflight = session.Redact($"ExitCode={check.ExitCode}\n{check.Output}\n{check.Error}");
            Log(session, "check", $"ExitCode={check.ExitCode}");
            if (!string.IsNullOrWhiteSpace(check.Output)) Log(session, "check/stdout", check.Output.Trim());
            if (!string.IsNullOrWhiteSpace(check.Error)) Log(session, "check/stderr", check.Error.Trim());
            if (check.ExitCode != 0) throw new InvalidOperationException($"sing-box check failed with ExitCode={check.ExitCode}.");
            session.Stop.Token.ThrowIfCancellationRequested();

            process = StartProcess(enginePath, "run", path, session.Mode == SingBoxRuntimeMode.Tun);
            started = DateTimeOffset.UtcNow;
            stdout = ReadStreamAsync(session, process.StandardOutput, "stdout");
            stderr = ReadStreamAsync(session, process.StandardError, "stderr");
            lock (_gate)
            {
                session.Stop.Token.ThrowIfCancellationRequested();
                session.RunningProcess = process;
                session.Info = new(session.Id, SingBoxProcessState.Running, process.Id, started, null, null, session.Mode);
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
                        await TerminateSessionAsync(session, process).ConfigureAwait(false);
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
                session.RunningProcess = null;
                if (retainedPid is null) session.Api = null;
                session.Info = new(session.Id, failure is null ? SingBoxProcessState.Stopped : SingBoxProcessState.Failed, retainedPid, started, exitCode, error, session.Mode);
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
    public async Task<SingBoxCheckResult> CheckAsync(string enginePath, string configJson, CancellationToken cancellationToken = default, SingBoxRuntimeMode mode = SingBoxRuntimeMode.Proxy)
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
            SingBoxRuntimePolicy.ValidateRuntimeConfig(config, mode);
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

    /// <summary>Read-only snapshot. API credentials are never returned or persisted in diagnostics.</summary>
    public async Task<SingBoxDiagnosticSnapshot> GetDiagnosticsAsync(string profileId, CancellationToken token = default,
        IReadOnlyList<string>? endpoints = null)
    {
        Session? session;
        SingBoxProcessInfo info;
        SingBoxApiAccess? api;
        Process? process;
        lock (_gate)
        {
            _sessions.TryGetValue(profileId, out session);
            info = session?.Info ?? new(profileId, SingBoxProcessState.Stopped, null, null, null, null);
            api = info.State == SingBoxProcessState.Running ? session?.Api : null;
            process = session?.RunningProcess ?? session?.PendingProcess;
        }
        var metrics = SingBoxLiveDiagnostics.ReadMetrics(process);
        var results = api is null ? Array.Empty<SingBoxApiSnapshot>() :
            await SingBoxLiveDiagnostics.QueryAsync(api, session!.Redact, token, endpoints).ConfigureAwait(false);
        return new(info, session?.EnginePath, api?.Port, metrics, session?.RuntimeJson ?? "",
            session?.Preflight ?? "", results, DateTimeOffset.UtcNow);
    }

    /// <summary>One lightweight, authenticated /connections sample; no display JSON or diagnostic fan-out.</summary>
    public async Task<SingBoxTrafficSnapshot> GetTrafficAsync(string profileId, CancellationToken token = default)
    {
        Session? session;
        SingBoxApiAccess? api;
        DateTimeOffset? started;
        lock (_gate)
        {
            _sessions.TryGetValue(profileId, out session);
            api = session?.Info.State == SingBoxProcessState.Running ? session.Api : null;
            started = session?.Info.StartedAtUtc;
        }
        SingBoxTrafficSnapshot Unavailable(string reason) => new(profileId, started, DateTimeOffset.UtcNow, null,
            new Dictionary<string, TrafficCounters>(), reason);
        if (api is null || session?.Traffic is null) return Unavailable("Traffic API unavailable.");
        await session.TrafficGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            string json = await SingBoxLiveDiagnostics.ReadEndpointAsync(api, "connections", false, token).ConfigureAwait(false);
            lock (_gate)
                if (!_sessions.TryGetValue(profileId, out var current) || !ReferenceEquals(current, session) ||
                    session.Info.State != SingBoxProcessState.Running)
                    return Unavailable("Session changed.");
            return session.Traffic.Apply(profileId, started, json, SingBoxTrafficAccumulator.MonotonicSeconds, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Unavailable("Traffic API timed out."); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or System.Text.Json.JsonException or InvalidOperationException)
        { return Unavailable("Traffic API unavailable: " + ex.GetType().Name); }
        finally { session.TrafficGate.Release(); }
    }

    private SingBoxApiAccess AllocateApi(JsonObject config)
    {
        var used = _sessions.Values.Where(s => s.Api is not null).Select(s => s.Api!.Port).ToHashSet();
        if (config["inbounds"] is JsonArray inbounds)
            foreach (var inbound in inbounds.OfType<JsonObject>())
                if (inbound["listen_port"] is JsonValue value && value.TryGetValue<int>(out int port)) used.Add(port);
        for (int i = 0; i < 10; i++)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                if (!used.Contains(port)) return new SingBoxApiAccess(port);
            }
            finally { listener.Stop(); }
        }
        throw new InvalidOperationException("Could not allocate a loopback diagnostics port.");
    }

    private async Task TerminateSessionAsync(Session session, Process process)
    {
        if (session.Mode == SingBoxRuntimeMode.Tun && !process.HasExited)
        {
            if (WindowsConsoleInterrupt.TrySend(process))
            {
                Log(session, "manager", "Requested graceful TUN shutdown (Ctrl+C).");
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); return; }
                catch (TimeoutException) { }
            }
            Log(session, "manager", "Graceful TUN shutdown unavailable; terminating owned process. Verify system routes and DNS.");
        }
        await TerminateAsync(process).ConfigureAwait(false);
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

    private static Process StartProcess(string enginePath, string command, string path, bool privateConsole = false)
    {
        var info = new ProcessStartInfo
        {
            FileName = enginePath, WorkingDirectory = Path.GetDirectoryName(enginePath)!,
            UseShellExecute = false, CreateNoWindow = !privateConsole, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true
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
        public SingBoxRuntimeMode Mode { get; }
        public bool EnableDiagnostics { get; }
        public SingBoxApiAccess? Api { get; set; }
        public SingBoxTrafficAccumulator? Traffic { get; set; }
        public SemaphoreSlim TrafficGate { get; } = new(1, 1);
        public Process? RunningProcess { get; set; }
        public string? EnginePath { get; set; }
        public string RuntimeJson { get; set; } = "";
        public string Preflight { get; set; } = "";
        public CancellationTokenSource Stop { get; }
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public SingBoxProcessInfo Info { get; set; }
        public Process? PendingProcess { get; set; }
        public string? PendingPath { get; set; }
        public SemaphoreSlim RetryGate { get; } = new(1, 1);
        public Func<string, string> Redact { get; set; } = s => s;
        public Session(string id, CancellationToken token, SingBoxRuntimeMode mode, bool enableDiagnostics)
        {
            Id = id;
            Mode = mode; EnableDiagnostics = enableDiagnostics;
            Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
            Info = new(id, SingBoxProcessState.Starting, null, null, null, null, mode);
        }
    }
}

public sealed record SingBoxCheckResult(int ExitCode, string Output, string Error);
