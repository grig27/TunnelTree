using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R031Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var connection = new VpnConnection("conn-home", "Home WG", "endpoints", new JsonObject { ["type"] = "wireguard" });
        var child = new VpnConnection("conn-work", "Work OC", "endpoints", new JsonObject { ["type"] = "openconnect" });
        var profile = new VpnProfile("prof-a", "Office", [new VpnNode("node-home", "conn-home", [new VpnNode("node-work", "conn-work")])]);
        var catalog = new Dictionary<string, VpnConnection>(StringComparer.Ordinal)
        {
            [connection.Id] = connection,
            [child.Id] = child
        };
        var tags = SingBoxConnections.MapTags(profile, catalog);
        string homeTag = SingBoxConfigBuilder.GetNodeTag("node-home", "conn-home");
        string workTag = SingBoxConfigBuilder.GetNodeTag("node-work", "conn-work");
        check(tags[homeTag] == "Home WG" && tags[workTag] == "Work OC" && tags[VpnRoutingPlan.DirectTag] == "Direct",
            "Node tags map to catalog names and Direct");

        const string full = """
            {"uploadTotal":10,"downloadTotal":20,"connections":[{
              "id":"c1","upload":100,"download":200,"start":"2026-12-25T06:00:00Z",
              "chains":["CHAIN_WORK","CHAIN_HOME"],
              "rule":"domain => route","rulePayload":"example.test",
              "metadata":{"network":"tcp","host":"example.test","destinationIP":"192.0.2.10","destinationPort":"443",
                "sourceIP":"127.0.0.1","sourcePort":"50000","processPath":"C:\\Apps\\browser.exe (User)"}
            }]}
            """;
        string json = full.Replace("CHAIN_WORK", workTag).Replace("CHAIN_HOME", homeTag);
        var tracker = new SingBoxTrafficAccumulator(JsonNode.Parse("""{"endpoints":[{"tag":"x"}]}""")!.AsObject());
        var started = DateTimeOffset.Parse("2026-12-25T06:00:00Z");
        var sample = tracker.Apply("prof-a", started, json, 1, started);
        check(sample.Succeeded && sample.ActiveConnections.Count == 1 && sample.ActiveConnections[0].Host == "example.test" &&
              sample.ActiveConnections[0].ProcessName == "browser.exe" && sample.ActiveConnections[0].DestinationPort == "443" &&
              sample.MonotonicSeconds == 1,
            "Traffic snapshot parses Clash connection metadata without a second request");

        using (var doc = JsonDocument.Parse("""{"connections":[{"id":"bare","upload":1,"download":2}]}"""))
        {
            var bare = SingBoxConnections.Parse(doc.RootElement.GetProperty("connections"));
            check(bare.Count == 1 && bare[0].Host is null && bare[0].ProcessName is null && bare[0].ProcessPath is null &&
                  bare[0].Chains.Count == 0 && bare[0].Rule is null && bare[0].StartedAtUtc is null,
                "Missing optional Clash fields stay empty instead of invented values");
        }

        using (var doc = JsonDocument.Parse("""{"connections":null}"""))
            check(SingBoxConnections.Parse(doc.RootElement.GetProperty("connections")).Count == 0,
                "Null connections array is an empty active list");

        var monitor = new ActiveConnectionMonitor();
        monitor.ApplySuccess("prof-a", "Office", started, sample.ActiveConnections, tags, 1, started);
        var first = monitor.Query(null, null, ActiveConnectionSort.Profile, false, started.AddSeconds(5));
        check(first.Count == 1 && first[0].ProcessName == "browser.exe" && first[0].Domain == "example.test" &&
              first[0].DestinationIp == "192.0.2.10" && first[0].Protocol == "TCP" && first[0].ExitNode == "Work OC" &&
              first[0].Chain == "Home WG → Work OC" && first[0].UploadPerSecond is null &&
              first[0].Duration == TimeSpan.FromSeconds(5) && first[0].ProcessPath.Contains("browser.exe") &&
              first[0].RulePayload == "example.test" && first[0].SourceAddress == "127.0.0.1:50000",
            "First sample maps tags, chain order and details; speed waits for a second interval");

        var later = new SingBoxActiveConnection("c1", "tcp", "example.test", "192.0.2.10", "443", "127.0.0.1", "50000",
            "browser.exe", @"C:\Apps\browser.exe", [workTag, homeTag], "domain => route", "example.test", started, 300, 600);
        monitor.ApplySuccess("prof-a", "Office", started, [later], tags, 3, started.AddSeconds(2));
        var second = monitor.Query(null, null, ActiveConnectionSort.Speed, true, started.AddSeconds(7))[0];
        check(second.UploadPerSecond == 100 && second.DownloadPerSecond == 200,
            "Connection speed uses counter deltas over the actual sampling interval");

        monitor.ApplySuccess("prof-a", "Office", started, [], tags, 4, started.AddSeconds(3));
        check(monitor.Count() == 0, "A successful empty snapshot removes closed connections");

        monitor.ApplySuccess("prof-a", "Office", started, [later], tags, 5, started.AddSeconds(4));
        monitor.ApplyFailure("prof-a", "Traffic API timed out.");
        var stale = monitor.Query(null, null, ActiveConnectionSort.Profile, false, started.AddSeconds(8));
        check(stale.Count == 1 && stale[0].Stale && monitor.AnyStale && stale[0].ConnectionId == "c1",
            "API failure marks the snapshot stale and keeps the last successful connections");

        var other = new VpnProfile("prof-b", "Lab", [new VpnNode("node-direct", "conn-direct")]);
        var otherCatalog = new Dictionary<string, VpnConnection>(catalog, StringComparer.Ordinal)
        {
            ["conn-direct"] = new("conn-direct", "Direct out", "outbounds", new JsonObject { ["type"] = "direct" })
        };
        var otherTags = SingBoxConnections.MapTags(other, otherCatalog);
        string directTag = SingBoxConfigBuilder.GetNodeTag("node-direct", "conn-direct");
        var otherConn = new SingBoxActiveConnection("c1", "udp", "dns.test", "192.0.2.53", "53", null, null,
            null, null, [directTag], "final", null, started, 8, 9);
        monitor.ApplySuccess("prof-b", "Lab", started, [otherConn], otherTags, 5, started.AddSeconds(4));
        var both = monitor.Query(null, null, ActiveConnectionSort.Profile, false, started.AddSeconds(8));
        check(both.Count == 2 && both.Select(r => r.Key).Distinct().Count() == 2 &&
              both.Any(r => r.ProfileName == "Office") && both.Any(r => r.ProfileName == "Lab" && r.ExitNode == "Direct out"),
            "The same Clash connection id in two profiles stays distinct by ProfileId + ConnectionId");
        check(monitor.Query("prof-b", "dns", ActiveConnectionSort.Domain, false, started).Count == 1 &&
              monitor.Query(null, "Work OC", ActiveConnectionSort.ExitNode, false, started).Single().ProfileName == "Office" &&
              monitor.Query(null, "192.0.2.10", ActiveConnectionSort.DestinationIp, false, started).Count == 1,
            "Search matches domain, mapped VPN node name and destination IP");

        monitor.RemoveProfile("prof-a");
        check(monitor.Count() == 1 && monitor.Query(null, null, ActiveConnectionSort.Profile, false, started)[0].ProfileName == "Lab",
            "Stopping a profile removes only that profile's connections");

        check(SingBoxConnections.ProcessNameFromPath("1000") is null &&
              SingBoxConnections.ProcessNameFromPath(@"C:\Windows\System32\curl.exe") == "curl.exe",
            "Process name is taken from a real path and is not invented from a user id");
        check(SingBoxConnections.ExitNode([], tags) == SingBoxConnections.Unknown &&
              SingBoxConnections.FormatChain([], tags) == SingBoxConnections.Unknown,
            "Missing outbound chain is shown as Unknown");
    }
}
