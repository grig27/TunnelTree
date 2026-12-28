using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R045Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var defaults = new ApplicationSettings();
        check(defaults.BaseSettings.Tun!.DnsMode == PrimaryDnsMode.System && defaults.BaseSettings.Tun.BootstrapDnsAutomatic,
            "New application settings use system DNS for both sources");
        var old = ApplicationSettings.TryRead(JsonNode.Parse("""
            {"version":2,"storageDirectory":"data","singBox":{"tun":{"dnsServer":"192.0.2.21","bootstrapDnsServer":"192.0.2.22"}}}
            """)!.AsObject());
        check(old.Succeeded && old.Settings!.BaseSettings.Tun!.DnsMode == PrimaryDnsMode.DefaultExit &&
            !old.Settings.BaseSettings.Tun.BootstrapDnsAutomatic && old.Settings.BaseSettings.Tun.DnsServer == "192.0.2.21",
            "Legacy explicit DNS remains manual with original routing semantics");
        var auto = new ApplicationSettings(baseSettings: new SingBoxBaseSettings(tun: new TunSettings(
            dnsMode: PrimaryDnsMode.System, bootstrapDnsAutomatic: true, monitorSystemDns: false)));
        var roundTrip = ApplicationSettings.TryRead(auto.WriteJson());
        check(roundTrip.Succeeded && roundTrip.Settings!.BaseSettings.Tun is
            { DnsMode: PrimaryDnsMode.System, BootstrapDnsAutomatic: true, MonitorSystemDns: false },
            "Automatic DNS preferences survive reflection-free JSON round-trip");
        var socks = new VpnConnection("socks", "Synthetic", "outbounds",
            new JsonObject { ["type"] = "socks", ["server"] = "127.0.0.1", ["server_port"] = 1080 });
        var profile = new VpnProfile("p1", "Profile", [new VpnNode("n1", socks.Id)]);
        var catalog = new Dictionary<string, VpnConnection> { [socks.Id] = socks };
        var firstNetwork = new SystemDnsSnapshot("Wi-Fi", ["192.0.2.53", "192.0.2.54"]);
        var secondNetwork = new SystemDnsSnapshot("Ethernet", ["198.51.100.53"]);
        JsonObject Build(SingBoxRuntimeMode mode, SystemDnsSnapshot dns, SingBoxBaseSettings? source = null,
            VpnProfile? selected = null, int port = 2080) =>
            SingBoxRuntimePolicy.BuildRuntime(selected ?? profile, catalog, source ?? auto.BaseSettings, port, mode, dns);
        var first = Build(SingBoxRuntimeMode.Tun, firstNetwork);
        var second = Build(SingBoxRuntimeMode.Tun, secondNetwork);
        check(first["dns"]!["servers"]![0]!["server"]!.ToString() == "192.0.2.53" &&
            first["dns"]!["servers"]![1]!["server"]!.ToString() == "192.0.2.53" &&
            first["dns"]!["servers"]![1]!["detour"] is null &&
            first["dns"]!["final"]!.ToString() == "tt-dns-direct" &&
            first["route"]!["final"]!.ToString() == SingBoxConfigBuilder.GetNodeTag("n1", socks.Id),
            "Automatic DNS goes directly without changing the configured VPN exit");
        check(second["dns"]!["servers"]![0]!["server"]!.ToString() == "198.51.100.53" &&
            second["dns"]!["servers"]![1]!["server"]!.ToString() == "198.51.100.53",
            "A new network changes both generated DNS addresses without modifying saved settings");
        check(Rejected(() => Build(SingBoxRuntimeMode.Tun, SystemDnsSnapshot.Empty)),
            "No network DNS fails explicitly instead of silently using a public server");
        check(Build(SingBoxRuntimeMode.Proxy, SystemDnsSnapshot.Empty)["dns"] is null,
            "Ordinary proxy configuration works offline without system DNS");
        var manual = new SingBoxBaseSettings(tun: new TunSettings(dnsServer: "203.0.113.53",
            bootstrapDnsAutomatic: true, dnsMode: PrimaryDnsMode.DefaultExit));
        var mixed = Build(SingBoxRuntimeMode.Tun, firstNetwork, manual);
        check(mixed["dns"]!["servers"]![0]!["server"]!.ToString() == "192.0.2.53" &&
            mixed["dns"]!["servers"]![1]!["server"]!.ToString() == "203.0.113.53" &&
            mixed["dns"]!["servers"]![1]!["detour"]!.ToString() == mixed["route"]!["final"]!.ToString(),
            "Automatic bootstrap and manual tunneled primary are independent");
        var direct = new SingBoxBaseSettings(tun: new TunSettings(dnsServer: "203.0.113.53",
            bootstrapDnsServer: "203.0.113.54", dnsMode: PrimaryDnsMode.Direct));
        var directConfig = Build(SingBoxRuntimeMode.Tun, SystemDnsSnapshot.Empty, direct);
        check(directConfig["dns"]!["servers"]![1]!["detour"] is null &&
            directConfig["dns"]!["servers"]![1]!["server"]!.ToString() == "203.0.113.53",
            "Manual direct primary remains independent of the VPN final");
        var tampered = (JsonObject)first.DeepClone();
        tampered["dns"]!["servers"]![1]!["detour"] = first["route"]!["final"]!.ToString();
        check(Rejected(() => SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered, SingBoxRuntimeMode.Tun)),
            "Direct DNS cannot acquire an unintended detour");

        var wg = new VpnConnection("wg", "Office", "endpoints", new JsonObject
        {
            ["type"] = "wireguard",
            ["private_key"] = Convert.ToBase64String(Enumerable.Repeat((byte)1, 32).ToArray()),
            ["address"] = new JsonArray("10.0.0.2/32"),
            ["peers"] = new JsonArray(new JsonObject
            {
                ["public_key"] = Convert.ToBase64String(Enumerable.Repeat((byte)2, 32).ToArray()),
                ["address"] = "192.0.2.10", ["port"] = 51820,
                ["allowed_ips"] = new JsonArray("192.168.1.0/24")
            }),
            [WireGuardIni.DnsMetadataField] = new JsonArray("192.168.1.21")
        });
        catalog[wg.Id] = wg;
        var split = new VpnProfile("split", "Office", [new VpnNode("office", wg.Id)],
            new VpnRoutingPlan(VpnRoutingPlan.Direct,
                [new VpnRouteGroup("Work", 10, true,
                    [new VpnRouteRule("domain_suffix", "ko.geo-office.ru", VpnRoutingPlan.NodeTarget("office"), 10)])]),
            dnsSource: VpnProfile.SplitDns);
        var splitConfig = Build(SingBoxRuntimeMode.Tun, firstNetwork, selected: split);
        var officeTag = SingBoxConfigBuilder.GetNodeTag("office", wg.Id);
        check(splitConfig["dns"]!["final"]!.ToString() == "tt-dns-direct" &&
            splitConfig["dns"]!["servers"]![2]!["server"]!.ToString() == "192.168.1.21" &&
            splitConfig["dns"]!["servers"]![2]!["detour"]!.ToString() == officeTag &&
            splitConfig["dns"]!["rules"]![0]!["server"]!.ToString() == splitConfig["dns"]!["servers"]![2]!["tag"]!.ToString(),
            "Split DNS uses the WG DNS only for the office domain and system DNS for other domains");

        var session = new RunningConfiguration(profile, catalog, "engine.exe", SingBoxRuntimeMode.Tun, 2080, 2080, first);
        check(session.Matches("engine.exe", 2080, first) && !session.Matches("engine.exe", 2080, second) &&
            !session.Matches("new-engine.exe", 2080, first) && !session.Matches("engine.exe", 2081, first),
            "Running snapshot detects changed effective DNS, engine and configured port");
        var before = session.CreateRuntimeJson();
        catalog[socks.Id] = new VpnConnection(socks.Id, "Renamed", socks.Section,
            new JsonObject { ["type"] = "socks", ["server"] = "127.0.0.1", ["server_port"] = 1081 });
        var changed = Build(SingBoxRuntimeMode.Tun, firstNetwork);
        check(!session.Matches("engine.exe", 2080, changed) && session.CreateRuntimeJson() == before &&
            session.Catalog[socks.Id].Name == "Synthetic" && session.Tags[SingBoxConfigBuilder.GetNodeTag("n1", socks.Id)] == "Synthetic",
            "Catalog edits do not mutate runtime JSON, tags or labels");
        catalog[socks.Id] = socks;
        check(session.Matches("engine.exe", 2080, Build(SingBoxRuntimeMode.Tun, firstNetwork)),
            "Reverting effective settings clears the pending-change comparison");
        var renamed = profile.WithName("New label");
        check(session.Matches("engine.exe", 2080, Build(SingBoxRuntimeMode.Tun, firstNetwork, selected: renamed)),
            "A profile rename does not require restarting a process");
        first["dns"]!["servers"]![0]!["server"] = "203.0.113.5";
        check(session.CreateRuntimeJson() == before, "Snapshot isolates the original generated configuration");

        string? engine = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? SingBoxProcessManagerTests.FindEnginePath();
        if (engine is null) { Console.WriteLine("SKIP: R045 pinned engine (not installed)"); return; }
        using var manager = new SingBoxProcessManager();
        foreach (var config in new[] { second, mixed, directConfig, splitConfig })
        {
            var result = manager.CheckAsync(engine, config.ToJsonString(), mode: SingBoxRuntimeMode.Tun).GetAwaiter().GetResult();
            if (result.ExitCode != 0) Console.WriteLine(result.Error);
            check(result.ExitCode == 0, "Pinned sing-box check accepts DNS source mode");
        }
    }

    private static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
