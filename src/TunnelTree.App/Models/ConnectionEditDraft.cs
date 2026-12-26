using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TunnelTree.App.Localization;

namespace TunnelTree.App.Models;

/// <summary>Single canonical connection draft; every editor works on a projection, never on catalog data.</summary>
public sealed class ConnectionEditDraft
{
    private readonly SchemaEditorModel _model;
    public SchemaVariant Variant { get; }
    private readonly SchemaField[] _fields;
    private JsonObject _values;
    public JsonObject Values => (JsonObject)_values.DeepClone();

    public ConnectionEditDraft(SchemaEditorModel model, SchemaVariant variant, JsonObject? original)
    {
        _model = model; Variant = variant;
        _fields = model.GetFields(variant.Schema).Where(f => f.Name is not ("tag" or "detour")).ToArray();
        _values = (JsonObject?)original?.DeepClone() ?? new JsonObject();
        _values.Remove("tag"); _values.Remove("detour");
        _values["type"] = variant.Protocol;
        if (variant.Version is not null) _values["version"] = JsonNode.Parse(variant.Version);
    }

    public IReadOnlyList<SchemaFieldDraft> CreateFields() => _fields.Select(field =>
    {
        var draft = new SchemaFieldDraft(field);
        if (_values.TryGetPropertyValue(field.Name, out var value)) draft.LoadValue(value);
        return draft;
    }).ToArray();

    public bool TryApplyJson(string? text, bool requireComplete, out string error)
    {
        try
        {
            using var document = JsonDocument.Parse(text ?? "");
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            { error = LocalizationService.Get("Error_JsonObject"); return false; }
            // Prevent ambiguous/double fields and avoid printing imported secrets in syntax errors.
            if (HasDuplicateProperties(document.RootElement))
            { error = LocalizationService.Get("Error_JsonDuplicate"); return false; }
            return TryApplyValues(JsonNode.Parse(document.RootElement.GetRawText())!.AsObject(), requireComplete, out error);
        }
        catch (JsonException ex) { error = LocalizationService.Format("Error_InvalidJson") + $" (line {ex.LineNumber + 1}, position {ex.BytePositionInLine + 1})."; return false; }
    }

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Any(HasDuplicateProperties);
        if (element.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return element.EnumerateObject().Any(p => !names.Add(p.Name) || HasDuplicateProperties(p.Value));
    }

    public bool TryApplyFields(IReadOnlyList<SchemaFieldDraft> fields, bool requireComplete, out string error)
    {
        var values = Values;
        foreach (var draft in fields)
        {
            if (!draft.Included) { values.Remove(draft.Field.Name); continue; }
            // Required but not yet filled in a new draft is allowed when changing modes.
            if (!requireComplete && draft.Field.Required && draft.Text.Length == 0) { values.Remove(draft.Field.Name); continue; }
            if (!_model.TryParse(draft.Field, draft.Text, out var value, out string? issue))
            { error = draft.Field.Name + ": " + issue; return false; }
            values[draft.Field.Name] = value?.DeepClone();
        }
        return TryApplyValues(values, requireComplete, out error);
    }

    public bool TryApplyValues(JsonObject values, bool requireComplete, out string error)
    {
        error = "";
        if (values.ContainsKey("tag") || values.ContainsKey("detour"))
        { error = LocalizationService.Get("Error_TagDetourGenerated"); return false; }
        if (values["type"] is not JsonValue type || !type.TryGetValue<string>(out string? protocol) || protocol != Variant.Protocol)
        { error = LocalizationService.Get("Error_JsonTypeMismatch"); return false; }
        if (Variant.Version is not null && values["version"]?.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact) != Variant.Version)
        { error = LocalizationService.Get("Error_JsonVersionMismatch"); return false; }
        if (values.ContainsKey(TunnelTree.Core.WireGuardIni.DnsMetadataField))
        {
            try { _ = TunnelTree.Core.WireGuardIni.ReadDnsServers(values); }
            catch (InvalidOperationException ex) { error = ex.Message; return false; }
        }
        foreach (var field in _fields)
        {
            if (!values.TryGetPropertyValue(field.Name, out var value))
            {
                if (field.Required && requireComplete) { error = LocalizationService.Format("Error_RequiredField", field.Name); return false; }
                continue;
            }
            string text;
            if (field.Kind == SchemaEditorKind.String)
            {
                if (value is not JsonValue scalar || !scalar.TryGetValue<string>(out string? str))
                { error = field.Name + ": " + LocalizationService.Get("Error_ExpectedString"); return false; }
                text = str ?? "";
            }
            else text = value?.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact) ?? "null";
            if (!_model.TryParse(field, text, out _, out string? issue))
            { error = field.Name + ": " + issue; return false; }
        }
        _values = (JsonObject)values.DeepClone();
        return true;
    }
}
