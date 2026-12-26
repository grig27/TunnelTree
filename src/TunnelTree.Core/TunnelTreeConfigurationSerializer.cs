using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>
/// JSON (de)serialization of <see cref="TunnelTreeConfiguration"/> using System.Text.Json.Nodes only.
/// Unknown fields inside connection <c>settings</c> are preserved verbatim; top-level unknown fields are ignored.
/// </summary>
public static class TunnelTreeConfigurationSerializer
{
    public static JsonObject Write(TunnelTreeConfiguration configuration)
    {
        if (configuration is null) throw new ArgumentNullException(nameof(configuration));

        var connections = new JsonArray();
        foreach (var connection in configuration.Connections)
            connections.Add(connection?.WriteJson());

        var profiles = new JsonArray();
        foreach (var profile in configuration.Profiles)
            if (profile is not null)
                profiles.Add(WriteProfile(profile));

        return new JsonObject
        {
            ["version"] = configuration.Version,
            ["connections"] = connections,
            ["profiles"] = profiles
        };
    }

    public static TunnelTreeConfigurationReadResult TryRead(JsonObject? json, string? sourcePath = null, List<VpnProfileValidationError>? errors = null)
    {
        errors ??= new List<VpnProfileValidationError>();
        if (json is null)
        {
            errors.Add(new VpnProfileValidationError("InvalidDocument", "Configuration document is not a JSON object.", sourcePath ?? ""));
            return new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
        }

        if (json.Count == 0)
        {
            errors.Add(new VpnProfileValidationError("InvalidDocument", "Configuration document is empty.", sourcePath ?? ""));
            return new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
        }

        int version = ReadInt32(json, "version", sourcePath + "/version", "InvalidVersion", errors) ?? 0;

        var connections = ReadConnectionList(json, sourcePath, errors);
        var profiles = ReadProfileList(json, sourcePath, errors);

        var configuration = new TunnelTreeConfiguration(version,
            connections.Where(c => c is not null).Select(c => c!).ToArray(),
            profiles.Where(p => p is not null).Select(p => p!).ToArray());

        errors.AddRange(configuration.Validate());
        bool succeeded = errors.Count == 0;
        return new TunnelTreeConfigurationReadResult(configuration, errors.ToImmutableArray(), succeeded);
    }

    internal static JsonObject WriteProfile(VpnProfile profile)
    {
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

    private static List<VpnConnection?> ReadConnectionList(JsonObject json, string? sourcePath, List<VpnProfileValidationError> errors)
    {
        var result = new List<VpnConnection?>();
        if (!json.TryGetPropertyValue("connections", out var value) || value is not JsonArray array)
        {
            errors.Add(new VpnProfileValidationError("InvalidConnections", "'connections' is missing or not an array.", sourcePath + "/connections"));
            return result;
        }

        for (int i = 0; i < array.Count; i++)
        {
            string path = $"{sourcePath}/connections[{i}]";
            if (array[i] is not JsonObject connectionJson)
            {
                errors.Add(new VpnProfileValidationError("InvalidConnection", "Connection entry is not a JSON object.", path));
                result.Add(null);
                continue;
            }

            string? id = ReadString(connectionJson, "id", path + "/id", "InvalidConnectionId", errors);
            string? name = ReadString(connectionJson, "name", path + "/name", "InvalidConnectionName", errors);
            string? section = ReadString(connectionJson, "section", path + "/section", "InvalidConnectionSection", errors);

            JsonObject? settings = null;
            if (connectionJson.TryGetPropertyValue("settings", out var settingsValue))
            {
                if (settingsValue is JsonObject settingsObject)
                    settings = settingsObject;
                else if (settingsValue is not null)
                    errors.Add(new VpnProfileValidationError("InvalidConnectionSettings", "'settings' is not a JSON object.", path + "/settings"));
            }

            if (id is null || name is null || section is null)
            {
                result.Add(null);
                continue;
            }

            try
            {
                result.Add(new VpnConnection(id, name, section, settings));
            }
            catch (ArgumentException exception)
            {
                errors.Add(new VpnProfileValidationError("InvalidConnection", exception.Message, path));
                result.Add(null);
            }
        }

        return result;
    }

    private static List<VpnProfile?> ReadProfileList(JsonObject json, string? sourcePath, List<VpnProfileValidationError> errors)
    {
        var result = new List<VpnProfile?>();
        if (!json.TryGetPropertyValue("profiles", out var value) || value is not JsonArray array)
        {
            errors.Add(new VpnProfileValidationError("InvalidProfiles", "'profiles' is missing or not an array.", sourcePath + "/profiles"));
            return result;
        }

        for (int i = 0; i < array.Count; i++)
        {
            string path = $"{sourcePath}/profiles[{i}]";
            if (array[i] is not JsonObject profileJson)
            {
                errors.Add(new VpnProfileValidationError("InvalidProfile", "Profile entry is not a JSON object.", path));
                result.Add(null);
                continue;
            }

            string? id = ReadString(profileJson, "id", path + "/id", "InvalidProfileId", errors);
            string? name = ReadString(profileJson, "name", path + "/name", "InvalidProfileName", errors);

            IReadOnlyList<VpnNode> rootNodes = Array.Empty<VpnNode>();
            if (profileJson.TryGetPropertyValue("nodes", out var nodesValue))
            {
                if (nodesValue is JsonArray nodesArray)
                    rootNodes = ParseNodeEntries(nodesArray, path + "/nodes", errors).Where(n => n is not null).Select(n => n!).ToArray();
                else
                    errors.Add(new VpnProfileValidationError("InvalidProfileNodes", "'nodes' is not an array.", path + "/nodes"));
            }

            else errors.Add(new("InvalidProfileNodes", "Missing nodes array.", path + "/nodes"));

            if (id is null || name is null)
            {
                result.Add(null);
                continue;
            }

            try
            {
                string? dnsStrategy = VpnProfileSerializer.ReadDnsStrategy(profileJson, path + "/dnsStrategy", errors);
                result.Add(new VpnProfile(id, name, rootNodes, VpnRoutingPlan.Read(profileJson, errors), dnsStrategy, VpnProfileSerializer.ReadDnsSource(profileJson, path + "/dnsSource", errors)));
            }
            catch (ArgumentException exception)
            {
                errors.Add(new VpnProfileValidationError("InvalidProfile", exception.Message, path));
                result.Add(null);
            }
        }

        return result;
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

    private static int? ReadInt32(JsonObject json, string key, string path, string code, List<VpnProfileValidationError> errors)
    {
        if (!json.TryGetPropertyValue(key, out var value))
            return null;
        if (value is JsonValue number && number.GetValueKind() == JsonValueKind.Number)
        {
            try
            {
                return number.GetValue<int>();
            }
            catch (Exception)
            {
                errors.Add(new VpnProfileValidationError(code, $"'{key}' is not a valid 32-bit integer.", path));
                return null;
            }
        }
        errors.Add(new VpnProfileValidationError(code, $"'{key}' is missing or not a number.", path));
        return null;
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
