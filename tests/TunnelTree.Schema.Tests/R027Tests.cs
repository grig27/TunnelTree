using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R027Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var settings = new SingBoxBaseSettings(tun: new TunSettings(dnsServer: "192.0.2.53", bootstrapDnsServer: "192.0.2.54"));
        VpnConnection direct = new("direct", "Direct", "outbounds", new JsonObject { ["type"] = "direct" });
        VpnConnection socks = new("socks", "Synthetic SOCKS", "outbounds",
            new JsonObject { ["type"] = "socks", ["server"] = "127.0.0.1", ["server_port"] = 1080 });
        var single = new VpnProfile("p1", "Single direct", new[] { new VpnNode("direct-node", direct.Id) });
        var shared = new VpnProfile("p2", "Explicit direct",
            new[] { new VpnNode("socks-node", socks.Id) }, new VpnRoutingPlan(VpnRoutingPlan.Direct,
            new[] { new VpnRouteGroup("Proxy", 10, true, new[] {
                new VpnRouteRule("domain_suffix", "example.test", VpnRoutingPlan.NodeTarget("socks-node")) }) }));
        var tunneled = new VpnProfile("p3", "SOCKS final", new[] { new VpnNode("socks-node", socks.Id) });
        var catalog = new Dictionary<string, VpnConnection> { [direct.Id] = direct, [socks.Id] = socks };
        JsonObject Build(VpnProfile profile) =>
            SingBoxRuntimePolicy.BuildRuntime(profile, catalog, settings, 2080, SingBoxRuntimeMode.Tun);
        static JsonObject Remote(JsonObject config) => config["dns"]!["servers"]![1]!.AsObject();

        var singleConfig = Build(single);
        var sharedConfig = Build(shared);
        var vpnConfig = Build(tunneled);
        check(!Remote(singleConfig).ContainsKey("detour") && Remote(singleConfig)["server"]!.ToString() == "192.0.2.53" &&
              singleConfig["dns"]!["final"]!.ToString() == "tt-dns-tunnel",
            "A direct leaf uses the configured primary DNS directly, not the bootstrap DNS");
        check(!Remote(sharedConfig).ContainsKey("detour") && sharedConfig["route"]!["final"]!.ToString() == VpnRoutingPlan.DirectTag &&
              sharedConfig["dns"]!["reverse_mapping"]!.GetValue<bool>() &&
              sharedConfig["route"]!["rules"]![2]!["outbound"]!.ToString() == SingBoxConfigBuilder.GetNodeTag("socks-node", socks.Id),
            "Explicit Direct and a proxy domain rule keep routing and reverse mapping without a DNS detour");
        check(Remote(vpnConfig)["detour"]!.ToString() == vpnConfig["route"]!["final"]!.ToString() &&
              vpnConfig["dns"]!["servers"]![0]!["detour"] is null &&
              vpnConfig["dns"]!["servers"]![0]!["server"]!.ToString() == "192.0.2.54",
            "VPN final retains its DNS detour; direct bootstrap stays separate");

        // Explicit defaults are also a potentially empty direct outbound. Configured socket options
        // must not be discarded: e.g. selecting a source IP must still constrain direct DNS.
        catalog[direct.Id] = new VpnConnection(direct.Id, direct.Name, direct.Section, new JsonObject
        {
            ["type"] = "direct", ["bind_interface"] = "", ["reuse_addr"] = false, ["connect_timeout"] = "0s",
            ["udp_fragment"] = null
        });
        var defaultsConfig = Build(single);
        check(!Remote(defaultsConfig).ContainsKey("detour") && Remote(defaultsConfig)["udp_fragment"]!.GetValue<bool>(),
            "Explicit zero/default direct options do not recreate an empty-direct detour");
        catalog[direct.Id] = new VpnConnection(direct.Id, direct.Name, direct.Section, new JsonObject
        {
            ["type"] = "direct", ["inet4_bind_address"] = "127.0.0.1",
            ["connect_timeout"] = "2s", ["udp_fragment"] = false
        });
        var boundConfig = Build(single);
        check(!Remote(boundConfig).ContainsKey("detour") &&
              Remote(boundConfig)["inet4_bind_address"]!.ToString() == "127.0.0.1" &&
              Remote(boundConfig)["connect_timeout"]!.ToString() == "2s" &&
              !Remote(boundConfig)["udp_fragment"]!.GetValue<bool>(),
            "Direct DNS retains configured source binding, timeout and UDP fragmentation");
        check(catalog[direct.Id].Settings!["server"] is null && boundConfig["outbounds"]![0]!["server"] is null,
            "Building DNS does not modify the catalog or outbound options");

        var tampered = (JsonObject)sharedConfig.DeepClone();
        Remote(tampered)["detour"] = VpnRoutingPlan.DirectTag;
        check(Rejected(tampered), "Old empty-direct DNS detour is rejected by runtime validation");
        tampered = (JsonObject)vpnConfig.DeepClone();
        Remote(tampered).Remove("detour");
        check(Rejected(tampered), "Removing a VPN DNS detour is rejected, not a direct fallback");
        tampered = (JsonObject)boundConfig.DeepClone();
        Remote(tampered).Remove("inet4_bind_address");
        check(Rejected(tampered), "Removing the selected direct source binding is rejected");
        tampered = (JsonObject)singleConfig.DeepClone();
        Remote(tampered)["server_port"] = 5353;
        check(Rejected(tampered), "Unmanaged DNS transport options are rejected");
        tampered = (JsonObject)vpnConfig.DeepClone();
        tampered["dns"]!["servers"]![0]!["detour"] = vpnConfig["route"]!["final"]!.ToString();
        check(Rejected(tampered), "Bootstrap DNS must never inherit the VPN detour");

        string? engine = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? SingBoxProcessManagerTests.FindEnginePath();
        if (engine is null)
        {
            Console.WriteLine("SKIP: R027 real engine (no sing-box)");
            return;
        }
        engine = Path.GetFullPath(engine);
        string directory = Path.Combine(Path.GetTempPath(), "TunnelTree-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var manager = new SingBoxProcessManager(directory);
            foreach (var (config, name) in new[]
            {
                (singleConfig, "direct leaf"), (sharedConfig, "explicit Direct"), (vpnConfig, "VPN final"),
                (defaultsConfig, "direct with explicit defaults"), (boundConfig, "bound direct")
            })
            {
                var result = manager.CheckAsync(engine, config.ToJsonString(), mode: SingBoxRuntimeMode.Tun).GetAwaiter().GetResult();
                if (result.ExitCode != 0) Console.WriteLine(result.Error + " " + result.Output);
                check(result.ExitCode == 0, "Pinned sing-box check: " + name);
            }

            // check alone missed the bug. On the Windows CI runner actually start DNS transports,
            // without a TUN device, inbounds, system routes, external queries or real VPN servers.
            if (!OperatingSystem.IsWindows())
            {
                Console.WriteLine("SKIP: R027 DNS startup integration (Windows CI; sandbox Linux lacks netlink permission)");
                return;
            }
            var old = (JsonObject)sharedConfig.DeepClone();
            Remote(old).Remove("udp_fragment");
            Remote(old)["detour"] = VpnRoutingPlan.DirectTag;
            var failure = StartDns(engine, directory, old);
            check(!failure.Started && failure.Log.Contains("detour to an empty direct outbound makes no sense", StringComparison.Ordinal),
                "Real sing-box reproduces the original DNS startup error");
            foreach (var (config, name) in new[]
            {
                (singleConfig, "direct leaf"), (sharedConfig, "explicit Direct"), (vpnConfig, "VPN final"),
                (defaultsConfig, "direct with explicit defaults"), (boundConfig, "bound direct")
            })
            {
                var result = StartDns(engine, directory, config);
                if (!result.Started) Console.WriteLine(result.Log);
                check(result.Started, "Real sing-box starts DNS transport: " + name);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static bool Rejected(JsonObject config)
    {
        try { SingBoxRuntimePolicy.ValidateRuntimeConfig(config, SingBoxRuntimeMode.Tun); return false; }
        catch (InvalidOperationException) { return true; }
    }

    private static (bool Started, string Log) StartDns(string engine, string directory, JsonObject config)
    {
        var isolated = (JsonObject)config.DeepClone();
        isolated.Remove("inbounds");
        isolated["route"]!.AsObject().Remove("auto_detect_interface");
        isolated["route"]!.AsObject().Remove("rules");
        isolated["log"] = new JsonObject { ["level"] = "info" };
        string path = Path.Combine(directory, "dns-startup.json");
        File.WriteAllText(path, isolated.ToJsonString());
        var info = new ProcessStartInfo(engine)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("run"); info.ArgumentList.Add("-c"); info.ArgumentList.Add(path);
        var lines = new ConcurrentQueue<string>();
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lines.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lines.Enqueue(e.Data); };
        process.Start();
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var timer = Stopwatch.StartNew();
            while (!process.HasExited && timer.Elapsed < TimeSpan.FromSeconds(10) &&
                   !lines.Any(line => line.Contains("sing-box started", StringComparison.OrdinalIgnoreCase)))
                Thread.Sleep(20);
            bool started = !process.HasExited && lines.Any(line => line.Contains("sing-box started", StringComparison.OrdinalIgnoreCase));
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return (started, string.Join(Environment.NewLine, lines));
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
        }
    }
}
