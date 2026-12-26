using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Result of <see cref="VpnProfileSerializer.TryRead"/>: best-effort profile plus collected errors.</summary>
public sealed record VpnProfileReadResult(
    VpnProfile? Profile,
    IReadOnlyList<VpnProfileValidationError> Errors,
    bool Succeeded)
{
    public static VpnProfileReadResult Success(VpnProfile profile) =>
        new(profile, Array.Empty<VpnProfileValidationError>(), true);

    public static VpnProfileReadResult Failure(IReadOnlyList<VpnProfileValidationError> errors) =>
        new(null, errors, false);
}

/// <summary>
/// JSON (de)serialization of <see cref="VpnProfile"/> using System.Text.Json.Nodes only.
/// Unknown fields inside <c>settings</c> objects are preserved verbatim; top-level unknown fields are ignored.
/// </summary>
public static class VpnProfileSerializer
{
    public static JsonObject Write(VpnProfile profile)
    {
        if (profile is null) throw new ArgumentNullException(nameof(profile));

        var nodes = new JsonArray();
        foreach (var root in profile.RootNodes)
            if (root is not null)
                nodes.Add(root.WriteJson());

        var result = new JsonObject
        {
            ["id"] = profile.Id,
            ["name"] = profile.Name,
            ["nodes"] = nodes
        };
        if (profile.Routing is not null) result["routing"] = profile.Routing.WriteJson();
        if (profile.DnsStrategy is not null) result["dnsStrategy"] = profile.DnsStrategy;
        if (profile.DnsSource is not null) result["dnsSource"] = profile.DnsSource;
        return result;
    }

    public static VpnProfileReadResult TryRead(JsonObject? json, IReadOnlySet<string>? connectionIds = null)
    {
        var errors = new List<VpnProfileValidationError>();
        if (json is null)
        {
            errors.Add(new VpnProfileValidationError("InvalidDocument", "Profile document is not a JSON object.", ""));
            return VpnProfileReadResult.Failure(errors);
        }

        string id = ReadString(json, "id", "id", "InvalidProfileId", errors) ?? "";
        string name = ReadString(json, "name", "name", "InvalidProfileName", errors) ?? "";

        var nodes = ReadNodeList(json, "nodes", errors);

        if (string.IsNullOrWhiteSpace(id)) { errors.Add(new("InvalidProfileId", "Profile id is required.", "id")); return VpnProfileReadResult.Failure(errors); }
        string? dnsStrategy = ReadDnsStrategy(json, "dnsStrategy", errors);
        VpnProfile profile;
        try
        {
            profile = new VpnProfile(id, name, nodes.Where(n => n is not null).Select(n => n!).ToArray(), VpnRoutingPlan.Read(json, errors), dnsStrategy, ReadDnsSource(json, "dnsSource", errors));
        }
        catch (ArgumentException exception)
        {
            errors.Add(new VpnProfileValidationError("InvalidDnsStrategy", exception.Message, "dnsStrategy"));
            return VpnProfileReadResult.Failure(errors);
        }
        errors.AddRange(profile.Validate(connectionIds));
        return new VpnProfileReadResult(profile, errors.ToImmutableArray(), errors.Count == 0);
    }

    internal static string? ReadDnsSource(JsonObject json, string path, List<VpnProfileValidationError> errors)
    {
        if (!json.TryGetPropertyValue("dnsSource", out var value) || value is null) return null;
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out string? source) && source is not null &&
            (source == VpnProfile.SplitDns || (source.StartsWith(VpnRoutingPlan.NodePrefix, StringComparison.Ordinal) && source.Length > VpnRoutingPlan.NodePrefix.Length))) return source;
        errors.Add(new("InvalidDnsSource", "dnsSource must be split or node:ID.", path));
        return null;
    }

    internal static string? ReadDnsStrategy(JsonObject json, string path, List<VpnProfileValidationError> errors)
    {
        if (!json.TryGetPropertyValue("dnsStrategy", out var value) || value is null)
            return null;
        if (value is JsonValue text && text.GetValueKind() == JsonValueKind.String)
        {
            string raw = text.GetValue<string>() ?? "";
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("default", StringComparison.OrdinalIgnoreCase))
                return null;
            if (DnsQueryStrategy.IsSupported(raw)) return raw;
        }
        errors.Add(new VpnProfileValidationError("InvalidDnsStrategy", "dnsStrategy must be prefer_ipv4, prefer_ipv6, ipv4_only or ipv6_only.", path));
        return null;
    }

    private static List<VpnNode?> ReadNodeList(JsonObject json, string key, List<VpnProfileValidationError> errors)
    {
        if (!json.TryGetPropertyValue(key, out var value) || value is not JsonArray array)
        {
            errors.Add(new VpnProfileValidationError("InvalidNodes", $"'{key}' is missing or not an array.", key));
            return new List<VpnNode?>();
        }

        return ParseNodeEntries(array, key, errors);
    }

    private static List<VpnNode?> ParseNodeEntries(JsonArray array, string pathPrefix, List<VpnProfileValidationError> errors)
    {
        var result = new List<VpnNode?>();
        for (int i = 0; i < array.Count; i++)
        {
            string path = $"{pathPrefix}[{i}]";
            if (array[i] is not JsonObject nodeJson)
            {
                errors.Add(new VpnProfileValidationError("InvalidNode", "Node entry is not a JSON object.", path));
                result.Add(null);
                continue;
            }

            string? id = ReadString(nodeJson, "id", path + "/id", "InvalidNodeId", errors);

            string? connectionId = null;
            if (nodeJson.TryGetPropertyValue("connectionId", out var referenceValue) && referenceValue is JsonValue reference)
            {
                if (reference.GetValueKind() == JsonValueKind.String)
                    connectionId = reference.GetValue<string>();
                if (string.IsNullOrWhiteSpace(connectionId))
                    connectionId = null;
            }

            IReadOnlyList<VpnNode> children = Array.Empty<VpnNode>();
            if (nodeJson.TryGetPropertyValue("children", out var childrenValue))
            {
                if (childrenValue is JsonArray childrenArray)
                    children = ParseNodeEntries(childrenArray, path + "/children", errors).Where(n => n is not null).Select(n => n!).ToArray();
                else if (childrenValue is not null)
                    errors.Add(new VpnProfileValidationError("InvalidNodeChildren", "'children' is not an array.", path + "/children"));
            }

            if (id is null)
            {
                result.Add(null);
                continue;
            }

            try
            {
                result.Add(new VpnNode(id, connectionId, children));
            }
            catch (ArgumentException exception)
            {
                errors.Add(new VpnProfileValidationError("InvalidNode", exception.Message, path));
                result.Add(null);
            }
        }

        return result;
    }

    private static string? ReadString(JsonObject json, string key, string path, string code, List<VpnProfileValidationError> errors)
    {
        if (!json.TryGetPropertyValue(key, out var value))
            return null;
        if (value is JsonValue text && text.GetValueKind() == JsonValueKind.String)
        {
            string raw = text.GetValue<string>()!;
            if (!string.IsNullOrWhiteSpace(raw))
                return raw;
        }
        errors.Add(new VpnProfileValidationError(code, $"'{key}' is missing or not a non-empty string.", path));
        return null;
    }
}
