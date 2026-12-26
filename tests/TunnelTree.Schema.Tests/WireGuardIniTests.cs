using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class WireGuardIniTests
{
    public static void Run(Action<bool, string> check)
    {
        // Deliberately synthetic keys, never use a real configuration in tests.
        string Key(byte b) => Convert.ToBase64String(Enumerable.Repeat(b, 32).ToArray());
        string privateKey = Key(1), publicKey = Key(2), sharedKey = Key(3), secondKey = Key(4);
        string ini = $$"""
            # comment
            [Interface]
            PrivateKey = {{privateKey}}
            Address = 10.1.0.2/32
            Address = fd00::2/128
            MTU = 1420
            ListenPort = 51820

            [Peer]
            PublicKey = {{publicKey}}
            PresharedKey = {{sharedKey}}
            AllowedIPs = 0.0.0.0/0
            Endpoint = 127.0.0.1:51821
            PersistentKeepalive = 25

            [Peer]
            PublicKey = {{secondKey}}
            AllowedIPs = ::/0
            Endpoint = [::1]:51822
            PersistentKeepalive = off
            """;

        WireGuardIniDocument Parse(string text)
        {
            check(WireGuardIni.TryParse(text, out var document, out _), "WireGuard INI parsed");
            return document;
        }

        var document = Parse("\uFEFF" + ini.Replace("\n", "\r\n"));
        check(document.Peers.Count == 2, "WireGuard accepts multiple peers and CRLF/BOM");
        var result = WireGuardIni.Build(document);
        check(result.Succeeded && result.Warnings.Count == 0, "WireGuard valid document converts without warnings");
        var json = result.Settings!;
        var peers = json["peers"]!.AsArray();
        check(json["type"]!.ToString() == "wireguard" && json["private_key"]!.ToString() == privateKey,
            "WireGuard endpoint discriminator and key mapping");
        check(json["address"] is JsonArray addresses && addresses.Count == 2 && addresses[1]!.ToString() == "fd00::2/128",
            "WireGuard repeated addresses converted to dual-stack array");
        check(json["mtu"]!.GetValue<uint>() == 1420 && json["listen_port"]!.GetValue<uint>() == 51820,
            "WireGuard interface integers converted to JSON numbers");
        check(peers[0]!["address"]!.ToString() == "127.0.0.1" && peers[0]!["port"]!.GetValue<int>() == 51821 &&
              peers[0]!["pre_shared_key"]!.ToString() == sharedKey && peers[0]!["persistent_keepalive_interval"]!.GetValue<uint>() == 25,
            "WireGuard IPv4 endpoint, preshared key and keepalive mapping");
        check(peers[1]!["address"]!.ToString() == "::1" && peers[1]!["port"]!.GetValue<int>() == 51822 &&
              peers[1]!["persistent_keepalive_interval"]!.GetValue<uint>() == 0,
            "WireGuard bracketed IPv6 endpoint and off keepalive mapping");
        var formatted = WireGuardIni.FromSettings(json).Format();
        check(formatted.Contains("Endpoint = [::1]:51822", StringComparison.Ordinal) &&
              formatted.Contains("PrivateKey = " + privateKey, StringComparison.Ordinal), "WireGuard JSON exports standard INI including padded keys");
        var roundTrip = WireGuardIni.Build(Parse(formatted), json);
        check(roundTrip.Succeeded && JsonNode.DeepEquals(json, roundTrip.Settings), "WireGuard JSON -> INI -> JSON round-trip");

        var warningsDoc = Parse(ini.Replace("MTU = 1420", "MTU = 1420\nDNS = 1.1.1.1\nPostUp = secret-test-value\nPostUp = command"));
        var warned = WireGuardIni.Build(warningsDoc);
        check(warned.Succeeded && warned.Warnings.Count == 1 && warned.Warnings.Any(w => w.Contains("PostUp")) &&
              WireGuardIni.ReadDnsServers(warned.Settings!).SequenceEqual(new[] { "1.1.1.1" }) && !warned.Settings!.ContainsKey("dns"),
            "WireGuard DNS is retained separately; wg-quick hooks warn and are never executed");
        var dnsDocument = Parse(ini.Replace("MTU = 1420", "MTU = 1420\nDNS = 192.0.2.21\nDNS = 2001:db8::53"));
        var dnsResult = WireGuardIni.Build(dnsDocument);
        check(dnsResult.Succeeded && WireGuardIni.ReadDnsServers(dnsResult.Settings!).SequenceEqual(new[] { "192.0.2.21", "2001:db8::53" }),
            "WireGuard repeated DNS lines retain ordered IPv4 and IPv6 addresses");
        var dnsRoundTrip = WireGuardIni.Build(Parse(WireGuardIni.FromSettings(dnsResult.Settings).Format()), dnsResult.Settings);
        check(dnsRoundTrip.Succeeded && JsonNode.DeepEquals(dnsRoundTrip.Settings, dnsResult.Settings), "WireGuard DNS survives INI round-trip");
        var dnsCleared = WireGuardIni.FromSettings(dnsResult.Settings);
        dnsCleared.Interface["DNS"] = "";
        check(!WireGuardIni.Build(dnsCleared, dnsResult.Settings).Settings!.ContainsKey(WireGuardIni.DnsMetadataField), "Clearing DNS removes catalog metadata");
        check(!WireGuardIni.Build(Parse(ini.Replace("MTU = 1420", "MTU = 1420\nDNS = 127.0.0.1"))).Succeeded, "Invalid loopback WG DNS is rejected");
        check(!string.Join(" ", warned.Warnings).Contains("secret-test-value"), "WireGuard warnings redact imported values");

        var original = (JsonObject)json.DeepClone();
        original["on_demand"] = true;
        original["future_setting"] = new JsonObject { ["x"] = 42 };
        original["tag"] = "generated";
        original["detour"] = "generated-parent";
        original["peers"]![0]!["reserved"] = new JsonArray(1, 2, 3);
        original["peers"]![1]!["future_peer"] = true;
        var before = original.ToJsonString();
        var reordered = WireGuardIni.FromSettings(original);
        reordered.Peers.Reverse();
        reordered.Interface["MTU"] = "1280";
        var edited = WireGuardIni.Build(reordered, original);
        check(edited.Succeeded && edited.Settings!["on_demand"]!.GetValue<bool>() &&
              JsonNode.DeepEquals(edited.Settings["future_setting"], original["future_setting"]) &&
              edited.Settings["peers"]![0]!["future_peer"]!.GetValue<bool>() &&
              JsonNode.DeepEquals(edited.Settings["peers"]![1]!["reserved"], original["peers"]![0]!["reserved"]),
            "WireGuard preserves top-level extensions and matches extra peer fields by public key even if reordered");
        check(original.ToJsonString() == before && !edited.Settings!.ContainsKey("tag") && !edited.Settings.ContainsKey("detour"),
            "WireGuard conversion does not mutate original or import generated identity/routing fields");
        reordered.Peers.RemoveAt(0);
        check(WireGuardIni.Build(reordered, original).Warnings.Any(w => w.Contains("re-keyed")), "WireGuard warns when removed peer had extra settings");
        var noOptional = WireGuardIni.FromSettings(json);
        noOptional.Interface["ListenPort"] = "";
        noOptional.Peers[0]["PresharedKey"] = "";
        noOptional.Peers[0]["Endpoint"] = "";
        var cleared = WireGuardIni.Build(noOptional, json);
        check(cleared.Succeeded && !cleared.Settings!.ContainsKey("listen_port") &&
              !cleared.Settings["peers"]![0]!.AsObject().ContainsKey("pre_shared_key") &&
              !cleared.Settings["peers"]![0]!.AsObject().ContainsKey("port"), "WireGuard clearing optional mapped fields removes their old values");

        foreach (var (bad, description) in new[]
        {
            (ini.Replace(privateKey, "private-secret-test"), "invalid private key"),
            (ini.Replace("10.1.0.2/32", "10.1.0.2/33"), "invalid IPv4 prefix"),
            (ini.Replace("fd00::2/128", "fd00::2/129"), "invalid IPv6 prefix"),
            (ini.Replace("127.0.0.1:51821", "127.0.0.1:99999"), "invalid endpoint port"),
            (ini.Replace("[::1]:51822", "::1:51822"), "unbracketed IPv6 endpoint"),
            (ini.Replace("ListenPort = 51820", "ListenPort = -1"), "negative listen port"),
            (ini.Replace("PersistentKeepalive = 25", "PersistentKeepalive = 65536"), "invalid keepalive"),
            (ini.Replace(secondKey, publicKey), "duplicate peer")
        })
        {
            bool parsed = WireGuardIni.TryParse(bad, out var badDoc, out _);
            var rejected = WireGuardIni.Build(badDoc);
            check(parsed && !rejected.Succeeded && rejected.Settings is null, "WireGuard rejects " + description);
            check(!string.Join(" ", rejected.Errors).Contains("private-secret-test"), "WireGuard errors hide invalid key text");
        }
        check(!WireGuardIni.TryParse("[Peer]\nPrivateKey = private-secret-test", out _, out var syntaxErrors) &&
              !string.Join(" ", syntaxErrors).Contains("private-secret-test"), "WireGuard rejects malformed sections without revealing content");
        check(!WireGuardIni.TryParse(ini.Replace("MTU = 1420", "MTU = 1420\nMTU = 1280"), out _, out _),
            "WireGuard rejects ambiguous duplicate singleton fields");

        // Test actual generated endpoint through the existing catalog/profile builder and engine check.
        var connection = new VpnConnection("conn-test-wg", "WG test", "endpoints", json);
        var profile = new VpnProfile("profile-test-wg", "WG test", new[] { new VpnNode("node-test-wg", connection.Id) });
        var catalog = new Dictionary<string, VpnConnection> { [connection.Id] = connection };
        var runtime = SingBoxConfigBuilder.Build(profile, catalog, SingBoxRuntimePolicy.CreateLoopbackOnlySettings());
        check(runtime["endpoints"]![0]!["peers"]!.AsArray().Count == 2 &&
              runtime["route"]!["final"]!.ToString() == runtime["endpoints"]![0]!["tag"]!.ToString(),
            "WireGuard imported settings integrate with profile and generated route");
        var wgDnsSettings = (JsonObject)dnsResult.Settings!.DeepClone();
        wgDnsSettings["peers"]![0]!["address"] = "vpn.example.test";
        wgDnsSettings["peers"]![0]!["allowed_ips"] = new JsonArray("192.0.2.0/24");
        var dnsConnection = new VpnConnection(connection.Id, connection.Name, connection.Section, wgDnsSettings);
        catalog[connection.Id] = dnsConnection;
        string target = VpnRoutingPlan.NodeTarget("node-test-wg");
        string exitTag = SingBoxConfigBuilder.GetNodeTag("node-test-wg", connection.Id);
        var plan = new VpnRoutingPlan(VpnRoutingPlan.Direct,
            [new VpnRouteGroup("Rules", 10, true,
                [new VpnRouteRule("domain", "direct.example.test", VpnRoutingPlan.Direct, 10),
                 new VpnRouteRule("domain_suffix", "example.test", target, 20),
                 new VpnRouteRule("ip_cidr", "192.0.2.0/24", target, 30)])]);
        var routed = profile.WithRouting(plan);
        var source = new SingBoxBaseSettings(tun: new TunSettings(dnsServer: "198.51.100.53", bootstrapDnsServer: "198.51.100.54"));
        JsonObject Build(VpnProfile p, SingBoxRuntimeMode mode = SingBoxRuntimeMode.Tun) =>
            SingBoxRuntimePolicy.BuildRuntime(p, catalog, source, 2080, mode);
        var applicationDns = Build(routed);
        var selectedDns = Build(routed.WithDnsSource(target));
        var splitDns = Build(routed.WithDnsSource(VpnProfile.SplitDns));
        var chosenServer = selectedDns["dns"]!["servers"]![2]!;
        check(selectedDns["route"]!["final"]!.ToString() == VpnRoutingPlan.DirectTag &&
              selectedDns["dns"]!["final"]!.ToString() == chosenServer["tag"]!.ToString() &&
              chosenServer["server"]!.ToString() == "192.0.2.21" && chosenServer["detour"]!.ToString() == exitTag,
            "Selected WireGuard DNS routes through its node even when ordinary traffic final is Direct");
        check(selectedDns["dns"]!["servers"]![0]!["server"]!.ToString() == "198.51.100.54" &&
              selectedDns["dns"]!["servers"]![0]!["detour"] is null &&
              selectedDns["route"]!["default_domain_resolver"]!.ToString() == "tt-dns-bootstrap" &&
              selectedDns["endpoints"]![0]![WireGuardIni.DnsMetadataField] is null,
            "Bootstrap stays direct and WG metadata never reaches engine endpoint");
        check(applicationDns["dns"]!["servers"]!.AsArray().Count == 2 &&
              applicationDns["dns"]!["servers"]![1]!["server"]!.ToString() == "198.51.100.53" &&
              applicationDns["dns"]!["servers"]![1]!["detour"] is null,
            "Application DNS mode preserves previous routing and DNS policy");
        check(splitDns["dns"]!["final"]!.ToString() == "tt-dns-tunnel" &&
              splitDns["dns"]!["rules"]!.AsArray().Count == 2 &&
              splitDns["dns"]!["rules"]![0]!["server"]!.ToString() == "tt-dns-tunnel" &&
              splitDns["dns"]!["rules"]![1]!["server"]!.ToString() == chosenServer["tag"]!.ToString(),
            "Split DNS preserves domain rule precedence and excludes IP/process rules");
        check(JsonNode.DeepEquals(selectedDns["route"], applicationDns["route"]) &&
              JsonNode.DeepEquals(splitDns["route"], applicationDns["route"]), "DNS source does not change traffic routing");
        var selectedProfile = routed.WithDnsSource(target);
        var saved = new TunnelTreeConfiguration(1, [dnsConnection], [selectedProfile]);
        var read = TunnelTreeConfigurationSerializer.TryRead(saved.WriteJson());
        check(read.Succeeded && read.Configuration!.Profiles[0].DnsSource == target &&
              WireGuardIni.ReadDnsServers(read.Configuration.Connections[0].Settings!).Count == 2 &&
              VpnProfileSerializer.TryRead(VpnProfileSerializer.Write(selectedProfile)).Profile?.DnsSource == target &&
              selectedProfile.WithName("Renamed").WithRouting(plan).WithDnsStrategy("ipv4_only").DnsSource == target,
            "DNS source and WG addresses survive portable catalog, standalone profile and profile edits");
        check(!VpnProfileSerializer.Write(routed).ContainsKey("dnsSource") &&
              routed.WithDnsSource(VpnProfile.SplitDns).WithRootNodes(routed.RootNodes).DnsSource == VpnProfile.SplitDns &&
              selectedProfile.WithRootNodes(Array.Empty<VpnNode>()).DnsSource is null, "Legacy default is omitted; deleting selected DNS node resets selection");
        check(Build(selectedProfile, SingBoxRuntimeMode.Proxy)["dns"] is null, "Proxy mode does not intercept application DNS");

        // Explicit IP is an underlay DNS server, not a tag: preserve it, but never detour through its own WG.
        wgDnsSettings["domain_resolver"] = "198.51.100.55";
        catalog[connection.Id] = new VpnConnection(connection.Id, connection.Name, connection.Section, wgDnsSettings);
        var resolverDns = Build(selectedProfile);
        string resolverTag = resolverDns["endpoints"]![0]!["domain_resolver"]!.ToString();
        var resolver = resolverDns["dns"]!["servers"]!.AsArray().OfType<JsonObject>().Single(o => o["tag"]!.ToString() == resolverTag);
        check(resolverTag != "198.51.100.55" && resolver["server"]!.ToString() == "198.51.100.55" && resolver["detour"] is null,
            "A root domain_resolver IP becomes a named direct underlay DNS server");
        var proxyResolver = Build(selectedProfile, SingBoxRuntimeMode.Proxy);
        check(proxyResolver["dns"]!["final"]!.ToString() == "tt-dns-bootstrap" &&
              proxyResolver["endpoints"]![0]!["domain_resolver"]!.ToString() == resolverTag, "Proxy explicit resolver has valid DNS tag too");
        var tampered = (JsonObject)resolverDns.DeepClone();
        tampered["endpoints"]![0]!["domain_resolver"] = chosenServer["tag"]!.ToString();
        bool rejectedResolver = false;
        try { SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered, SingBoxRuntimeMode.Tun); }
        catch (InvalidOperationException) { rejectedResolver = true; }
        check(rejectedResolver, "Resolver cannot depend on the VPN it is trying to establish");

        var engine = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? SingBoxProcessManagerTests.FindEnginePath();
        if (engine is null)
        {
            Console.WriteLine("SKIP: sing-box check of WireGuard INI import (engine not available)");
            return;
        }
        string temp = Path.Combine(Path.GetTempPath(), "TunnelTree-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var manager = new SingBoxProcessManager(temp);
            var checkedConfig = manager.CheckAsync(engine, runtime.ToJsonString()).GetAwaiter().GetResult();
            check(checkedConfig.ExitCode == 0, "sing-box check accepts generated multi-peer WireGuard endpoint");
            foreach (var (config, name, mode) in new[]
            {
                (applicationDns, "application DNS", SingBoxRuntimeMode.Tun),
                (selectedDns, "selected WG DNS", SingBoxRuntimeMode.Tun),
                (splitDns, "split DNS", SingBoxRuntimeMode.Tun),
                (resolverDns, "explicit resolver IP / TUN", SingBoxRuntimeMode.Tun),
                (proxyResolver, "explicit resolver IP / Proxy", SingBoxRuntimeMode.Proxy)
            })
            {
                var checkedDns = manager.CheckAsync(engine, config.ToJsonString(), mode: mode).GetAwaiter().GetResult();
                if (checkedDns.ExitCode != 0) Console.WriteLine(checkedDns.Error + " " + checkedDns.Output);
                check(checkedDns.ExitCode == 0, "Pinned sing-box check accepts " + name);
            }
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
