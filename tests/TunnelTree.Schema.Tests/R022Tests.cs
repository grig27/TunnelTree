using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TunnelTree.App.Models;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R022Tests
{
    internal static void Run(Action<bool, string> check)
    {
        const string parent = "parent", leaf = "leaf";
        var config = JsonNode.Parse("""{"endpoints":[{"tag":"parent"}],"outbounds":[{"tag":"leaf","detour":"parent"},{"tag":"other"}]}""")!.AsObject();
        var tracker = new SingBoxTrafficAccumulator(config);
        var started = DateTimeOffset.UtcNow;
        SingBoxTrafficSnapshot Apply(string json, double time) => tracker.Apply("p", started, json, time, started.AddSeconds(time));
        var s1 = Apply("""{"uploadTotal":100,"downloadTotal":200,"connections":[{"id":"a","upload":100,"download":200,"chains":["leaf","parent","leaf"]}]}""", 1);
        check(s1.Succeeded && s1.Profile!.Upload == 100 && s1.Profile.Download == 200 && s1.Profile.UploadPerSecond is null,
            "Traffic first sample has authoritative totals but no instantaneous rate");
        check(s1.Nodes[parent].Upload == 100 && s1.Nodes[leaf].Upload == 100 && s1.Nodes["other"].Upload == 0,
            "A repeated chain tag is attributed once; unrelated node gets no sampled bytes");
        var s2 = Apply("""{"uploadTotal":400,"downloadTotal":800,"connections":[{"id":"a","upload":200,"download":400,"chains":["leaf"]},{"id":"b","upload":50,"download":100,"chains":["other"]}]}""", 3);
        check(s2.Profile!.UploadPerSecond == 150 && s2.Profile.DownloadPerSecond == 300, "Profile speed uses elapsed time, not assumed polling interval");
        check(s2.Nodes[parent].Upload == 200 && s2.Nodes[parent].UploadPerSecond == 50 &&
              s2.Nodes[leaf].Download == 400 && s2.Nodes["other"].Upload == 50,
            "Detour ancestor receives sampled logical deltas, not duplicated cumulative counters");
        check(s2.Profile.Upload > s2.Nodes[leaf].Upload + s2.Nodes["other"].Upload,
            "Profile includes traffic of completed flows invisible to node sampling");
        var s3 = Apply("""{"uploadTotal":500,"downloadTotal":1000,"connections":null}""", 4);
        check(s3.Profile!.Upload == 500 && s3.Profile.UploadPerSecond == 100 &&
              s3.Nodes[leaf].Upload == 200 && s3.Nodes[leaf].UploadPerSecond == 0,
            "Closed flows do not subtract bytes or double count observed node totals");
        bool bad = false;
        try { Apply("""{"uploadTotal":600,"downloadTotal":1200,"connections":[{"id":"a","upload":-1,"download":0}]}""", 5); }
        catch (JsonException) { bad = true; }
        var s4 = Apply("""{"uploadTotal":700,"downloadTotal":1400,"connections":[]}""", 6);
        check(bad && s4.Profile!.UploadPerSecond == 100 && s4.Nodes[leaf].Upload == 200,
            "Malformed API response leaves accumulator unchanged; next speed uses actual elapsed time");
        var s5 = Apply("""{"uploadTotal":5,"downloadTotal":9,"connections":[{"id":"c","upload":5,"download":9,"chains":["leaf"]}]}""", 7);
        check(s5.Profile!.Upload == 5 && s5.Profile.UploadPerSecond is null && s5.Nodes[leaf].Upload == 5,
            "Counter reset resets totals and suppresses false speed spikes");
        var fresh = new SingBoxTrafficAccumulator(config).Apply("p", started.AddMinutes(1),
            """{"uploadTotal":0,"downloadTotal":0,"connections":[]}""", 8, started.AddSeconds(8));
        check(fresh.Profile!.Upload == 0 && fresh.Nodes[leaf].Upload == 0 && fresh.Profile.UploadPerSecond is null,
            "New session starts with independent traffic counters");
        string generated = SingBoxConfigBuilder.GetNodeTag("node-id", "connection-id");
        check(generated == SingBoxConfigBuilder.GetNodeTag("node-id", "connection-id") &&
              generated != SingBoxConfigBuilder.GetNodeTag("different-instance", "connection-id"),
            "Traffic mapping uses the same stable per-instance tag as config generation");

        var logs = new ProfileLogBuffer(200, 16_000, 4);
        logs.Append("other", "stdout", "independent");
        Parallel.For(0, 100_000, i => logs.Append("busy", "stdout", "line " + i + " " + new string('x', 64)));
        var snapshot = logs.Read("busy")!;
        check(snapshot.Lines.Count <= 200 && snapshot.Lines.Sum(s => s.Length) <= 16_000 && snapshot.Lines.Count > 0,
            "100,000 concurrent log writes stay bounded in lines and chars");
        check(logs.Read("busy", snapshot.Revision) is null && logs.Text("other").Contains("independent", StringComparison.Ordinal),
            "No UI snapshot allocation for unchanged revision; profile histories stay separate");
        var old = snapshot.Lines.ToArray();
        logs.Append("busy", "stderr", new string('z', 100_000));
        var newer = logs.Read("busy", snapshot.Revision)!;
        check(newer.Revision != snapshot.Revision && newer.Lines.Last().Length < 5000 && snapshot.Lines.SequenceEqual(old),
            "Oversize log entry truncated and earlier snapshots remain immutable");
        logs.Clear("busy");
        check(logs.Read("busy", newer.Revision)!.Lines.Count == 0 && logs.Read("busy", 0) is null &&
              logs.Text("other").Contains("independent", StringComparison.Ordinal), "Clear affects only selected profile and emits empty revision");
        var bounded = new ProfileLogBuffer(5, 1000, 2);
        bounded.Append("a", "log", "a"); bounded.Append("b", "log", "b"); bounded.Append("c", "log", "c");
        check(bounded.Read("a")!.Lines.Count == 0 && bounded.Read("b")!.Lines.Count == 1 && bounded.Read("c")!.Lines.Count == 1,
            "Inactive log histories have a bounded profile count");
    }
}
