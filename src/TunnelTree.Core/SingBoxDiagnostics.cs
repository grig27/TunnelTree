using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Redact known credentials structurally; no log is guaranteed safe to share.</summary>
public static class SingBoxDiagnostics
{
    private static bool Sensitive(string key)
    {
        key = key.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        return key.Contains("password") || key.Contains("secret") || key.Contains("token") ||
            key.Contains("privatekey") || key.Contains("presharedkey") || key.Contains("authkey") ||
            key is "key" or "uuid" or "cookie" or "authorization" or "auth" or "username" or "psk";
    }

    public static JsonNode? Redact(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            var result = new JsonObject();
            foreach (var (key, value) in obj)
                result[key] = Sensitive(key) && value is not null ? JsonValue.Create("***") : Redact(value);
            return result;
        }
        if (node is JsonArray array)
        {
            var result = new JsonArray();
            foreach (var item in array) result.Add(Redact(item));
            return result;
        }
        return node?.DeepClone();
    }

    public static Func<string, string> CreateLogRedactor(JsonNode? node)
    {
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        Collect(node, false);
        var ordered = secrets.OrderByDescending(s => s.Length).ToArray();
        return text =>
        {
            foreach (var secret in ordered) text = text.Replace(secret, "***", StringComparison.Ordinal);
            return text;
        };

        void Collect(JsonNode? value, bool sensitive)
        {
            if (value is JsonObject obj)
                foreach (var pair in obj) Collect(pair.Value, sensitive || Sensitive(pair.Key));
            else if (value is JsonArray array)
                foreach (var item in array) Collect(item, sensitive);
            else if (sensitive && value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && !string.IsNullOrEmpty(text))
                secrets.Add(text);
        }
    }
}
