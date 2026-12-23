using System;
using System.IO;
using TunnelTree.Core;

namespace TunnelTree.App;

public static class SingBoxEngineLocator
{
    public const string RelativeEnginePath = @"artifacts\sing-box\sing-box-1.15.0-beta.4-windows-amd64\sing-box.exe";

    public static string? Resolve()
    {
        var settingsPath = SettingsIntegration.GetDefaultSettingsPath();
        var loadResult = ApplicationSettingsStorage.Load(settingsPath);
        var configured = loadResult.Settings?.SingBoxPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, RelativeEnginePath);
            if (File.Exists(candidate))
                return candidate;
            directory = directory.Parent;
        }

        var cwd = Path.Combine(Environment.CurrentDirectory, RelativeEnginePath);
        if (File.Exists(cwd))
            return cwd;

        return string.IsNullOrWhiteSpace(configured) ? null : configured;
    }

    public static SingBoxBaseSettings LoadLoopbackOnlyBaseSettings()
    {
        var settingsPath = SettingsIntegration.GetDefaultSettingsPath();
        var basePath = Path.Combine(Path.GetDirectoryName(settingsPath) ?? ".", "singbox-base.json");
        SingBoxBaseSettings? stored = null;
        if (File.Exists(basePath))
        {
            try
            {
                var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(basePath)) as System.Text.Json.Nodes.JsonObject;
                stored = SingBoxBaseSettings.TryRead(json).Settings;
            }
            catch
            {
                stored = null;
            }
        }

        return SingBoxRuntimePolicy.CreateLoopbackOnlySettings(stored);
    }
}
