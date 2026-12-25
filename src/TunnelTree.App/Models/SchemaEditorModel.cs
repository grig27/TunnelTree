using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TunnelTree.App.Localization;

namespace TunnelTree.App.Models;

public enum SchemaEditorKind { Constant, Enumeration, String, Boolean, Number, Json }

public sealed record SchemaVariant(string Section, string Protocol, string Id, string? Version, JsonElement Schema);

public sealed record SchemaField(string Name, JsonElement Schema, bool Required, SchemaEditorKind Kind)
{
    public bool Locked => Kind == SchemaEditorKind.Constant;
}

/// <summary>Small projection of the schema for the editor; not a full JSON Schema validator.</summary>
public sealed class SchemaEditorModel
{
    private readonly JsonElement _root;

    public SchemaEditorModel(JsonElement root) => _root = root.Clone();

    public static bool Property(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    public JsonElement Resolve(JsonElement schema)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (Property(schema, "$ref", out var reference) && reference.ValueKind == JsonValueKind.String)
        {
            // Ref siblings have their own semantics; do not silently discard them.
            if (schema.EnumerateObject().Count() != 1)
                return schema;
            string path = reference.GetString()!;
            if (!path.StartsWith("#/", StringComparison.Ordinal) || !visited.Add(path))
                return schema;
            JsonElement current = _root;
            foreach (string part in path[2..].Split('/'))
            {
                string key = part.Replace("~1", "/").Replace("~0", "~");
                if (!Property(current, key, out current))
                    return schema;
            }
            schema = current;
        }
        return schema;
    }

    public IReadOnlyList<SchemaVariant> GetVariants(string section)
    {
        var result = new List<SchemaVariant>();
        if (!Property(_root, "properties", out var properties) ||
            !Property(properties, section, out var array) || !Property(array, "items", out var items))
            return result;
        Visit(items, 0);
        return result.OrderBy(x => x.Protocol, StringComparer.Ordinal).ThenBy(x => x.Version, StringComparer.Ordinal).ToArray();

        void Visit(JsonElement node, int depth)
        {
            if (depth > 32) return;
            node = Resolve(node);
            foreach (string key in new[] { "oneOf", "anyOf" })
            {
                if (Property(node, key, out var variants) && variants.ValueKind == JsonValueKind.Array)
                {
                    foreach (var variant in variants.EnumerateArray()) Visit(variant, depth + 1);
                    return;
                }
            }
            if (!Property(node, "properties", out var fields) || !Property(fields, "type", out var type) ||
                !Property(type, "const", out var constant) || constant.ValueKind != JsonValueKind.String)
                return;
            string protocol = constant.GetString()!;
            string? version = Property(fields, "version", out var versionField) &&
                Property(versionField, "const", out var versionConstant) ? versionConstant.GetRawText() : null;
            var id = $"{section}/{protocol}/{version}/{result.Count}";
            result.Add(new SchemaVariant(section, protocol, id, version, node.Clone()));
        }
    }

