using System;
using System.IO;
using System.Text.Json;

namespace TunnelTree.App.Services;

/// <summary>Presentation only: never changes schema constraints or configuration values.</summary>
public sealed record SchemaFieldPresentation(
    string Title, string? Description, string? Group, int? Order,
    string? Editor, bool Sensitive);

/// <summary>Loads immutable bundled UI catalogs, independent from the current kernel schema.</summary>
public sealed class SchemaPresentationCatalog
{
    private readonly JsonElement _english;
    private readonly JsonElement _localized;
    private readonly JsonElement _ui;

    public string Language { get; }

    private SchemaPresentationCatalog(string language, JsonElement english, JsonElement localized, JsonElement ui)
    {
        Language = language;
        _english = english;
        _localized = localized;
        _ui = ui;
    }

    public static SchemaPresentationCatalog LoadBundled(string language)
    {
        string selected = string.Equals(language, "ru-RU", StringComparison.OrdinalIgnoreCase) ? "ru-RU" : "en-US";
        JsonElement english = ReadResource("TunnelTree.Localization.en-US.json");
        JsonElement localized = selected == "en-US" ? english : ReadResource("TunnelTree.Localization.ru-RU.json");
        return new SchemaPresentationCatalog(selected, english, localized, ReadResource("TunnelTree.SingBox.Ui.json"));
    }

    /// <param name="fieldName">Exact schema property name, not a translated name.</param>
    /// <param name="section">Optional endpoints, inbounds or outbounds section.</param>
    /// <param name="protocol">Optional exact protocol discriminator.</param>
    /// <param name="fieldPath">Logical path, for example peers[].public_key. Defaults to fieldName.</param>
    public SchemaFieldPresentation ResolveField(
        string fieldName, string? section = null, string? protocol = null, string? fieldPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldName);
        fieldPath ??= fieldName;
        JsonElement localSpecific = Specific(_localized, section, protocol, fieldPath);
        JsonElement localCommon = Get(_localized, "common", fieldName);
        JsonElement englishSpecific = Specific(_english, section, protocol, fieldPath);
        JsonElement englishCommon = Get(_english, "common", fieldName);
        JsonElement uiSpecific = Specific(_ui, section, protocol, fieldPath);
        JsonElement uiCommon = Get(_ui, "common", fieldName);

        return new SchemaFieldPresentation(
            Text(localSpecific, "title") ?? Text(localCommon, "title") ??
                Text(englishSpecific, "title") ?? Text(englishCommon, "title") ?? fieldName,
            Text(localSpecific, "description") ?? Text(localCommon, "description") ??
                Text(englishSpecific, "description") ?? Text(englishCommon, "description"),
            Text(uiSpecific, "group") ?? Text(uiCommon, "group"),
            Number(uiSpecific, "order") ?? Number(uiCommon, "order"),
            Text(uiSpecific, "editor") ?? Text(uiCommon, "editor"),
            IsTrue(uiSpecific, "sensitive") || IsTrue(uiCommon, "sensitive"));
    }

    public string ResolveProtocolTitle(string section, string protocol) =>
        Text(Get(_localized, section, protocol), "title") ??
        Text(Get(_english, section, protocol), "title") ?? protocol;

    public string ResolveGroupTitle(string group) =>
        StringValue(Get(_localized, "groups", group)) ??
        StringValue(Get(_english, "groups", group)) ?? group;

    public int? ResolveGroupOrder(string group) => Number(Get(_ui, "groups", group), "order");

    private static JsonElement Specific(JsonElement root, string? section, string? protocol, string path) =>
        section is null || protocol is null ? default : Get(root, section, protocol, "fields", path);

    private static JsonElement ReadResource(string resource)
    {
        using Stream stream = typeof(SchemaPresentationCatalog).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Missing presentation resource: {resource}");
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Number(root, "format_version") != 1)
            throw new InvalidDataException($"Unsupported presentation catalog format: {resource}");
        return root.Clone();
    }

    private static JsonElement Get(JsonElement root, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(key, out JsonElement value))
                return default;
            root = value;
        }
        return root;
    }

    private static string? Text(JsonElement root, string key) => StringValue(Get(root, key));
    private static string? StringValue(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int? Number(JsonElement root, string key)
    {
        JsonElement value = Get(root, key);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;
    }
    private static bool IsTrue(JsonElement root, string key) => Get(root, key).ValueKind == JsonValueKind.True;
}
