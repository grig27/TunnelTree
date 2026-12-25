using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R032Tests
{
    internal static void Run(Action<bool, string> check)
    {
        using var schemaStream = typeof(TunnelTree.App.Models.SchemaEditorModel).Assembly
            .GetManifestResourceStream("TunnelTree.SingBox.Schema.json")!;
        using var schema = JsonDocument.Parse(schemaStream);
        var domainStrategy = schema.RootElement.GetProperty("$defs").GetProperty("DomainStrategy").GetProperty("enum")
            .EnumerateArray().Select(v => v.GetString()).ToArray();
        check(schema.RootElement.GetProperty("$defs").GetProperty("DNS").GetProperty("properties").GetProperty("strategy")
                .GetProperty("$ref").GetString() == "#/$defs/DomainStrategy",
            "Pinned schema dns.strategy references DomainStrategy");
        check(domainStrategy.Contains("prefer_ipv4") && domainStrategy.Contains("prefer_ipv6") &&
              domainStrategy.Contains("ipv4_only") && domainStrategy.Contains("ipv6_only"),
            "Pinned schema DomainStrategy includes the four explicit profile values");

        var tun = new TunSettings(true, "TT-Test", ["172.19.0.1/30", "fdfe:dcba:9876::1/126"], 1400, true, true, "9.9.9.9", "8.8.8.8");
        var settings = new SingBoxBaseSettings(localProxy: new LocalProxySettings(true), tun: tun);
        string Key(byte b) => Convert.ToBase64String(Enumerable.Repeat(b, 32).ToArray());
        var wgSettings = new JsonObject
        {
            ["type"] = "wireguard", ["private_key"] = Key(1), ["address"] = new JsonArray("10.0.0.2/32"),
            ["peers"] = new JsonArray(new JsonObject
            {
                ["public_key"] = Key(2), ["allowed_ips"] = new JsonArray("0.0.0.0/0"),
                ["address"] = "198.51.100.10", ["port"] = 51820
            })
        };
        var wg = new VpnConnection("wg", "WG", "endpoints", wgSettings);
        var catalog = new Dictionary<string, VpnConnection> { [wg.Id] = wg };
        var routing = new VpnRoutingPlan(VpnRoutingPlan.NodeTarget("wg-node"),
            [new VpnRouteGroup("Keep", 10, true, [new VpnRouteRule("ip_cidr", "192.168.2.0/24", VpnRoutingPlan.NodeTarget("wg-node"))])]);
        VpnProfile Profile(string? strategy) => new("p", "Strategy", [new VpnNode("wg-node", wg.Id)], routing, strategy);

        var legacyJson = new JsonObject
        {
            ["id"] = "legacy", ["name"] = "Legacy",
            ["nodes"] = new JsonArray(new JsonObject { ["id"] = "wg-node", ["connectionId"] = wg.Id })
        };
        var legacy = VpnProfileSerializer.TryRead(legacyJson);
        check(legacy.Succeeded && legacy.Profile?.DnsStrategy is null &&
              !VpnProfileSerializer.Write(legacy.Profile!).ContainsKey("dnsStrategy"),
            "Old profiles without dnsStrategy load as Default and omit the field on write");

        var stored = new TunnelTreeConfiguration(1, [wg], [Profile(DnsQueryStrategy.Ipv4Only)]);
        var storedJson = TunnelTreeConfigurationSerializer.Write(stored);
        var storedRead = TunnelTreeConfigurationSerializer.TryRead(storedJson);
        check(storedJson["profiles"]![0]!["dnsStrategy"]!.ToString() == DnsQueryStrategy.Ipv4Only &&
              storedRead.Succeeded && storedRead.Configuration!.Profiles[0].DnsStrategy == DnsQueryStrategy.Ipv4Only,
            "Profile DNS strategy round-trips through the portable catalog");
        var oldStore = TunnelTreeConfigurationSerializer.Write(new TunnelTreeConfiguration(1, [wg], [Profile(null)]));
        check(!oldStore["profiles"]![0]!.AsObject().ContainsKey("dnsStrategy") &&
              TunnelTreeConfigurationSerializer.TryRead(oldStore).Configuration!.Profiles[0].DnsStrategy is null,
            "Default strategy is omitted from stored profiles");
        var invalid = stored.WriteJson();
        invalid["profiles"]![0]!["dnsStrategy"] = "as_is";
        check(!TunnelTreeConfigurationSerializer.TryRead(invalid).Succeeded, "Unsupported stored DNS strategy is rejected");

        JsonObject Tun(string? strategy) =>
            SingBoxRuntimePolicy.BuildRuntime(Profile(strategy), catalog, settings, 2080, SingBoxRuntimeMode.Tun);
        var baseline = Tun(null);
        check(baseline["dns"] is JsonObject dns && !dns.ContainsKey("strategy"),
            "Default DNS strategy omits dns.strategy");
        foreach (string strategy in new[] { DnsQueryStrategy.PreferIpv4, DnsQueryStrategy.PreferIpv6, DnsQueryStrategy.Ipv4Only, DnsQueryStrategy.Ipv6Only })
        {
            var config = Tun(strategy);
            check(config["dns"]!["strategy"]!.ToString() == strategy, "TUN DNS emits strategy " + strategy);
            check(JsonNode.DeepEquals(config["inbounds"]![1]!["address"], baseline["inbounds"]![1]!["address"]) &&
                  config["inbounds"]![1]!["address"]!.AsArray().Count == 2,
                "DNS strategy " + strategy + " does not change TUN addresses");
            check(config["endpoints"]![0]!["private_key"]!.ToString() == Key(1) &&
                  config["endpoints"]![0]!["peers"]![0]!["address"]!.ToString() == "198.51.100.10",
                "DNS strategy " + strategy + " does not change WireGuard settings");
            check(config["route"]!["final"]!.ToString() == baseline["route"]!["final"]!.ToString() &&
                  JsonNode.DeepEquals(config["route"]!["rules"], baseline["route"]!["rules"]),
                "DNS strategy " + strategy + " does not change routing rules");
            SingBoxRuntimePolicy.ValidateRuntimeConfig(config, SingBoxRuntimeMode.Tun);
        }

        var proxy = SingBoxRuntimePolicy.BuildRuntime(Profile(DnsQueryStrategy.Ipv4Only), catalog, settings, 2080, SingBoxRuntimeMode.Proxy);
        check(proxy["dns"] is null, "Proxy runtime still has no DNS section");

        var tampered = (JsonObject)Tun(DnsQueryStrategy.PreferIpv4).DeepClone();
        tampered["dns"]!["strategy"] = "as_is";
        check(Rejected(tampered), "Runtime policy rejects unmanaged DNS strategy values");
        tampered = (JsonObject)baseline.DeepClone();
        tampered["dns"]!["strategy"] = "";
        check(Rejected(tampered), "Runtime policy rejects an empty DNS strategy");

        check(Profile(DnsQueryStrategy.Ipv4Only).WithName("Renamed").DnsStrategy == DnsQueryStrategy.Ipv4Only &&
              Profile(DnsQueryStrategy.Ipv4Only).WithRouting(null).DnsStrategy == DnsQueryStrategy.Ipv4Only,
            "Renaming a profile or replacing routing keeps DNS strategy");

        string? engine = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? SingBoxProcessManagerTests.FindEnginePath();
        if (engine is null)
        {
            Console.WriteLine("SKIP: R032 real engine (no sing-box)");
            return;
        }

        engine = Path.GetFullPath(engine);
        string directory = Path.Combine(Path.GetTempPath(), "TunnelTree-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var manager = new SingBoxProcessManager(directory);
            foreach (string? strategy in new string?[] { null, DnsQueryStrategy.PreferIpv4, DnsQueryStrategy.PreferIpv6, DnsQueryStrategy.Ipv4Only, DnsQueryStrategy.Ipv6Only })
            {
                var result = manager.CheckAsync(engine, Tun(strategy).ToJsonString(), mode: SingBoxRuntimeMode.Tun).GetAwaiter().GetResult();
                if (result.ExitCode != 0) Console.WriteLine(result.Error + " " + result.Output);
                check(result.ExitCode == 0, "Pinned sing-box check accepts DNS strategy " + (strategy ?? "Default"));
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static bool Rejected(JsonObject config)
    {
        try { SingBoxRuntimePolicy.ValidateRuntimeConfig(config, SingBoxRuntimeMode.Tun); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