    public IReadOnlyList<SchemaField> GetFields(JsonElement objectSchema)
    {
        objectSchema = Resolve(objectSchema);
        var result = new List<SchemaField>();
        if (!Property(objectSchema, "properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
            return result;
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (Property(objectSchema, "required", out var requirements) && requirements.ValueKind == JsonValueKind.Array)
            foreach (var item in requirements.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) required.Add(item.GetString()!);
        foreach (var field in properties.EnumerateObject())
        {
            JsonElement schema = Resolve(field.Value);
            result.Add(new SchemaField(field.Name, schema.Clone(), required.Contains(field.Name), Classify(schema)));
        }
        return result;
    }

    private static SchemaEditorKind Classify(JsonElement schema)
    {
        if (Property(schema, "const", out _)) return SchemaEditorKind.Constant;
        if (Property(schema, "enum", out var values) && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() > 0)
            return SchemaEditorKind.Enumeration;
        if (Property(schema, "$ref", out _) || Property(schema, "oneOf", out _) ||
            Property(schema, "anyOf", out _) || Property(schema, "allOf", out _)) return SchemaEditorKind.Json;
        if (!Property(schema, "type", out var type) || type.ValueKind != JsonValueKind.String) return SchemaEditorKind.Json;
        return type.GetString() switch
        {
            "string" => SchemaEditorKind.String,
            "boolean" => SchemaEditorKind.Boolean,
            "integer" or "number" => SchemaEditorKind.Number,
            _ => SchemaEditorKind.Json
        };
    }

    public static IReadOnlyList<JsonElement> GetChoices(SchemaField field) =>
        Property(field.Schema, "enum", out var values) && values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Select(x => x.Clone()).ToArray() : Array.Empty<JsonElement>();

    public static string InitialText(SchemaField field)
    {
        if (Property(field.Schema, "const", out var constant)) return constant.GetRawText();
        if (field.Kind == SchemaEditorKind.Enumeration) return GetChoices(field)[0].GetRawText();
        if (field.Kind == SchemaEditorKind.Boolean) return "false";
        return "";
    }

    /// <summary>Recognizes JSON syntax, primitive types, enum/const, and direct numeric bounds only.</summary>
    public bool TryParse(SchemaField field, string text, out JsonNode? value, out string? error)
    {
        value = null;
        error = null;
        if (field.Kind == SchemaEditorKind.String)
        {
            value = JsonValue.Create(text);
            return true;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement node = document.RootElement;
            if (!AllowsKind(field.Schema, node, 0))
            {
                error = LocalizationService.Get("Error_SchemaType");
                return false;
            }
            if (field.Kind == SchemaEditorKind.Enumeration &&
                !GetChoices(field).Any(item => JsonElement.DeepEquals(item, node)))
            {
                error = LocalizationService.Get("Error_SchemaEnum");
                return false;
            }
            if (field.Kind == SchemaEditorKind.Constant && Property(field.Schema, "const", out var constant) &&
                !JsonElement.DeepEquals(constant, node))
            {
                error = LocalizationService.Get("Error_SchemaConst");
                return false;
            }
            if (field.Kind == SchemaEditorKind.Number &&
                (Property(field.Schema, "minimum", out _) || Property(field.Schema, "maximum", out _)))
            {
                if (!node.TryGetDecimal(out decimal number))
                {
                    error = LocalizationService.Get("Error_SchemaNumberRange");
                    return false;
                }
                if ((Property(field.Schema, "minimum", out var min) && min.TryGetDecimal(out decimal lower) && number < lower) ||
                    (Property(field.Schema, "maximum", out var max) && max.TryGetDecimal(out decimal upper) && number > upper))
                {
                    error = LocalizationService.Get("Error_SchemaMinMax");
                    return false;
                }
            }
            value = JsonNode.Parse(node.GetRawText());
            return true;
        }
        catch (JsonException)
        {
            error = LocalizationService.Get("Error_SchemaJson");
            return false;
        }
    }

    private bool AllowsKind(JsonElement schema, JsonElement value, int depth)
    {
        if (depth > 32) return true; // deeper constraints are outside this prototype
        schema = Resolve(schema);
        if (schema.ValueKind == JsonValueKind.False) return false;
        foreach (string key in new[] { "anyOf", "oneOf" })
            if (Property(schema, key, out var alternatives) && alternatives.ValueKind == JsonValueKind.Array &&
                !alternatives.EnumerateArray().Any(item => AllowsKind(item, value, depth + 1))) return false;
        if (Property(schema, "allOf", out var intersections) && intersections.ValueKind == JsonValueKind.Array &&
            !intersections.EnumerateArray().All(item => AllowsKind(item, value, depth + 1))) return false;
        if (Property(schema, "type", out var type))
        {
            if (type.ValueKind == JsonValueKind.String) return MatchesType(type.GetString(), value);
            if (type.ValueKind == JsonValueKind.Array)
                return type.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && MatchesType(item.GetString(), value));
        }
        return true;
    }

    private static bool MatchesType(string? type, JsonElement value) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number) && decimal.Truncate(number) == number,
        "number" => value.ValueKind == JsonValueKind.Number,
        "object" => value.ValueKind == JsonValueKind.Object,
        "array" => value.ValueKind == JsonValueKind.Array,
        "null" => value.ValueKind == JsonValueKind.Null,
        _ => true
    };
}

/// <summary>In-memory draft. Unchecked optional properties are absent, even when their editor has a value.</summary>
public sealed class SchemaFieldDraft
{
    public SchemaField Field { get; }
    public bool Included { get; set; }
    public string Text { get; set; } = "";

    public SchemaFieldDraft(SchemaField field)
    {
        Field = field;
        Reset();
    }

    public void LoadValue(JsonNode? value)
    {
        Included = true;
        Text = Field.Kind == SchemaEditorKind.String && value is JsonValue scalar && scalar.TryGetValue<string>(out string? text)
            ? text ?? "" : value?.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact) ?? "null";
    }

    public void Reset()
    {
        Included = Field.Required;
        Text = SchemaEditorModel.InitialText(Field);
    }
}
