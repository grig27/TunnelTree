using System;
using System.Collections.Generic;
using System.Linq;
using TunnelTree.App.Views;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R030Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { "node" };
        check(RoutingValueText.Summary("") == "" && RoutingValueText.Summary("example.com") == "example.com",
            "Summary shows a single value");
        check(RoutingValueText.Summary("a.example\nb.example,c.example") == "3 values",
            "Summary shows the count of split values");
        check(RoutingValueText.Lines("one.example, two.example\nthree.example") == "one.example\ntwo.example\nthree.example",
            "Editor lines use ValuesOf and keep one value per line");
        check(RoutingValueText.ValidateKind("domain", "ok.example\nbad host", ids) is string invalid &&
            invalid.Contains("bad host", StringComparison.Ordinal), "Domain editor rejects an invalid host");
        check(RoutingValueText.ValidateKind("ip_cidr", "192.168.1.0/24\n10.0.0.1", ids) is null,
            "CIDR editor accepts address and network");
        check(RoutingValueText.ValidateKind("ip_cidr", "192.168.0.1/99", ids) is not null,
            "CIDR editor rejects an invalid prefix");
        check(RoutingValueText.ValidateKind("process_name", "chrome.exe", ids) is null &&
            RoutingValueText.ValidateKind("process_name", @"C:\chrome.exe", ids) is not null,
            "Process name editor rejects a path");
        check(RoutingValueText.TryCreateRules(
            "domain: alpha.example\nsuffix: beta.example\nip: 192.168.8.0/24\nprocess: app.exe\npath: C:\\Apps\\app.exe\ndomain: alpha.example",
            VpnRoutingPlan.NodeTarget("node"), 40, ids, out var rules, out _) &&
            rules.Length == 5 &&
            rules[0] is { Kind: "domain", Values: "alpha.example", Priority: 40 } &&
            rules[1] is { Kind: "domain_suffix", Values: "beta.example", Priority: 50 } &&
            rules[2].Kind == "ip_cidr" && rules[3].Kind == "process_name" && rules[4].Kind == "process_path" &&
            rules[4].Target == VpnRoutingPlan.NodeTarget("node"),
            "Mixed list creates one new rule per kind with a shared exit");
        check(!RoutingValueText.TryCreateRules("example.com", VpnRoutingPlan.Direct, 10, ids, out _, out var missing) &&
            missing.Contains("domain:", StringComparison.Ordinal), "Mixed list requires a known prefix");
        check(!RoutingValueText.TryCreateRules("domain: bad host", VpnRoutingPlan.Direct, 10, ids, out _, out _),
            "Mixed list validates each value by prefix");
        check(!RoutingValueText.TryCreateRules("ip: 10.0.0.0/8", "node:missing", 10, ids, out _, out var target) &&
            target.Contains("exit", StringComparison.OrdinalIgnoreCase), "Mixed list requires a valid shared exit");

        const string throne = """
            domain:google.com
            suffix:openai.com
            domainSuffix:youtube.com
            ip:192.168.2.0/24
            ip:51.250.23.142
            ip:2001:db8::1
            processName:Codex.exe
            processName:Cursor.exe
            processPath:C:\Program Files\Google\Chrome\Application\chrome.exe
            """;
        check(RoutingValueText.TryCreateRules(throne, VpnRoutingPlan.Direct, 10, ids, out var throneRules, out _) &&
            throneRules.Length == 5 &&
            throneRules[0] is { Kind: "domain", Values: "google.com" } &&
            throneRules[1].Kind == "domain_suffix" &&
            RoutingValueText.Lines(throneRules[1].Values) == "openai.com\nyoutube.com" &&
            throneRules[2].Kind == "ip_cidr" &&
            RoutingValueText.Lines(throneRules[2].Values) == "192.168.2.0/24\n51.250.23.142/32\n2001:db8::1/128" &&
            RoutingValueText.Lines(throneRules[3].Values) == "Codex.exe\nCursor.exe" &&
            throneRules[4] is { Kind: "process_path", Values: @"C:\Program Files\Google\Chrome\Application\chrome.exe" },
            "Throne mixed list imports aliases, bare IPs and a Windows path");

        check(RoutingValueText.TryParseMixedList(
            "DomainSuffix: Example.COM\nIP_CIDR: 10.0.0.1\nPROCESS_NAME: App.exe\nPROCESS_PATH: D:/Tools/app.exe\nipCidr: 2001:db8::2\nprocess_name: other.exe\nprocess_path: E:\\Bin\\tool.exe",
            ids, out var aliases, out _) &&
            aliases.Select(i => i.Kind + "=" + i.Value).SequenceEqual(
            [
                "domain_suffix=Example.COM",
                "ip_cidr=10.0.0.1/32",
                "process_name=App.exe",
                "process_path=D:/Tools/app.exe",
                "ip_cidr=2001:db8::2/128",
                "process_name=other.exe",
                @"process_path=E:\Bin\tool.exe"
            ]),
            "Alternative prefixes and mixed case are accepted");

        check(RoutingValueText.TryParseMixedList("  \r\nip: 8.8.8.8 \r\n\r\n", ids, out var spaced, out _) &&
            spaced is [{ Kind: "ip_cidr", Value: "8.8.8.8/32" }],
            "Blank lines and surrounding spaces are ignored");

        check(RoutingValueText.TryParseMixedList(@"C:\Program Files\App\app.exe", ids, out var drive, out _) &&
            drive is [{ Kind: "process_path", Value: @"C:\Program Files\App\app.exe" }],
            "Windows drive path is parsed without treating C as a prefix");

        check(!RoutingValueText.TryParseMixedList("domain: ok.example\nfoo: bar\nip: 1.2.3.4", ids, out var partial, out var unknown) &&
            unknown.Contains("Line 2:", StringComparison.Ordinal) && unknown.Contains("unknown prefix 'foo'", StringComparison.Ordinal) &&
            partial.Count == 0,
            "Unknown prefix reports the line and does not return a partial list");
        check(!RoutingValueText.TryCreateRules("domain: ok.example\nprocessName: bad\\name.exe", VpnRoutingPlan.Direct, 10, ids,
                out var rejected, out var badValue) &&
            badValue.Contains("Line 2:", StringComparison.Ordinal) && rejected.Length == 0,
            "Invalid value reports the line and does not create rules");
        check(!RoutingValueText.TryParseMixedList("ip: not-an-address", ids, out _, out var badIp) &&
            badIp.Contains("Line 1:", StringComparison.Ordinal),
            "Invalid IP reports the line number");

        check(RoutingValueText.TryCreateRules(throne, VpnRoutingPlan.Direct, 10, ids, out var roundTrip, out _) &&
            roundTrip.All(rule => RoutingValueText.Lines(rule.Values) == rule.Values) &&
            RoutingValueText.Lines(roundTrip[2].Values).Contains("2001:db8::1/128", StringComparison.Ordinal) &&
            RoutingValueText.Lines(roundTrip[4].Values) == @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            "Stored rule text round-trips without losing imported values");

        check(RoutingValueText.TryParseRuleText("google.com\nwww.google.com", "domain", ids, out var plainKind, out var plainValues, out _) &&
            plainKind == "domain" && plainValues == "google.com\nwww.google.com",
            "Rule text accepts plain values of the selected type");
        check(RoutingValueText.TryParseRuleText("processName:Cursor.exe\nprocess:Codex.exe", "domain", ids,
                out var detectedKind, out var detectedValues, out _) &&
            detectedKind == "process_name" && detectedValues == "Cursor.exe\nCodex.exe",
            "Rule text detects the type from a prefix and Throne alias");
        check(!RoutingValueText.TryParseRuleText("domain:google.com\nip:192.168.2.0/24", "domain", ids, out _, out _, out var mixedRule) &&
            mixedRule.Contains("only one type", StringComparison.Ordinal),
            "Rule text rejects mixed types");
        check(RoutingValueText.TryParseRuleText("ip:192.168.2.1", "ip_cidr", ids, out _, out var bareIp, out _) &&
            bareIp == "192.168.2.1/32",
            "Prefixed IP without a mask is normalized");

        var simple = new[]
        {
            new VpnRouteRule("domain", "google.com", VpnRoutingPlan.Direct, 10),
            new VpnRouteRule("domain_suffix", "openai.com", VpnRoutingPlan.Direct, 20),
            new VpnRouteRule("ip_cidr", "192.168.2.0/24\n192.168.3.0/24", VpnRoutingPlan.Direct, 30),
            new VpnRouteRule("process_name", "Cursor.exe\nCodex.exe", VpnRoutingPlan.Direct, 40)
        };
        string simpleText = RoutingValueText.FormatGroup(simple);
        check(RoutingValueText.IsSimpleGroup(simple) &&
            simpleText == "domain:google.com\nsuffix:openai.com\nip:192.168.2.0/24\nip:192.168.3.0/24\nprocess:Cursor.exe\nprocess:Codex.exe",
            "Simple group formats as a mixed prefixed list");
        check(RoutingValueText.TryParseGroupText(simpleText, VpnRoutingPlan.Direct, 10, ids, out var simpleBack, out _) &&
            SameRules(simple, simpleBack),
            "Simple group text round-trips without losing order or values");
        check(RoutingValueText.TryParseGroupText(
                "domain:google.com\nsuffix:openai.com\nip:192.168.2.0/24\nip:192.168.3.0/24\nprocessName:Cursor.exe\nprocessName:Codex.exe",
                VpnRoutingPlan.NodeTarget("node"), 10, ids, out var mixedSimple, out _) &&
            mixedSimple.Length == 4 &&
            mixedSimple[0].Kind == "domain" && mixedSimple[1].Kind == "domain_suffix" &&
            mixedSimple[2].Kind == "ip_cidr" && mixedSimple[3] is { Kind: "process_name", Values: "Cursor.exe\nCodex.exe" } &&
            mixedSimple.All(r => r.Target == VpnRoutingPlan.NodeTarget("node") && r.Enabled),
            "Mixed list creates separate rules per type and does not merge different types");

        var mixedMeta = new[]
        {
            new VpnRouteRule("domain", "google.com", VpnRoutingPlan.NodeTarget("node"), 5, true),
            new VpnRouteRule("domain", "example.com", VpnRoutingPlan.Direct, 15, false),
            new VpnRouteRule("ip_cidr", "192.168.2.0/24", VpnRoutingPlan.NodeTarget("node"), 7, true),
            new VpnRouteRule("process_name", "Cursor.exe", VpnRoutingPlan.Direct, 40, true)
        };
        check(!RoutingValueText.IsSimpleGroup(mixedMeta),
            "Groups with different exits, priorities or Enabled use the extended form");
        string extended = RoutingValueText.FormatGroup(mixedMeta);
        check(extended.Contains("priority=5", StringComparison.Ordinal) &&
            extended.Contains("enabled=false", StringComparison.Ordinal) &&
            extended.Contains("target=direct", StringComparison.Ordinal) &&
            extended.Contains("target=node:node", StringComparison.Ordinal),
            "Extended group text includes per-rule metadata");
        check(RoutingValueText.TryParseGroupText(extended, VpnRoutingPlan.Direct, 10, ids, out var extendedBack, out _) &&
            SameRules(mixedMeta, extendedBack),
            "Extended group text round-trips exits, priorities, Enabled and order");
        check(RoutingValueText.FormatGroup(extendedBack) == extended &&
            RoutingValueText.TryParseGroupText(RoutingValueText.FormatGroup(extendedBack), VpnRoutingPlan.Direct, 10, ids,
                out var secondBack, out _) && SameRules(mixedMeta, secondBack),
            "Group to text to group is stable for mixed metadata");

        var before = RoutingValueText.CloneRules(mixedMeta);
        check(!RoutingValueText.TryParseGroupText(extended + "\n# kind=domain priority=1 enabled=true target=direct\ndomain:bad host",
                VpnRoutingPlan.Direct, 10, ids, out var failed, out var badGroup) &&
            failed.Length == 0 && badGroup.Contains("Line", StringComparison.Ordinal) && SameRules(before, mixedMeta),
            "Invalid group text does not return a partial rule set");
        check(!RoutingValueText.TryParseGroupText(
                "# kind=domain priority=10 enabled=true target=node:missing\ndomain:google.com",
                VpnRoutingPlan.Direct, 10, ids, out _, out var badTarget) &&
            badTarget.Contains("unknown target", StringComparison.Ordinal),
            "Extended group text rejects an unknown exit");
    }

    private static bool SameRules(IReadOnlyList<VpnRouteRule> expected, IReadOnlyList<VpnRouteRule> actual)
    {
        if (expected.Count != actual.Count) return false;
        for (int i = 0; i < expected.Count; i++)
        {
            if (expected[i].Kind != actual[i].Kind ||
                RoutingValueText.Lines(expected[i].Values) != RoutingValueText.Lines(actual[i].Values) ||
                expected[i].Target != actual[i].Target ||
                expected[i].Priority != actual[i].Priority ||
                expected[i].Enabled != actual[i].Enabled)
                return false;
        }
        return true;
    }
}
