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
        check(warned.Succeeded && warned.Warnings.Count == 2 && warned.Warnings.Any(w => w.Contains("DNS")) &&
              warned.Warnings.Any(w => w.Contains("PostUp")) && !warned.Settings!.ContainsKey("dns"),
            "WireGuard DNS and wg-quick hooks warn, not imported or executed");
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
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
