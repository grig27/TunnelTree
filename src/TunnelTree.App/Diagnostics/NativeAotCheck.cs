using System;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using TunnelTree.App.Services;
using TunnelTree.Core;

namespace TunnelTree.App.Diagnostics;

// Non-interactive check for the published executable. No user files or network access.
internal static class NativeAotCheck
{
    internal static int Run()
    {
        if (RuntimeFeature.IsDynamicCodeSupported) return 10;
        try
        {
            var target = VpnRoutingPlan.NodeTarget("node");
            var routing = new VpnRoutingPlan(target,
                [new VpnRouteGroup("test", 10, true,
                    [new VpnRouteRule("domain", "example.com", target)])]);
            var profile = new VpnProfile("profile", "Test", [new VpnNode("node", "connection")], routing);
            string json = VpnProfileSerializer.Write(profile).ToJsonString(TunnelTreeJson.Indented);
            var result = VpnProfileSerializer.TryRead(JsonNode.Parse(json) as JsonObject);
            if (!result.Succeeded || result.Profile?.Routing?.FinalTarget != target ||
                result.Profile.Routing.Groups[0].Rules[0].Values != "example.com")
                return 11;

            using var schema = SingBoxSchemaProvider.LoadBundled();
            if (!schema.RootElement.TryGetProperty("$defs", out _)) return 12;
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 13;
        }
    }
}
