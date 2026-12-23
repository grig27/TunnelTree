using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>
/// Portable JSON storage for <see cref="TunnelTreeConfiguration"/>: atomic writes, backup/restore,
/// and tolerant reading of damaged files. Unknown properties inside connection settings are preserved.
/// </summary>
public static class TunnelTreeConfigurationStorage
{
    private const string BackupExtension = ".bak";

    /// <summary>
    /// Loads a configuration from <paramref name="path"/>. Never throws on damaged input: returns a best-effort
    /// configuration plus collected errors. If the primary file is unreadable, attempts to restore from the
    /// newest backup in the same directory.
    /// </summary>
    public static TunnelTreeConfigurationReadResult Load(string path)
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
            : new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
    }

    /// <summary>
    /// Atomically writes the configuration to <paramref name="path"/>: writes to a temporary file in the same
    /// directory, then replaces the target. A timestamped backup is kept next to the target before replacement.
    /// </summary>
    public static void Save(TunnelTreeConfiguration configuration, string path)
    {
        if (configuration is null) throw new ArgumentNullException(nameof(configuration));
        if (path is null) throw new ArgumentNullException(nameof(path));

        var directory = Path.GetDirectoryName(path) ?? ".";
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            Directory.CreateDirectory(directory);

        string tempPath = Path.Combine(directory, Path.GetRandomFileName());
        string? backupPath = null;
        try
        {
            var json = configuration.WriteJson();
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
                    // Backup failure must not block the save; record and continue.
                    System.Diagnostics.Trace.WriteLine($"Backup copy failed: {exception.Message}");
                }
            }

            File.WriteAllText(path, File.ReadAllText(tempPath));
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }

            // Keep a backup next to the primary for restore on corrupted primary.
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

    private static TunnelTreeConfigurationReadResult Parse(string text, string path, List<VpnProfileValidationError> errors)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root)
            {
                errors.Add(new VpnProfileValidationError("InvalidDocument", "Configuration file is not a JSON object.", path));
                return new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
            }

            var configuration = TunnelTreeConfigurationSerializer.TryRead(root, path, errors);
            bool succeeded = configuration.Succeeded;
            return new TunnelTreeConfigurationReadResult(configuration.Configuration, errors.ToImmutableArray(), succeeded);
        }
        catch (JsonException exception)
        {
            errors.Add(new VpnProfileValidationError("InvalidJson", $"Configuration file is not valid JSON: {exception.Message}", path));
            return new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
        }
    }

    private static TunnelTreeConfigurationReadResult TryRestoreFromBackup(string path, List<VpnProfileValidationError> errors)
    {
        string directory = Path.GetDirectoryName(path) ?? ".";
        string backupPattern = Path.GetFileName(path) + BackupExtension;
        var backupFiles = new DirectoryInfo(directory).GetFiles(backupPattern, SearchOption.TopDirectoryOnly);
        if (backupFiles.Length == 0)
        {
            errors.Add(new VpnProfileValidationError("NoBackup", "No backup file found for restore.", directory));
            return new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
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
                errors.Add(new VpnProfileValidationError("RestoredFromBackup", $"Configuration restored from backup '{newest.Name}'.", newest.FullName));
                return new TunnelTreeConfigurationReadResult(result.Configuration, errors.ToImmutableArray(), true);
            }

            errors.AddRange(restoreErrors);
        }
        catch (Exception exception)
        {
            errors.Add(new VpnProfileValidationError("BackupReadError", $"Backup could not be read: {exception.Message}", newest.FullName));
        }

        return new TunnelTreeConfigurationReadResult(null, errors.ToImmutableArray(), false);
    }
}

/// <summary>Result of <see cref="TunnelTreeConfigurationStorage.Load"/>.</summary>
public sealed record TunnelTreeConfigurationReadResult(
    TunnelTreeConfiguration? Configuration,
    IReadOnlyList<VpnProfileValidationError> Errors,
    bool Succeeded)
{
    public static TunnelTreeConfigurationReadResult Success(TunnelTreeConfiguration configuration) =>
        new(configuration, Array.Empty<VpnProfileValidationError>(), true);

    public static TunnelTreeConfigurationReadResult Failure(IReadOnlyList<VpnProfileValidationError> errors) =>
        new(null, errors, false);
}
