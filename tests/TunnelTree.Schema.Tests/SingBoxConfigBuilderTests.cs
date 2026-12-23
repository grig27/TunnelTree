using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

public static class SingBoxConfigBuilderTests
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

        var wg = new VpnConnection("conn-wg", "WireGuard home", "endpoint", new JsonObject { ["type"] = "wireguard", ["mtu"] = 1420 });
        var oc = new VpnConnection("conn-oc", "OpenConnect office", "endpoint", new JsonObject { ["type"] = "openconnect" });
        var outbound = new VpnConnection("conn-out", "Direct outbound", "outbound", new JsonObject { ["type"] = "direct" });

        var connections = new Dictionary<string, VpnConnection>(StringComparer.Ordinal)
        {
            [wg.Id] = wg,
            [oc.Id] = oc,
            [outbound.Id] = outbound
        };

        static JsonObject? FindByType(JsonArray array, string type)
        {
            foreach (var e in array)
            {
                var o = e?.AsObject();
                if (o is not null && o["type"]?.GetValue<string>() == type) return o;
            }
            return null;
        }

        // 1. Single WireGuard root
        var singleWg = new VpnProfile("prof-single-wg", "Single WG", new[] { new VpnNode("node-wg-1", wg.Id) });
        Check(SingBoxConfigBuilder.Build(singleWg, connections, new SingBoxBaseSettings()) is JsonObject json1 &&
            json1["endpoints"] is JsonArray endpoints1 && endpoints1.Count == 1 &&
            endpoints1[0]!.AsObject()["type"]?.GetValue<string>() == "wireguard" &&
            endpoints1[0]!.AsObject().ContainsKey("tag") &&
            json1["route"]?["final"]?.GetValue<string>() == endpoints1[0]!.AsObject()["tag"]?.GetValue<string>(), "Single WireGuard endpoint with route.final");

        // 2. Single OpenConnect root
        var singleOc = new VpnProfile("prof-single-oc", "Single OC", new[] { new VpnNode("node-oc-1", oc.Id) });
        Check(SingBoxConfigBuilder.Build(singleOc, connections, new SingBoxBaseSettings()) is JsonObject jsonOc &&
            jsonOc["endpoints"] is JsonArray endpointsOc && endpointsOc.Count == 1 &&
            endpointsOc[0]!.AsObject()["type"]?.GetValue<string>() == "openconnect", "Single OpenConnect endpoint");

        // 3. Cascade WG -> OC (detour on child)
        var childOc = new VpnNode("node-oc-child", oc.Id);
        var parentWg = new VpnNode("node-wg-parent", wg.Id, new[] { childOc });
        var cascade = new VpnProfile("prof-cascade", "Cascade WG→OC", new[] { parentWg });
        Check(SingBoxConfigBuilder.Build(cascade, connections, new SingBoxBaseSettings()) is JsonObject jsonCascade &&
            jsonCascade["endpoints"] is JsonArray endpointsCascade && endpointsCascade.Count == 2 &&
            FindByType(endpointsCascade, "wireguard") is JsonObject parentObj &&
            FindByType(endpointsCascade, "openconnect") is JsonObject childObj &&
            childObj.ContainsKey("detour") &&
            childObj["detour"]?.GetValue<string>() == parentObj["tag"]?.GetValue<string>() &&
            jsonCascade["route"]?["final"]?.GetValue<string>() == childObj["tag"]?.GetValue<string>(), "Cascade WG→OC detour wiring");

        // 4. Multiple independent roots
        var rootA = new VpnNode("node-root-a", wg.Id);
        var rootB = new VpnNode("node-root-b", oc.Id);
        var multiRoot = new VpnProfile("prof-multi", "Multi-root", new[] { rootA, rootB });
        bool MultipleRootsRejected()
        {
            try { SingBoxConfigBuilder.Build(multiRoot, connections, new SingBoxBaseSettings()); return false; }
            catch (InvalidOperationException) { return true; }
        }
        Check(MultipleRootsRejected(), "Multiple roots: ambiguous final rejected");

        var branchChildA = new VpnNode("node-branch-a", wg.Id);
        var branchChildB = new VpnNode("node-branch-b", oc.Id);
        var branchRoot = new VpnNode("node-branch-root", wg.Id, new[] { branchChildA, branchChildB });
        var branchProfile = new VpnProfile("prof-branch", "Two leaves", new[] { branchRoot });
        bool MultipleLeavesRejected()
        {
            try { SingBoxConfigBuilder.Build(branchProfile, connections, new SingBoxBaseSettings()); return false; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("AmbiguousFinal")) { return true; }
        }
        Check(MultipleLeavesRejected(), "Multiple leaves: ambiguous final rejected");

        // 5. Reuse same connection with different node ids -> unique tags
        var reuseA = new VpnNode("node-reuse-a", wg.Id);
        var reuseB = new VpnNode("node-reuse-b", wg.Id);
        var reuseProfile = new VpnProfile("prof-reuse", "Reuse WG", new[] { reuseA, reuseB });
        bool ReuseUniqueTags()
        {
            try { SingBoxConfigBuilder.Build(reuseProfile, connections, new SingBoxBaseSettings()); return false; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("AmbiguousFinal")) { return true; }
        }
        Check(ReuseUniqueTags(), "Reuse connection with different node ids -> unique tags (ambiguous final rejected)");

        var reuseChild = new VpnNode("node-reuse-child", wg.Id);
        var reuseParent = new VpnNode("node-reuse-parent", wg.Id, new[] { reuseChild });
        var reuseChain = new VpnProfile("prof-reuse-chain", "Reuse chain", new[] { reuseParent });
        var reuseJson = SingBoxConfigBuilder.Build(reuseChain, connections, new SingBoxBaseSettings());
        var reuseEndpoints = reuseJson["endpoints"]!.AsArray();
        var reuseTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in reuseEndpoints)
        {
            var t = e!.AsObject()["tag"]?.GetValue<string>();
            if (t is not null) reuseTags.Add(t);
        }
        Check(reuseEndpoints.Count == 2 && reuseTags.Count == 2, "Reuse connection in a chain produces unique tags");

        // 6. Tag uniqueness across endpoints (single-root profile to avoid AmbiguousFinal)
        var tagUniquenessProfile = new VpnProfile("prof-tag-uniq", "Tag uniqueness", new[] { new VpnNode("node-tag-uniq", wg.Id) });
        bool TagUniqueness()
        {
            var json = SingBoxConfigBuilder.Build(tagUniquenessProfile, connections, new SingBoxBaseSettings());
            var tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in json["endpoints"]!.AsArray())
            {
                var t = e!.AsObject()["tag"]?.GetValue<string>();
                if (t is null || !tags.Add(t)) return false;
            }
            return true;
        }
        Check(TagUniqueness(), "Tag uniqueness across endpoints");

        var outboundRoot = new VpnProfile("prof-out-root", "Outbound root", new[] { new VpnNode("node-out-root", outbound.Id) });
        var outboundJson = SingBoxConfigBuilder.Build(outboundRoot, connections, new SingBoxBaseSettings());
        Check(outboundJson["endpoints"] is null &&
            outboundJson["outbounds"] is JsonArray outboundOnly && outboundOnly.Count == 1 &&
            outboundOnly[0]!.AsObject()["type"]?.GetValue<string>() == "direct" &&
            outboundJson["route"]?["final"]?.GetValue<string>() == outboundOnly[0]!.AsObject()["tag"]?.GetValue<string>(),
            "Outbound connection is emitted in outbounds with route.final");

        // 7. Broken connection reference
        var broken = new VpnProfile("prof-broken", "Broken", new[] { new VpnNode("node-broken", "conn-missing") });
        bool BrokenReferenceRejected()
        {
            try { SingBoxConfigBuilder.Build(broken, connections, new SingBoxBaseSettings()); return false; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("MissingConnectionReference")) { return true; }
        }
        Check(BrokenReferenceRejected(), "Broken connection reference rejected");

        // 8. Unsupported section
        var badSection = new VpnConnection("conn-bad", "Bad", "unknown-section", new JsonObject { ["type"] = "foo" });
        var badConnections = new Dictionary<string, VpnConnection>(StringComparer.Ordinal) { [badSection.Id] = badSection };
        var badProfile = new VpnProfile("prof-bad", "Bad", new[] { new VpnNode("node-bad", badSection.Id) });
        bool UnsupportedSectionRejected()
        {
            try { SingBoxConfigBuilder.Build(badProfile, badConnections, new SingBoxBaseSettings()); return false; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("UnsupportedConnectionSection")) { return true; }
        }
        Check(UnsupportedSectionRejected(), "Unsupported connection section rejected");

        // 9. Original connection settings not mutated
        var originalWg = wg.Settings?.DeepClone() as JsonObject;
        var originalOc = oc.Settings?.DeepClone() as JsonObject;
        var originalOut = outbound.Settings?.DeepClone() as JsonObject;
        _ = SingBoxConfigBuilder.Build(singleWg, connections, new SingBoxBaseSettings());
        _ = SingBoxConfigBuilder.Build(cascade, connections, new SingBoxBaseSettings());
        Check(originalWg is not null && originalOc is not null && originalOut is not null &&
            JsonNode.DeepEquals(originalWg, wg.Settings) == true &&
            JsonNode.DeepEquals(originalOc, oc.Settings) == true &&
            JsonNode.DeepEquals(originalOut, outbound.Settings) == true &&
            !wg.Settings!.ContainsKey("tag") &&
            !wg.Settings!.ContainsKey("detour") &&
            !oc.Settings!.ContainsKey("tag") &&
            !oc.Settings!.ContainsKey("detour") &&
            !outbound.Settings!.ContainsKey("tag") &&
            !outbound.Settings!.ContainsKey("detour"), "Original connection settings not mutated");

        // 10. Child OpenConnect supports outbound detour; parent may be an outbound.
        var outChildOc = new VpnNode("node-out-child", oc.Id);
        var outParentOutbound = new VpnNode("node-out-parent", outbound.Id, new[] { outChildOc });
        var outProfileOutbound = new VpnProfile("prof-out", "Outbound parent", new[] { outParentOutbound });
        var outboundParentJson = SingBoxConfigBuilder.Build(outProfileOutbound, connections, new SingBoxBaseSettings());
        JsonObject? outboundParentObj = outboundParentJson["outbounds"] is JsonArray outboundParentOutbounds
            ? FindByType(outboundParentOutbounds, "direct")
            : null;
        JsonObject? outboundChildObj = outboundParentJson["endpoints"] is JsonArray outboundParentEndpoints
            ? FindByType(outboundParentEndpoints, "openconnect")
            : null;
        Check(outboundParentObj is not null &&
            outboundChildObj is not null &&
            outboundChildObj.ContainsKey("detour") &&
            outboundChildObj["detour"]?.GetValue<string>() == outboundParentObj["tag"]?.GetValue<string>() &&
            outboundParentJson["route"]?["final"]?.GetValue<string>() == outboundChildObj["tag"]?.GetValue<string>(),
            "Detour applied from outbound parent to endpoint child");

        var socks = new VpnConnection("conn-socks", "SOCKS child", "outbound", new JsonObject { ["type"] = "socks", ["server"] = "127.0.0.1", ["server_port"] = 1080 });
        var socksConnections = new Dictionary<string, VpnConnection>(connections, StringComparer.Ordinal) { [socks.Id] = socks };
        var socksChild = new VpnNode("node-socks-child", socks.Id);
        var wgParentForSocks = new VpnNode("node-wg-socks-parent", wg.Id, new[] { socksChild });
        var socksCascade = new VpnProfile("prof-socks-cascade", "WG to SOCKS", new[] { wgParentForSocks });
        var socksJson = SingBoxConfigBuilder.Build(socksCascade, socksConnections, new SingBoxBaseSettings());
        var socksParent = FindByType(socksJson["endpoints"]!.AsArray(), "wireguard");
        var socksObj = socksJson["outbounds"] is JsonArray socksOutbounds ? FindByType(socksOutbounds, "socks") : null;
        Check(socksParent is not null && socksObj is not null &&
            socksObj["detour"]?.GetValue<string>() == socksParent["tag"]?.GetValue<string>() &&
            socksJson["route"]?["final"]?.GetValue<string>() == socksObj["tag"]?.GetValue<string>(),
            "Outbound child receives detour to parent tag");

        var selector = new VpnConnection("conn-selector", "Selector", "outbound", new JsonObject { ["type"] = "selector" });
        var selectorConnections = new Dictionary<string, VpnConnection>(connections, StringComparer.Ordinal) { [selector.Id] = selector };
        var selectorChild = new VpnNode("node-selector-child", selector.Id);
        var selectorParent = new VpnNode("node-selector-parent", wg.Id, new[] { selectorChild });
        var selectorProfile = new VpnProfile("prof-selector", "Selector child", new[] { selectorParent });
        bool SelectorChildRejected()
        {
            try { SingBoxConfigBuilder.Build(selectorProfile, selectorConnections, new SingBoxBaseSettings()); return false; }
            catch (InvalidOperationException ex) when (ex.Message.Contains("DetourNotSupported")) { return true; }
        }
        Check(SelectorChildRejected(), "Child without outbound detour is rejected");

        Console.WriteLine($"PASS: {passed} SingBoxConfigBuilder assertions");
        return passed;
    }
}