using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.App.Models;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R021Tests
{
    internal static void Run(Action<bool, string> check, SchemaEditorModel model)
    {
        var tun = new TunSettings(true, "TT-Test", new[] { "172.19.0.1/30", "fdfe:dcba:9876::1/126" }, 1400, true, true, "9.9.9.9", "8.8.8.8");
        var settings = new SingBoxBaseSettings(localProxy: new LocalProxySettings(true), tun: tun);
        var read = SingBoxBaseSettings.TryRead(settings.WriteJson());
        check(read.Succeeded && read.Settings!.Tun!.DnsServer == "9.9.9.9" && read.Settings.Tun.BootstrapDnsServer == "8.8.8.8" &&
            read.Settings.Tun.Enabled && read.Settings.Tun.StrictRoute, "TUN options round-trip in existing settings format");

        var direct = new VpnConnection("direct", "Direct", "outbounds", new JsonObject { ["type"] = "direct" });
        var profile = new VpnProfile("tun-profile", "TUN test", new[] { new VpnNode("direct-node", direct.Id) });
        var catalog = new Dictionary<string, VpnConnection> { [direct.Id] = direct };
        var proxy = SingBoxRuntimePolicy.BuildRuntime(profile, catalog, settings, 2080, SingBoxRuntimeMode.Proxy);
        check(proxy["inbounds"]!.AsArray().Count == 1 && proxy["dns"] is null && proxy["route"]!["auto_detect_interface"] is null,
            "Proxy mode remains isolated from TUN options");
        var config = SingBoxRuntimePolicy.BuildRuntime(profile, catalog, settings, 2080, SingBoxRuntimeMode.Tun);
        var inbound = config["inbounds"]!.AsArray()[1]!.AsObject();
        check(inbound["type"]!.ToString() == "tun" && inbound["interface_name"]!.ToString() == "TT-Test" &&
            inbound["address"]!.AsArray().Count == 2 && inbound["mtu"]!.GetValue<int>() == 1400 &&
            inbound["auto_route"]!.GetValue<bool>() && inbound["strict_route"]!.GetValue<bool>(), "TUN uses configured dual-stack interface and automatic/strict routes");
        check(config["route"]!["auto_detect_interface"]!.GetValue<bool>() && config["route"]!["rules"]![0]!["action"]!.ToString() == "hijack-dns",
            "TUN prevents routing loops and generates DNS interception");
        check(config["dns"]!["servers"]![1]!["detour"] is null &&
              config["dns"]!["servers"]![0]!["detour"] is null &&
              config["dns"]!["final"]!.ToString() == "tt-dns-tunnel",
            "TUN DNS is direct without detour when final node is direct; bootstrap stays independent");
        check(Rejected(() => SingBoxRuntimePolicy.ValidateRuntimeConfig(config)), "TUN configuration rejected by default proxy policy");
        var tampered = (JsonObject)config.DeepClone();
        tampered["route"]!["auto_detect_interface"] = false;
        check(Rejected(() => SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered, SingBoxRuntimeMode.Tun)), "TUN config with loop-prevention disabled rejected");
        tampered = (JsonObject)config.DeepClone();
        tampered["dns"]!["servers"]![1]!["detour"] = "unexpected";
        check(Rejected(() => SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered, SingBoxRuntimeMode.Tun)), "TUN unexpected DNS detour rejected");
        tampered = (JsonObject)config.DeepClone();
        tampered["inbounds"]![0]!["listen"] = "0.0.0.0";
        check(Rejected(() => SingBoxRuntimePolicy.ValidateRuntimeConfig(tampered, SingBoxRuntimeMode.Tun)), "TUN mode does not permit public local proxies");
        check(Rejected(() => SingBoxRuntimePolicy.CreateTunSettings(new SingBoxBaseSettings(tun: new TunSettings(dnsServer: "bad-host")))), "Invalid TUN DNS rejected");

        var variant = model.GetVariants("endpoints").Single(v => v.Protocol == "wireguard");
        string Key(byte b) => Convert.ToBase64String(Enumerable.Repeat(b, 32).ToArray());
        var values = new JsonObject
        {
            ["type"] = "wireguard", ["private_key"] = Key(1), ["address"] = new JsonArray("10.0.0.2/32"),
            ["mtu"] = 1420, ["future"] = new JsonObject { ["value"] = true },
            ["peers"] = new JsonArray(new JsonObject { ["public_key"] = Key(2), ["pre_shared_key"] = Key(3),
                ["allowed_ips"] = new JsonArray("0.0.0.0/0"), ["address"] = "127.0.0.1", ["port"] = 51820,
                ["reserved"] = new JsonArray(1, 2, 3) })
        };
        string original = values.ToJsonString();
        var draft = new ConnectionEditDraft(model, variant, values);
        var edited = draft.Values; edited["mtu"] = 1280; edited["peers"]![0]!["reserved"] = new JsonArray(4, 5, 6);
        check(draft.TryApplyJson(edited.ToJsonString(), false, out _) &&
            draft.CreateFields().Single(f => f.Field.Name == "mtu").Text == "1280", "JSON edits propagate to schema form");
        var form = draft.CreateFields();
        form.Single(f => f.Field.Name == "mtu").Text = "1400";
        check(draft.TryApplyFields(form, false, out _) && draft.Values["mtu"]!.GetValue<int>() == 1400 &&
            draft.Values["future"]!["value"]!.GetValue<bool>(), "Schema edits propagate into JSON without losing unknown fields");
        var doc = WireGuardIni.FromSettings(draft.Values);
        doc.Interface["MTU"] = "1300";
        var special = WireGuardIni.Build(doc, draft.Values, false);
        check(special.Succeeded && draft.TryApplyValues(special.Settings!, false, out _) &&
              draft.Values["peers"]![0]!["reserved"]![0]!.GetValue<int>() == 4 &&
              draft.CreateFields().Single(f => f.Field.Name == "mtu").Text == "1300",
            "Specialized form uses latest JSON and preserves edited peer extras");
        var partial = new ConnectionEditDraft(model, variant, null);
        var blank = WireGuardIni.Build(WireGuardIni.FromSettings(null), partial.Values, false);
        check(blank.Succeeded && partial.TryApplyValues(blank.Settings!, false, out _),
            "Incomplete new WireGuard draft can change editor modes");
        string unchanged = draft.Values.ToJsonString();
        check(!draft.TryApplyJson("{", false, out _) && draft.Values.ToJsonString() == unchanged,
            "Malformed JSON retains the previous canonical draft");
        check(!draft.TryApplyJson("{\"type\":\"wireguard\",\"tag\":\"manual\"}", false, out _) &&
              !draft.TryApplyJson("{\"type\":\"direct\"}", false, out _), "JSON cannot change generated identity or protocol selector");
        check(!draft.TryApplyJson("{\"type\":\"wireguard\",\"peers\":[{\"x\":1,\"x\":2}]}", false, out _),
            "Duplicate nested JSON properties rejected");
        check(values.ToJsonString() == original, "Editing multiple formats never mutates catalog settings");
        var redacted = SingBoxDiagnostics.Redact(values)!.ToJsonString();
        check(!redacted.Contains(Key(1), StringComparison.Ordinal) && !redacted.Contains(Key(3), StringComparison.Ordinal) &&
              redacted.Contains(Key(2), StringComparison.Ordinal), "Diagnostic redaction includes pre_shared_key");

        string? engine = Environment.GetEnvironmentVariable("TUNNELTREE_TEST_ENGINE") ?? SingBoxProcessManagerTests.FindEnginePath();
        if (engine is null)
        {
            Console.WriteLine("SKIP: TUN configuration engine check (no sing-box)");
            return;
        }
        // Syntax/preflight only. Never run TUN or modify system routes on a build runner.
        var wg = new VpnConnection("wg-test", "WG test", "endpoints", new JsonObject
        {
            ["type"] = "wireguard", ["private_key"] = Key(1), ["address"] = new JsonArray("10.0.0.2/32"),
            ["peers"] = new JsonArray(new JsonObject { ["public_key"] = Key(2), ["allowed_ips"] = new JsonArray("0.0.0.0/0"),
                ["address"] = "127.0.0.1", ["port"] = 51820 })
        });
        var wgProfile = new VpnProfile("tun-wg-test", "WG TUN test", new[] { new VpnNode("wg-node", wg.Id) });
        var wgConfig = SingBoxRuntimePolicy.BuildRuntime(wgProfile, new Dictionary<string, VpnConnection> { [wg.Id] = wg },
            settings, 2080, SingBoxRuntimeMode.Tun);
        check(wgConfig["dns"]!["servers"]![1]!["detour"]!.ToString() == wgConfig["route"]!["final"]!.ToString(),
            "WireGuard TUN keeps DNS detour to its final endpoint");
        string directory = Path.Combine(Path.GetTempPath(), "TunnelTree-tests", Guid.NewGuid().ToString("N"));
        try
        {
            using var manager = new SingBoxProcessManager(directory);
            var result = manager.CheckAsync(engine, wgConfig.ToJsonString(), mode: SingBoxRuntimeMode.Tun).GetAwaiter().GetResult();
            if (result.ExitCode != 0) Console.WriteLine("TUN check: " + result.Error);
            check(result.ExitCode == 0, "Pinned sing-box accepts generated WireGuard TUN configuration");
            result = manager.CheckAsync(engine, config.ToJsonString(), mode: SingBoxRuntimeMode.Tun).GetAwaiter().GetResult();
            if (result.ExitCode != 0) Console.WriteLine("Direct TUN check: " + result.Error);
            check(result.ExitCode == 0, "Pinned sing-box accepts generated direct TUN configuration");
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    private static bool Rejected(Action action)
    {
        try { action(); return false; }
        catch (InvalidOperationException) { return true; }
    }
}
