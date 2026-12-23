using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class SingBoxProcessManagerTests
{
    public static int Run(Action<bool, string> check)
    {
        int passed = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL: {name}");
            passed++;
            Console.WriteLine($"PASS: {name}");
        }

        var loopback = SingBoxRuntimePolicy.CreateLoopbackOnlySettings(
            new SingBoxBaseSettings(
                localProxy: new LocalProxySettings(true, LocalProxyType.Socks, "0.0.0.0", 1080),
                systemProxy: new SystemProxySettings(true),
                tun: new TunSettings(true, "tun0", new[] { "10.0.0.1/24" }, 1420, true, true)));
        Check(loopback.LocalProxy is { Enabled: true } && loopback.LocalProxy.ListenAddress == "127.0.0.1", "Non-loopback listen address is forced to 127.0.0.1");
        Check(loopback.SystemProxy is { Enabled: false }, "System proxy disabled by first-stage policy");
        Check(loopback.Tun is { Enabled: false }, "TUN disabled by first-stage policy");
        Check(SingBoxRuntimePolicy.IsLoopbackListenAddress("127.0.0.1") && !SingBoxRuntimePolicy.IsLoopbackListenAddress("0.0.0.0"), "Loopback address check");

        var runtimeDir = Path.Combine(Path.GetTempPath(), "TunnelTree-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runtimeDir);

        using (var manager = new SingBoxProcessManager(runtimeDir))
        {
            var idle = manager.GetState("prof-idle");
            Check(idle.State == SingBoxProcessState.Stopped && idle.ProcessId is null, "Unknown profile starts Stopped");

            var missingEngineFailed = false;
            try
            {
                manager.StartAsync("prof-missing", Path.Combine(runtimeDir, "missing-sing-box.exe"), BuildLoopbackDirectConfig(2080)).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                missingEngineFailed = manager.GetState("prof-missing").State == SingBoxProcessState.Failed;
            }
            Check(missingEngineFailed, "Missing engine path sets Failed");
            Check(!HasConfigFiles(runtimeDir), "Missing engine does not leave a runtime config");
        }

        var enginePath = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? FindEnginePath();
        if (enginePath is null) { Console.WriteLine("SKIP: process integration (set TUNNELTREE_TEST_ENGINE or run Setup-SingBox.ps1)"); Directory.Delete(runtimeDir, true); return passed; }
        Check(enginePath is not null && File.Exists(enginePath), "Local sing-box 1.15.0-beta.4 is available for process tests");

        using (var manager = new SingBoxProcessManager(runtimeDir))
        {
            var invalidFailed = false;
            try
            {
                manager.StartAsync("prof-bad", enginePath!, "{ this is not json").GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                invalidFailed = manager.GetState("prof-bad").State == SingBoxProcessState.Failed;
            }
            Check(invalidFailed, "Invalid config fails check and sets Failed");
            Check(!HasConfigFiles(runtimeDir), "Failed check deletes temporary configuration");
        }

        Process? foreign = null;
        try
        {
            foreign = StartForeignProcess();
            Check(foreign is not null && !foreign.HasExited, "Foreign helper process started");

            using var manager = new SingBoxProcessManager(runtimeDir);
            var logs = 0;
            manager.LogReceived += (_, _) => Interlocked.Increment(ref logs);

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                try { manager.StartAsync("prof-cancelled", enginePath!, BuildLoopbackDirectConfig(GetFreeLoopbackPort()), cts.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
                Check(manager.GetState("prof-cancelled").State == SingBoxProcessState.Stopped && !HasConfigFiles(runtimeDir), "Cancelled start leaves no process or configuration");
            }
            // Cancel during the preflight rather than only testing an already-cancelled token.
            var pendingStart = manager.StartAsync("prof-start-stop", enginePath!, BuildLoopbackDirectConfig(GetFreeLoopbackPort()));
            manager.StopAsync("prof-start-stop").GetAwaiter().GetResult();
            try { pendingStart.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            Check(manager.GetState("prof-start-stop").State == SingBoxProcessState.Stopped && !HasConfigFiles(runtimeDir), "Stop during startup waits for cleanup");

            int port = GetFreeLoopbackPort();
            var config = BuildLoopbackDirectConfig(port);
            manager.StartAsync("prof-run", enginePath!, config, enableDiagnostics: true).GetAwaiter().GetResult();

            var running = manager.GetState("prof-run");
            Check(running.State == SingBoxProcessState.Running, "Valid loopback config reaches Running");
            Check(running.ProcessId is int pid && pid > 0, "Running state exposes PID");
            Check(running.StartedAtUtc is not null, "Running state exposes start time");
            Check(IsProcessAlive(running.ProcessId!.Value), "Owned sing-box process is alive");
            Check(WaitForPort(port), "Owned local proxy accepts loopback TCP");
            Check(HasConfigFiles(runtimeDir), "Temporary configuration exists while process is running");

            var snapshot = manager.GetDiagnosticsAsync("prof-run").GetAwaiter().GetResult();
            for (int attempt = 0; attempt < 4 && !System.Linq.Enumerable.Any(snapshot.Api, x => x.Endpoint == "version" && x.Succeeded); attempt++)
            {
                Thread.Sleep(250);
                snapshot = manager.GetDiagnosticsAsync("prof-run").GetAwaiter().GetResult();
            }
            Check(snapshot.ApiPort is not null && snapshot.Metrics?.WorkingSetBytes > 0 &&
                  System.Linq.Enumerable.Any(snapshot.Api, x => x.Endpoint == "version" && x.Succeeded) &&
                  System.Linq.Enumerable.Any(snapshot.Api, x => x.Endpoint == "connections" && x.Succeeded), "Authenticated Clash API and process metrics available");
            Check(snapshot.RuntimeJson.Contains("\"secret\": \"***\"") && snapshot.Preflight.Contains("ExitCode=0"),
                  "Runtime diagnostic snapshot masks the API secret and includes check");
            using (var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(4) })
            using (var response = http.GetAsync($"http://127.0.0.1:{snapshot.ApiPort}/version").GetAwaiter().GetResult())
                Check(response.StatusCode == HttpStatusCode.Unauthorized, "Clash API requires authentication");
            bool tunRejected = false;
            try { manager.StartAsync("tun-blocked", enginePath!, config, mode: SingBoxRuntimeMode.Tun).GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex) { tunRejected = ex.Message.Contains("exclusive", StringComparison.Ordinal); }
            Check(tunRejected, "TUN cannot start while a proxy profile is running");


            var duplicateRejected = false;
            try
            {
                manager.StartAsync("prof-run", enginePath!, config).GetAwaiter().GetResult();
            }
            catch (InvalidOperationException)
            {
                duplicateRejected = manager.GetState("prof-run").State == SingBoxProcessState.Running;
            }
            Check(duplicateRejected, "Second start of the same profile is rejected");

            WaitForLogs(() => Volatile.Read(ref logs) > 0, TimeSpan.FromSeconds(5));
            Check(Volatile.Read(ref logs) > 0, "Process logs are read asynchronously");

            manager.StopAsync("prof-run").GetAwaiter().GetResult();
            var stopped = manager.GetState("prof-run");
            Check(stopped.State == SingBoxProcessState.Stopped, "StopAsync returns Stopped");
            Check(!IsProcessAlive(running.ProcessId!.Value), "StopAsync ends the owned process");
            Check(!HasConfigFiles(runtimeDir), "StopAsync deletes temporary configuration");
            Check(foreign is not null && !foreign.HasExited, "StopAsync does not terminate a foreign process");

            int restartPort = GetFreeLoopbackPort();
            manager.StartAsync("prof-run", enginePath!, BuildLoopbackDirectConfig(restartPort)).GetAwaiter().GetResult();
            Check(WaitForPort(restartPort), "Restarted proxy accepts loopback TCP");
            var restarted = manager.GetState("prof-run");
            Check(restarted.State == SingBoxProcessState.Running, "Profile can start again after stop");
            int otherPort = GetFreeLoopbackPort();
            Check(otherPort != restartPort, "Second session uses distinct port");
            manager.StartAsync("prof-other", enginePath!, BuildLoopbackDirectConfig(otherPort)).GetAwaiter().GetResult();
            Check(WaitForPort(otherPort), "Second proxy accepts loopback TCP");
            Check(manager.GetState("prof-other").State == SingBoxProcessState.Running && manager.GetState("prof-run").State == SingBoxProcessState.Running, "Two profiles run independently");
            var otherPid = manager.GetState("prof-other").ProcessId!.Value;
            manager.StopAsync("prof-run").GetAwaiter().GetResult();
            Check(IsProcessAlive(otherPid), "Stopping first profile leaves second running");
            manager.Dispose();
            Check(!IsProcessAlive(otherPid), "Dispose stops owned process");
            Check(manager.GetState("prof-other").State == SingBoxProcessState.Stopped, "Dispose stops remaining session");
            Check(foreign is not null && !foreign.HasExited, "StopAllAsync does not terminate a foreign process");
            Check(!HasConfigFiles(runtimeDir), "StopAllAsync deletes temporary configuration");
        }
        finally
        {
            if (foreign is not null)
            {
                try
                {
                    if (!foreign.HasExited) foreign.Kill(entireProcessTree: true);
                }
                catch { /* test cleanup */ }
                foreign.Dispose();
            }

            try
            {
                if (Directory.Exists(runtimeDir))
                    Directory.Delete(runtimeDir, recursive: true);
            }
            catch { /* test cleanup */ }
        }

        return passed;
    }

    private static string BuildLoopbackDirectConfig(int port)
    {
        return $$"""
            {
              "log": { "level": "info", "timestamp": true },
              "inbounds": [
                { "type": "mixed", "tag": "mixed-in", "listen": "127.0.0.1", "listen_port": {{port}} }
              ],
              "outbounds": [
                { "type": "direct", "tag": "direct" }
              ]
            }
            """;
    }

    private static bool WaitForPort(int port)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(5))
        {
            using var client = new TcpClient();
            try { client.Connect(IPAddress.Loopback, port); return true; }
            catch (SocketException) { Thread.Sleep(50); }
        }
        return false;
    }

    private static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    internal static string? FindEnginePath()
    {
        var relative = Path.Combine("artifacts", "sing-box", "sing-box-1.15.0-beta.4-windows-amd64", "sing-box.exe");
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, relative);
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        var cwd = Path.Combine(Environment.CurrentDirectory, relative);
        return File.Exists(cwd) ? cwd : null;
    }

    private static bool HasConfigFiles(string runtimeDir)
    {
        if (!Directory.Exists(runtimeDir))
            return false;
        return Directory.GetFiles(runtimeDir, "config-*.json", SearchOption.AllDirectories).Length > 0;
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static Process? StartForeignProcess()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "ping",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(OperatingSystem.IsWindows() ? "-t" : "-i");
        if (!OperatingSystem.IsWindows()) startInfo.ArgumentList.Add("1");
        startInfo.ArgumentList.Add("127.0.0.1");
        return Process.Start(startInfo);
    }

    private static void WaitForLogs(Func<bool> condition, TimeSpan timeout)
    {
        var started = Stopwatch.StartNew();
        while (!condition() && started.Elapsed < timeout)
            Thread.Sleep(50);
    }
}
