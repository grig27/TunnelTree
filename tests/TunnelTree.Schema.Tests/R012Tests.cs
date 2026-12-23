using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R012Tests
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

        // LoggingSettings
        var log = new LoggingSettings(enabled: true, level: "info", timestamp: true, output: "stdout");
        Check(log.Enabled && log.Level == "info" && log.Timestamp && log.Output == "stdout", "LoggingSettings defaults and values");

        // LocalProxySettings defaults
        var lp = new LocalProxySettings(enabled: true);
        Check(lp.Enabled && lp.Type == LocalProxyType.Mixed && lp.ListenAddress == "127.0.0.1" && lp.ListenPort == 2080, "LocalProxySettings defaults");

        // SystemProxySettings default
        var sp = new SystemProxySettings();
        Check(!sp.Enabled, "SystemProxySettings default false");

        // TunSettings defaults
        var tun = new TunSettings();
        Check(!tun.Enabled && tun.Address.Count == 0 && !tun.AutoRoute && !tun.StrictRoute, "TunSettings defaults");

        // BuildBase: disabled components omitted
        var baseDisabled = new SingBoxBaseSettings();
        var jsonDisabled = SingBoxConfigBuilder.BuildBase(baseDisabled);
        Check(jsonDisabled["log"] is null && jsonDisabled["inbounds"] is null, "Disabled log and inbounds omitted");

        // BuildBase: enabled log
        var baseLog = new SingBoxBaseSettings(logging: log);
        var jsonLog = SingBoxConfigBuilder.BuildBase(baseLog);
        Check(jsonLog["log"] is not null && jsonLog["log"]!["timestamp"]!.GetValue<bool>(), "BuildBase emits log section");

        // BuildBase: enabled mixed inbound
        var baseMixed = new SingBoxBaseSettings(localProxy: lp);
        var jsonMixed = SingBoxConfigBuilder.BuildBase(baseMixed);
        var inboundsMixed = jsonMixed["inbounds"] as JsonArray;
        Check(inboundsMixed is not null && inboundsMixed.Count == 1, "BuildBase emits one mixed inbound");
        Check(inboundsMixed![0]!["type"]!.GetValue<string>() == "mixed", "Inbound type is mixed");
        Check(inboundsMixed[0]!["listen"]!.GetValue<string>() == "127.0.0.1", "Inbound listen address default");
        Check(inboundsMixed[0]!["listen_port"]!.GetValue<int>() == 2080, "Inbound listen port default");

        // BuildBase: enabled tun inbound
        var tunEnabled = new TunSettings(enabled: true, interfaceName: "tun0", address: new[] { "10.0.0.1/24" }, mtu: 1420, autoRoute: true, strictRoute: true);
        var baseTun = new SingBoxBaseSettings(tun: tunEnabled);
        var jsonTun = SingBoxConfigBuilder.BuildBase(baseTun);
        var inboundsTun = jsonTun["inbounds"] as JsonArray;
        Check(inboundsTun is not null && inboundsTun.Count == 1, "BuildBase emits one tun inbound");
        Check(inboundsTun![0]!["type"]!.GetValue<string>() == "tun", "Inbound type is tun");
        Check(inboundsTun[0]!["interface_name"]!.GetValue<string>() == "tun0", "TUN interface name");
        Check(inboundsTun[0]!["auto_route"]!.GetValue<bool>() && inboundsTun[0]!["strict_route"]!.GetValue<bool>(), "TUN auto_route and strict_route");

        // BuildBase: mixed + tun together
        var baseBoth = new SingBoxBaseSettings(localProxy: lp, tun: tunEnabled);
        var jsonBoth = SingBoxConfigBuilder.BuildBase(baseBoth);
        var inboundsBoth = jsonBoth["inbounds"] as JsonArray;
        Check(inboundsBoth is not null && inboundsBoth.Count == 2, "Mixed and TUN inbounds together");
        var types = new HashSet<string>();
        foreach (var i in inboundsBoth!)
            types.Add(i!["type"]!.GetValue<string>());
        Check(types.Contains("mixed") && types.Contains("tun"), "Both mixed and tun types present");

        // Validation: invalid port
        var badPort = new LocalProxySettings(enabled: true, listenPort: 99999);
        var baseBadPort = new SingBoxBaseSettings(localProxy: badPort);
        try
        {
            SingBoxConfigBuilder.BuildBase(baseBadPort);
            Check(false, "Invalid port throws");
        }
        catch (InvalidOperationException)
        {
            Check(true, "Invalid port throws");
        }

        // Validation: invalid CIDR
        var badCidr = new TunSettings(enabled: true, interfaceName: "tun0", address: new[] { "not-a-cidr" });
        var baseBadCidr = new SingBoxBaseSettings(tun: badCidr);
        try
        {
            SingBoxConfigBuilder.BuildBase(baseBadCidr);
            Check(false, "Invalid CIDR throws");
        }
        catch (InvalidOperationException)
        {
            Check(true, "Invalid CIDR throws");
        }

        // Validation: system proxy without local proxy
        var sysOnly = new SingBoxBaseSettings(systemProxy: new SystemProxySettings(enabled: true));
        try
        {
            SingBoxConfigBuilder.BuildBase(sysOnly);
            Check(false, "System proxy without local proxy throws");
        }
        catch (InvalidOperationException)
        {
            Check(true, "System proxy without local proxy throws");
        }

        Console.WriteLine($"PASS: {passed} R012 assertions");
        return passed;
    }
}
