using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

public static class TunnelTreeConfigurationStorage
{
    public static TunnelTreeConfigurationReadResult Load(string path)
    {
        var primary = Read(path);
        if (primary.Succeeded) return primary;
        var backup = Read(path + ".bak");
        if (backup.Succeeded)
        {
            var errors = new List<VpnProfileValidationError>(primary.Errors)
            { new("RestoredFromBackup", "Configuration loaded from backup; primary was not overwritten.", path) };
            return new(backup.Configuration, errors, true);
        }
        return new(null, primary.Errors, false);
    }

    public static void Save(TunnelTreeConfiguration configuration, string path)
    {
        var errors = configuration.Validate();
        if (errors.Count != 0) throw new InvalidOperationException("Cannot save invalid configuration: " + errors[0].Message);
        AtomicJsonFile.Save(path, configuration.WriteJson(), obj => TunnelTreeConfigurationSerializer.TryRead(obj).Succeeded);
    }

    private static TunnelTreeConfigurationReadResult Read(string path)
    {
        try { return TunnelTreeConfigurationSerializer.TryRead(JsonNode.Parse(File.ReadAllText(path)) as JsonObject, path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        { return new(null, new[] { new VpnProfileValidationError("FileReadError", ex.Message, path) }, false); }
    }
}

public sealed record TunnelTreeConfigurationReadResult(
    TunnelTreeConfiguration? Configuration, IReadOnlyList<VpnProfileValidationError> Errors, bool Succeeded)
{
    public static TunnelTreeConfigurationReadResult Success(TunnelTreeConfiguration configuration) => new(configuration, Array.Empty<VpnProfileValidationError>(), true);
    public static TunnelTreeConfigurationReadResult Failure(IReadOnlyList<VpnProfileValidationError> errors) => new(null, errors, false);
}
