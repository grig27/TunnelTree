using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>
/// Portable application settings: storage directory, format version, and the global connection catalog.
/// Persisted as a JSON document next to the portable data directory; atomic writes via temp+rename.
/// </summary>
public sealed class ApplicationSettings
{
    public const int FormatVersion = 1;

    public int Version { get; }
    public string StorageDirectory { get; }
    public IReadOnlyList<VpnConnection> Connections { get; }
    public string Language { get; }
    public string Theme { get; }
    public string SingBoxPath { get; }

    public ApplicationSettings(int version, string storageDirectory, IReadOnlyList<VpnConnection>? connections = null)
        : this(version, storageDirectory, connections, "en-US", "System", string.Empty)
    {
    }

    public ApplicationSettings(int version, string storageDirectory, IReadOnlyList<VpnConnection>? connections, string language, string theme, string singBoxPath)
    {
        Version = version;
        StorageDirectory = storageDirectory ?? throw new ArgumentNullException(nameof(storageDirectory));
        Connections = connections is null ? Array.Empty<VpnConnection>() : CopyConnections(connections);
        Language = language ?? "en-US";
        Theme = theme ?? "System";
        SingBoxPath = singBoxPath ?? string.Empty;
    }

    private static IReadOnlyList<VpnConnection> CopyConnections(IReadOnlyList<VpnConnection> source)
    {
        var copy = new VpnConnection[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i] ?? throw new ArgumentException("Connection entry must not be null.", nameof(source));
        return copy;
    }

    public JsonObject WriteJson()
    {
        var connections = new JsonArray();
        foreach (var connection in Connections)
            connections.Add(connection?.WriteJson());

        return new JsonObject
        {
            ["version"] = Version,
            ["storageDirectory"] = StorageDirectory,
            ["connections"] = connections,
            ["language"] = Language,
            ["theme"] = Theme,
            ["singBoxPath"] = SingBoxPath
        };
    }

    public static ApplicationSettingsReadResult TryRead(JsonObject? json, string? sourcePath = null)
    {
        var errors = new List<VpnProfileValidationError>();
        if (json is null)
        {
            errors.Add(new VpnProfileValidationError("InvalidDocument", "Settings document is not a JSON object.", sourcePath ?? ""));
            return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
        }

        if (json.Count == 0)
        {
            errors.Add(new VpnProfileValidationError("InvalidDocument", "Settings document is empty.", sourcePath ?? ""));
            return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
        }

        int version = ReadInt32(json, "version", sourcePath + "/version", "InvalidVersion", errors) ?? 0;
        string? storageDirectory = ReadString(json, "storageDirectory", sourcePath + "/storageDirectory", "InvalidStorageDirectory", errors);
        string? language = ReadString(json, "language", sourcePath + "/language", "InvalidLanguage", errors) ?? "en-US";
        string? theme = ReadString(json, "theme", sourcePath + "/theme", "InvalidTheme", errors) ?? "System";
        string? singBoxPath = ReadString(json, "singBoxPath", sourcePath + "/singBoxPath", "InvalidSingBoxPath", errors) ?? string.Empty;

        var connections = ReadConnectionList(json, sourcePath, errors);

        if (storageDirectory is null)
        {
            return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
        }

        var settings = new ApplicationSettings(version, storageDirectory,
            connections.Where(c => c is not null).Select(c => c!).ToArray(), language, theme, singBoxPath);
        bool succeeded = errors.Count == 0;
        return new ApplicationSettingsReadResult(settings, errors.ToImmutableArray(), succeeded);
    }

    public IReadOnlyList<VpnProfileValidationError> Validate()
    {
        var errors = new List<VpnProfileValidationError>();

        if (Version != FormatVersion)
            errors.Add(new VpnProfileValidationError("UnsupportedVersion", $"Format version {Version} is not supported (expected {FormatVersion}).", "version"));

        if (string.IsNullOrWhiteSpace(StorageDirectory))
            errors.Add(new VpnProfileValidationError("InvalidStorageDirectory", "Storage directory must not be empty.", "storageDirectory"));

        var connectionIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Connections.Count; i++)
        {
            var connection = Connections[i];
            string path = $"connections[{i}]";
            if (connection is null)
            {
                errors.Add(new VpnProfileValidationError("NullConnection", "Connection entry is null.", path));
                continue;
            }
            if (!connectionIds.Add(connection.Id))
                errors.Add(new VpnProfileValidationError("DuplicateConnectionId", $"Connection id '{connection.Id}' is used more than once.", path));
        }

