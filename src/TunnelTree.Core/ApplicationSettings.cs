using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Windows tray and startup preferences. Missing fields keep the documented defaults.</summary>
public sealed class TraySettings
{
    public static TraySettings Default { get; } = new();

    public bool MinimizeToTray { get; }
    public bool CloseToTray { get; }
    public bool StartMinimized { get; }
    public bool StartWithWindows { get; }

    public TraySettings(bool minimizeToTray = true, bool closeToTray = true,
        bool startMinimized = false, bool startWithWindows = false)
    {
        MinimizeToTray = minimizeToTray;
        CloseToTray = closeToTray;
        StartMinimized = startMinimized;
        StartWithWindows = startWithWindows;
    }

    public JsonObject WriteJson() => new()
    {
        ["minimizeToTray"] = MinimizeToTray,
        ["closeToTray"] = CloseToTray,
        ["startMinimized"] = StartMinimized,
        ["startWithWindows"] = StartWithWindows
    };

    public static TraySettings Read(JsonNode? node)
    {
        if (node is null) return Default;
        if (node is not JsonObject json) throw new ArgumentException("Tray settings must be an object.");
        return new(
            ReadBool(json, "minimizeToTray", true),
            ReadBool(json, "closeToTray", true),
            ReadBool(json, "startMinimized", false),
            ReadBool(json, "startWithWindows", false));
    }

    private static bool ReadBool(JsonObject json, string name, bool fallback)
    {
        if (json[name] is null) return fallback;
        return json[name]!.GetValue<bool>();
    }
}

/// <summary>Application preferences only. The catalog belongs to TunnelTreeConfiguration.</summary>
public sealed class ApplicationSettings
{
    public const int FormatVersion = 2;
    public int Version => FormatVersion;
    public string StorageDirectory { get; }
    public string Language { get; }
    public string Theme { get; }
    public string SingBoxPath { get; }
    public SingBoxBaseSettings BaseSettings { get; }
    public TraySettings Tray { get; }
    // Read-only migration input for old settings.json. Never written to the new format.
    public IReadOnlyList<VpnConnection> LegacyConnections { get; }
    public bool RequiresMigration { get; }

    public ApplicationSettings(string storageDirectory = "data", string language = "system", string theme = "System",
        string singBoxPath = "", SingBoxBaseSettings? baseSettings = null,
        IReadOnlyList<VpnConnection>? legacyConnections = null, bool requiresMigration = false,
        TraySettings? tray = null)
    {
        if (string.IsNullOrWhiteSpace(storageDirectory)) throw new ArgumentException("Data directory must not be empty.");
        StorageDirectory = storageDirectory;
        Language = NormalizeLanguage(language);
        Theme = theme;
        SingBoxPath = singBoxPath;
        BaseSettings = baseSettings ?? new SingBoxBaseSettings(
            logging: new LoggingSettings(true, "info", true),
            localProxy: new LocalProxySettings(true));
        if (BaseSettings.Tun is null) BaseSettings = BaseSettings.WithTun(SingBoxRuntimePolicy.AutomaticTunSettings);
        Tray = tray ?? TraySettings.Default;
        LegacyConnections = legacyConnections ?? Array.Empty<VpnConnection>();
        RequiresMigration = requiresMigration;
    }

    public static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "system";
        string value = language.Trim();
        if (value.Equals("system", StringComparison.OrdinalIgnoreCase)) return "system";
        if (value.Equals("en", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
            return "en";
        if (value.Equals("ru", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("ru-", StringComparison.OrdinalIgnoreCase))
            return "ru";
        return "system";
    }

    public JsonObject WriteJson() => new()
    {
        ["version"] = Version, ["storageDirectory"] = StorageDirectory, ["language"] = Language,
        ["theme"] = Theme, ["singBoxPath"] = SingBoxPath, ["singBox"] = BaseSettings.WriteJson(),
        ["tray"] = Tray.WriteJson()
    };

    public static ApplicationSettingsReadResult TryRead(JsonObject? json, string? sourcePath = null)
    {
        try
        {
            if (json is null) throw new ArgumentException("Settings document must be an object.");
            int version = json["version"]?.GetValue<int>() ?? 0;
            if (version is not (1 or FormatVersion)) throw new ArgumentException($"Unsupported settings version {version}.");
            var storage = json["storageDirectory"]?.GetValue<string>() ?? throw new ArgumentException("Missing storageDirectory.");
            SingBoxBaseSettings? baseSettings = null;
            if (json["singBox"] is JsonObject baseJson)
            {
                var result = SingBoxBaseSettings.TryRead(baseJson, sourcePath);
                if (!result.Succeeded) return new(null, result.Errors, false);
                baseSettings = result.Settings;
            }
            else if (version == FormatVersion) throw new ArgumentException("Missing singBox settings.");
            IReadOnlyList<VpnConnection>? legacy = null;
            if (version == 1 && json["connections"] is JsonArray connections)
            {
                var result = TunnelTreeConfigurationSerializer.TryRead(new JsonObject
                { ["version"] = TunnelTreeConfiguration.FormatVersion, ["connections"] = connections.DeepClone(), ["profiles"] = new JsonArray() });
                if (!result.Succeeded) return new(null, result.Errors, false);
                legacy = result.Configuration!.Connections;
            }
            return new(new ApplicationSettings(storage, json["language"]?.GetValue<string>() ?? "system",
                json["theme"]?.GetValue<string>() ?? "System", json["singBoxPath"]?.GetValue<string>() ?? "",
                baseSettings, legacy, version == 1, TraySettings.Read(json["tray"])), Array.Empty<VpnProfileValidationError>(), true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { return new(null, new[] { new VpnProfileValidationError("InvalidSettings", ex.Message, sourcePath ?? "") }, false); }
    }
}

public sealed record ApplicationSettingsReadResult(ApplicationSettings? Settings, IReadOnlyList<VpnProfileValidationError> Errors, bool Succeeded);

public static class ApplicationSettingsStorage
{
    public static ApplicationSettingsReadResult Load(string path)
    {
        var primary = Read(path);
        if (primary.Succeeded) return primary;
        var backup = Read(path + ".bak");
        if (!backup.Succeeded) return primary;
        var errors = new List<VpnProfileValidationError>(primary.Errors) { new("RestoredFromBackup", "Settings loaded from backup.", path) };
        return new(backup.Settings, errors, true);
    }

    public static void Save(ApplicationSettings settings, string path) =>
        AtomicJsonFile.Save(path, settings.WriteJson(), json => ApplicationSettings.TryRead(json).Succeeded);

    private static ApplicationSettingsReadResult Read(string path)
    {
        try { return ApplicationSettings.TryRead(JsonNode.Parse(File.ReadAllText(path)) as JsonObject, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { return new(null, new[] { new VpnProfileValidationError("FileReadError", ex.Message, path) }, false); }
    }
}
