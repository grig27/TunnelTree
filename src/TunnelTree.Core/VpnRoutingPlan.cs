using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Rules target node instances, never catalog entries. Smaller priorities are evaluated first;
/// equal priorities retain the stored order. Group and rule ordering is independent of topology.</summary>
public sealed record VpnRouteRule(string Kind, string Values, string Target, int Priority = 10, bool Enabled = true);
public sealed class VpnRouteGroup
{
    public string Name { get; }
    public int Priority { get; }
    public bool Enabled { get; }
    public IReadOnlyList<VpnRouteRule> Rules { get; }
    public VpnRouteGroup(string name, int priority, bool enabled, IReadOnlyList<VpnRouteRule> rules)
    {
        Name = name;
        Priority = priority;
        Enabled = enabled;
        Rules = Array.AsReadOnly(rules.ToArray());
    }
}

public sealed class VpnRoutingPlan
{
    public const string Direct = "direct";
    public const string DirectTag = "tt-route-direct";
    public const string NodePrefix = "node:";
    public static IReadOnlyList<string> Kinds { get; } = Array.AsReadOnly(new[]
        { "ip_cidr", "domain", "domain_suffix", "process_name", "process_path" });
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string FinalTarget { get; }
    public IReadOnlyList<VpnRouteGroup> Groups { get; }

    public VpnRoutingPlan(string finalTarget, IReadOnlyList<VpnRouteGroup> groups)
    {
        FinalTarget = finalTarget;
        Groups = Array.AsReadOnly(groups.ToArray());
    }

    public static string NodeTarget(string nodeId) => NodePrefix + nodeId;
    public static string[] ValuesOf(string? values) => (values ?? "").Split(new[] { '\r', '\n', ',' },
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).ToArray();

    public IEnumerable<VpnRouteRule> OrderedRules() => Groups.OrderBy(g => g.Priority).Where(g => g.Enabled)
        .SelectMany(g => g.Rules.OrderBy(r => r.Priority).Where(r => r.Enabled));

    public IReadOnlyList<VpnProfileValidationError> Validate(IReadOnlySet<string> ids)
    {
        var errors = new List<VpnProfileValidationError>();
        void Error(string message, string path) => errors.Add(new("InvalidRouting", message, path));
        bool ValidTarget(string? target) => target == Direct ||
            (target?.StartsWith(NodePrefix, StringComparison.Ordinal) == true && ids.Contains(target[NodePrefix.Length..]));
        if (!ValidTarget(FinalTarget)) Error("Choose a valid default route (a node or Direct).", "routing/finalTarget");
        for (int i = 0; i < Groups.Count; i++)
        {
            var group = Groups[i];
            string path = $"routing/groups/{i}";
            if (group is null) { Error("Invalid routing group.", path); continue; }
            if (string.IsNullOrWhiteSpace(group.Name)) Error("Routing group name is required.", path);
            if (group.Priority < 0) Error("Group priority must be non-negative.", path);
            for (int j = 0; j < group.Rules.Count; j++)
            {
                var rule = group.Rules[j];
                string rp = $"{path}/rules/{j}";
                if (rule is null) { Error("Invalid routing rule.", rp); continue; }
                if (!ValidTarget(rule.Target)) Error("Routing rule references an unknown node.", rp);
                if (rule.Priority < 0) Error("Rule priority must be non-negative.", rp);
                if (!ValidCondition(rule.Kind, ValuesOf(rule.Values))) Error("Invalid or empty condition: " + rule.Kind, rp);
            }
        }
        return errors;
    }

    internal static bool ValidCondition(string? kind, IReadOnlyList<string> values) =>
        kind is not null && Kinds.Contains(kind) && values.Count > 0 && values.All(v =>
            !string.IsNullOrWhiteSpace(v) && (kind switch
            {
                "ip_cidr" => System.Net.IPNetwork.TryParse(v, out _) || IPAddress.TryParse(v, out _),
                "domain" or "domain_suffix" => Uri.CheckHostName(v.TrimStart('.')) == UriHostNameType.Dns &&
                    !v.Contains('*') && !v.Any(char.IsWhiteSpace),
                "process_name" => !v.Contains('/') && !v.Contains('\\'),
                _ => true
            }));

    internal JsonObject WriteJson() => JsonSerializer.SerializeToNode(this, Options)!.AsObject();

    internal static VpnRoutingPlan? Read(JsonObject profile, List<VpnProfileValidationError> errors)
    {
        if (!profile.TryGetPropertyValue("routing", out var value)) return null; // Legacy profile.
        try
        {
            if (value is not JsonObject obj || obj["finalTarget"] is not JsonValue ||
                obj["groups"] is not JsonArray groups) throw new JsonException();
            // Require explicit core fields instead of silently interpreting a damaged plan as Direct.
            foreach (var group in groups)
            {
                if (group is not JsonObject g || g["name"] is not JsonValue || g["priority"] is not JsonValue ||
                    g["enabled"] is not JsonValue || g["rules"] is not JsonArray rules) throw new JsonException();
                foreach (var item in rules)
                    if (item is not JsonObject r || new[] { "kind", "values", "target", "priority", "enabled" }.Any(k => r[k] is not JsonValue))
                        throw new JsonException();
            }
            return value.Deserialize<VpnRoutingPlan>(Options) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            errors.Add(new("InvalidRouting", "Invalid routing plan format.", "routing"));
            return null;
        }
    }
}