        return errors.ToImmutableArray();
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

public sealed record ApplicationSettingsReadResult(
    ApplicationSettings? Settings,
    IReadOnlyList<VpnProfileValidationError> Errors,
    bool Succeeded)
{
    public static ApplicationSettingsReadResult Success(ApplicationSettings settings) =>
        new(settings, Array.Empty<VpnProfileValidationError>(), true);

    public static ApplicationSettingsReadResult Failure(IReadOnlyList<VpnProfileValidationError> errors) =>
        new(null, errors, false);
}

/// <summary>
/// Atomic JSON persistence for <see cref="ApplicationSettings"/> next to the portable data directory.
/// </summary>
public static class ApplicationSettingsStorage
{
    private const string BackupExtension = ".bak";

    public static ApplicationSettingsReadResult Load(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));

        var errors = new List<VpnProfileValidationError>();
        string? primaryText = null;

        try
        {
            if (File.Exists(path))
                primaryText = File.ReadAllText(path);
        }
        catch (Exception exception)
        {
            errors.Add(new VpnProfileValidationError("FileReadError", $"Primary file could not be read: {exception.Message}", path));
        }

        if (primaryText is not null)
        {
            var result = Parse(primaryText, path, errors);
            if (result.Succeeded)
                return result;
        }

        var restored = TryRestoreFromBackup(path, errors);
        return restored.Succeeded
            ? restored
            : new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
    }

    public static void Save(ApplicationSettings settings, string path)
    {
        if (settings is null) throw new ArgumentNullException(nameof(settings));
        if (path is null) throw new ArgumentNullException(nameof(path));

        var directory = Path.GetDirectoryName(path) ?? ".";
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(directory, Path.GetRandomFileName());
        string? backupPath = null;
        try
        {
            var json = settings.WriteJson();
            var options = new JsonSerializerOptions { WriteIndented = true };
            File.WriteAllText(tempPath, JsonSerializer.Serialize(json, options));

            if (File.Exists(path))
            {
                backupPath = path + BackupExtension;
                try
                {
                    File.Copy(path, backupPath, overwrite: true);
                }
                catch (Exception exception)
                {
                    System.Diagnostics.Trace.WriteLine($"Backup copy failed: {exception.Message}");
                }
            }

            File.WriteAllText(path, File.ReadAllText(tempPath));
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }

            backupPath = path + BackupExtension;
            try
            {
                File.Copy(path, backupPath, overwrite: true);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine($"Backup copy failed: {exception.Message}");
            }
        }
        catch (Exception exception)
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
            throw new IOException($"Atomic save failed: {exception.Message}", exception);
        }
    }

    private static ApplicationSettingsReadResult Parse(string text, string path, List<VpnProfileValidationError> errors)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                errors.Add(new VpnProfileValidationError("InvalidDocument", "Settings file is not a JSON object.", path));
                return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
            }

            var result = ApplicationSettings.TryRead(root, path);
            bool succeeded = result.Succeeded;
            return new ApplicationSettingsReadResult(result.Settings, errors.ToImmutableArray(), succeeded);
        }
        catch (JsonException exception)
        {
            errors.Add(new VpnProfileValidationError("InvalidJson", $"Settings file is not valid JSON: {exception.Message}", path));
            return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
        }
    }

    private static ApplicationSettingsReadResult TryRestoreFromBackup(string path, List<VpnProfileValidationError> errors)
    {
        string directory = Path.GetDirectoryName(path) ?? ".";
        string backupPattern = Path.GetFileName(path) + BackupExtension;
        var backupFiles = new DirectoryInfo(directory).GetFiles(backupPattern, SearchOption.TopDirectoryOnly);
        if (backupFiles.Length == 0)
        {
            errors.Add(new VpnProfileValidationError("NoBackup", "No backup file found for restore.", directory));
            return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
        }

        Array.Sort(backupFiles, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        var newest = backupFiles[0];

        try
        {
            string backupText = File.ReadAllText(newest.FullName);
            var restoreErrors = new List<VpnProfileValidationError>();
            var result = Parse(backupText, newest.FullName, restoreErrors);
            if (result.Succeeded)
            {
                errors.Add(new VpnProfileValidationError("RestoredFromBackup", $"Settings restored from backup '{newest.Name}'.", newest.FullName));
                return new ApplicationSettingsReadResult(result.Settings, errors.ToImmutableArray(), true);
            }

            errors.AddRange(restoreErrors);
        }
        catch (Exception exception)
        {
            errors.Add(new VpnProfileValidationError("BackupReadError", $"Backup could not be read: {exception.Message}", newest.FullName));
        }

        return new ApplicationSettingsReadResult(null, errors.ToImmutableArray(), false);
    }
}
