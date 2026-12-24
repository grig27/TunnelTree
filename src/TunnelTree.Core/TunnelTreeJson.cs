using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TunnelTree.Core;

// Explicit metadata keeps settings and routing serialization independent of reflection.
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(VpnRoutingPlan))]
[JsonSerializable(typeof(JsonNode))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonArray))]
[JsonSerializable(typeof(JsonValue))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(ulong))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(decimal))]
internal partial class TunnelTreeJsonContext : JsonSerializerContext { }

public static class TunnelTreeJson
{
    // JsonNode.WriteTo writes the DOM itself; options supply metadata if a CLR value needs it.
    public static JsonSerializerOptions Compact { get; } = Create(false);
    public static JsonSerializerOptions Indented { get; } = Create(true);
    public static JsonSerializerOptions Readable { get; } = Create(true, JavaScriptEncoder.UnsafeRelaxedJsonEscaping);

    private static JsonSerializerOptions Create(bool indented, JavaScriptEncoder? encoder = null)
    {
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = TunnelTreeJsonContext.Default,
            WriteIndented = indented,
            Encoder = encoder
        };
        options.MakeReadOnly();
        return options;
    }
}
