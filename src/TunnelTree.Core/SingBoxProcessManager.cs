using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TunnelTree.Core;

/// <summary>
/// Owns sing-box processes started by TunnelTree: one process per active profile.
/// Does not attach to or terminate foreign VPN processes.
/// </summary>
public sealed class SingBoxProcessManager : IDisposable, IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly string _runtimeDirectory;
    private bool _disposed;

    public SingBoxProcessManager(string? runtimeDirectory = null)
    {
        _runtimeDirectory = string.IsNullOrWhiteSpace(runtimeDirectory)
            ? Path.Combine(Path.GetTempPath(), "TunnelTree", "runtime")
            : runtimeDirectory!;
    }

    public event EventHandler<SingBoxProcessInfo>? StateChanged;
    public event EventHandler<SingBoxLogEventArgs>? LogReceived;

    public SingBoxProcessInfo GetState(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("Profile id must not be empty.", nameof(profileId));

        lock (_gate)
        {
            if (_sessions.TryGetValue(profileId, out var session))
                return session.Snapshot();
        }

        return new SingBoxProcessInfo(profileId, SingBoxProcessState.Stopped, null, null, null, null);
    }

    public IReadOnlyList<SingBoxProcessInfo> GetAllStates()
    {
        lock (_gate)
        {
            var list = new List<SingBoxProcessInfo>(_sessions.Count);
            foreach (var session in _sessions.Values)
                list.Add(session.Snapshot());
            return list;
        }
    }

    public async Task StartAsync(string profileId, string enginePath, string configJson, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("Profile id must not be empty.", nameof(profileId));
        if (string.IsNullOrWhiteSpace(enginePath))
            throw new ArgumentException("Engine path must not be empty.", nameof(enginePath));
        if (configJson is null)
            throw new ArgumentNullException(nameof(configJson));

        Session session;
        lock (_gate)
        {
            if (_sessions.TryGetValue(profileId, out var existing) &&
                existing.State is SingBoxProcessState.Starting or SingBoxProcessState.Running or SingBoxProcessState.Stopping)
            {
                throw new InvalidOperationException($"Profile '{profileId}' already has an active sing-box process.");
            }

            session = new Session(profileId);
            _sessions[profileId] = session;
            session.SetState(SingBoxProcessState.Starting, null, null, null);
        }

        RaiseState(session);

        string? configPath = null;
        try
        {
            if (!File.Exists(enginePath))
                throw new FileNotFoundException("sing-box executable was not found.", enginePath);

            configPath = CreateConfigPath(profileId);
            session.ConfigPath = configPath;
            await WriteConfigAsync(configPath, configJson, cancellationToken).ConfigureAwait(false);

            var check = await RunEngineAsync(enginePath, new[] { "check", "-c", configPath }, cancellationToken).ConfigureAwait(false);
            AppendLog(session, "check", $"ExitCode={check.ExitCode}");
            if (!string.IsNullOrWhiteSpace(check.Output))
                AppendLog(session, "check", check.Output.Trim());
            if (!string.IsNullOrWhiteSpace(check.Error))
                AppendLog(session, "check", check.Error.Trim());

            if (check.ExitCode != 0)
                throw new InvalidOperationException($"sing-box check failed with ExitCode={check.ExitCode}.");

            cancellationToken.ThrowIfCancellationRequested();

            var process = StartRunProcess(enginePath, configPath);
            session.Process = process;
            session.StartedAtUtc = DateTimeOffset.UtcNow;
            session.ProcessId = process.Id;
            session.SetState(SingBoxProcessState.Running, process.Id, session.StartedAtUtc, null);
            RaiseState(session);
            AppendLog(session, "manager", $"Process started. PID={process.Id}. Running means the process is alive, not that VPN connectivity is confirmed.");

            session.ReaderCts = new CancellationTokenSource();
            _ = ReadStreamAsync(session, process.StandardOutput, "stdout", session.ReaderCts.Token);
            _ = ReadStreamAsync(session, process.StandardError, "stderr", session.ReaderCts.Token);
            _ = WatchExitAsync(session);
        }
        catch (Exception exception)
        {
            await FailStartAsync(session, exception).ConfigureAwait(false);
            throw;
        }
    }

    public async Task StopAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(profileId))
            throw new ArgumentException("Profile id must not be empty.", nameof(profileId));

        Session? session;
        lock (_gate)
        {
            _sessions.TryGetValue(profileId, out session);
        }

        if (session is null)
            return;

        await StopSessionAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        Session[] sessions;
        lock (_gate)
        {
            sessions = new Session[_sessions.Count];
            _sessions.Values.CopyTo(sessions, 0);
        }

        foreach (var session in sessions)
            await StopSessionAsync(session, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            StopAllAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort shutdown of owned processes.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            await StopAllAsync().ConfigureAwait(false);
        }
        catch
        {
            // Best-effort shutdown of owned processes.
        }
    }

    private async Task FailStartAsync(Session session, Exception exception)
    {
        session.LastError = exception.Message;
        session.SetState(SingBoxProcessState.Failed, session.ProcessId, session.StartedAtUtc, session.ExitCode);
        RaiseState(session);
        AppendLog(session, "manager", "Start failed: " + exception.Message);
        await CleanupProcessAsync(session).ConfigureAwait(false);
        DeleteConfig(session);
    }

    private async Task StopSessionAsync(Session session, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (session.State is SingBoxProcessState.Stopped)
                return;
            if (session.State is SingBoxProcessState.Stopping)
                return;
            session.SetState(SingBoxProcessState.Stopping, session.ProcessId, session.StartedAtUtc, session.ExitCode);
        }

        RaiseState(session);
        AppendLog(session, "manager", "Stopping owned sing-box process.");

        try
        {
            await CleanupProcessAsync(session, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            DeleteConfig(session);
            session.ProcessId = null;
            session.SetState(SingBoxProcessState.Stopped, null, session.StartedAtUtc, session.ExitCode);
            RaiseState(session);
            AppendLog(session, "manager", "Process stopped. Temporary configuration deleted.");
        }
    }

    private async Task WatchExitAsync(Session session)
    {
        var process = session.Process;
        if (process is null) return;

        try
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
        catch
        {
            return;
        }

        SingBoxProcessState stateAfterExit;
        lock (_gate)
        {
            session.ExitCode = SafeExitCode(process);
            if (session.State is SingBoxProcessState.Stopping or SingBoxProcessState.Stopped)
                return;

            stateAfterExit = session.ExitCode == 0 ? SingBoxProcessState.Stopped : SingBoxProcessState.Failed;
            if (stateAfterExit == SingBoxProcessState.Failed)
                session.LastError = $"sing-box exited unexpectedly with ExitCode={session.ExitCode}.";
            session.SetState(stateAfterExit, null, session.StartedAtUtc, session.ExitCode);
        }

        DeleteConfig(session);
        RaiseState(session);
        AppendLog(session, "manager", $"Process exited. ExitCode={session.ExitCode}.");
    }

    private async Task CleanupProcessAsync(Session session, CancellationToken cancellationToken = default)
    {
        var process = session.Process;
        session.ReaderCts?.Cancel();

        if (process is null)
            return;

        try
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                try
                {
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited)
                    {
                        try { process.Kill(entireProcessTree: true); } catch { /* already exited */ }
                    }
                }
            }

            session.ExitCode = SafeExitCode(process);
        }
        finally
        {
            try { process.Dispose(); } catch { /* ignore */ }
            session.Process = null;
        }
    }

    private Process StartRunProcess(string enginePath, string configPath)
    {
        var startInfo = CreateStartInfo(enginePath, new[] { "run", "-c", configPath });
        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
            throw new InvalidOperationException("Failed to start sing-box.");
        return process;
    }

    private static async Task<EngineRunResult> RunEngineAsync(string enginePath, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(enginePath, arguments);
        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("Failed to start sing-box.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return new EngineRunResult(process.ExitCode, stdout, stderr);
    }

    private static ProcessStartInfo CreateStartInfo(string enginePath, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = enginePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(enginePath) ?? Environment.CurrentDirectory
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private string CreateConfigPath(string profileId)
    {
        var directory = Path.Combine(_runtimeDirectory, Sanitize(profileId));
        Directory.CreateDirectory(directory);
        TryRestrictDirectory(directory);
        return Path.Combine(directory, "config-" + Guid.NewGuid().ToString("N") + ".json");
    }

    private static async Task WriteConfigAsync(string path, string configJson, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(configJson);
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        try { File.SetAttributes(path, FileAttributes.Temporary | FileAttributes.NotContentIndexed); } catch { /* best effort */ }
    }

    private static void TryRestrictDirectory(string directory)
    {
        try
        {
            var info = new DirectoryInfo(directory);
            info.Attributes |= FileAttributes.NotContentIndexed;
        }
        catch
        {
            // Directory hardening is best-effort; deletion after stop remains required.
        }
    }

    private void DeleteConfig(Session session)
    {
        var path = session.ConfigPath;
        session.ConfigPath = null;
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory) && Directory.GetFileSystemEntries(directory).Length == 0)
                Directory.Delete(directory);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private async Task ReadStreamAsync(Session session, StreamReader reader, string stream, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line is null)
                    break;
                AppendLog(session, stream, line);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void AppendLog(Session session, string stream, string line)
    {
        LogReceived?.Invoke(this, new SingBoxLogEventArgs(session.ProfileId, stream, line));
    }

    private void RaiseState(Session session)
    {
        StateChanged?.Invoke(this, session.Snapshot());
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(SingBoxProcessManager));
    }

    private static int? SafeExitCode(Process process)
    {
        try { return process.HasExited ? process.ExitCode : null; }
        catch { return null; }
    }

    private static string Sanitize(string profileId)
    {
        var buffer = new char[profileId.Length];
        for (int i = 0; i < profileId.Length; i++)
        {
            var c = profileId[i];
            buffer[i] = char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_';
        }
        return new string(buffer);
    }

    private sealed class Session
    {
        public Session(string profileId)
        {
            ProfileId = profileId;
        }

        public string ProfileId { get; }
        public SingBoxProcessState State { get; private set; } = SingBoxProcessState.Stopped;
        public int? ProcessId { get; set; }
        public DateTimeOffset? StartedAtUtc { get; set; }
        public int? ExitCode { get; set; }
        public string? LastError { get; set; }
        public string? ConfigPath { get; set; }
        public Process? Process { get; set; }
        public CancellationTokenSource? ReaderCts { get; set; }

        public void SetState(SingBoxProcessState state, int? processId, DateTimeOffset? startedAtUtc, int? exitCode)
        {
            State = state;
            ProcessId = processId;
            StartedAtUtc = startedAtUtc;
            ExitCode = exitCode;
        }

        public SingBoxProcessInfo Snapshot() =>
            new(ProfileId, State, ProcessId, StartedAtUtc, ExitCode, LastError);
    }

    private readonly record struct EngineRunResult(int ExitCode, string Output, string Error);
}
