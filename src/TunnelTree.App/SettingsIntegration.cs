using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.App;

public static class SettingsIntegration
{
    // Keep an old installation's settings discoverable; new installations use data/settings.json.
    public static string GetDefaultSettingsPath()
    {
        string current = Path.Combine(AppContext.BaseDirectory, "data", "settings.json");
        string legacy = Path.Combine(AppContext.BaseDirectory, "settings.json");
        return Exists(current) || !Exists(legacy) ? current : legacy;
    }

    public static bool Exists(string path) => File.Exists(path) || File.Exists(path + ".bak");
    public static string ResolvePath(string path) => Path.GetFullPath(path, AppContext.BaseDirectory);
    public static string PortablePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        string full = ResolvePath(path);
        string relative = Path.GetRelativePath(AppContext.BaseDirectory, full);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? full : relative;
    }

    public static string ConfigurationPath(ApplicationSettings settings) => Path.Combine(ResolvePath(settings.StorageDirectory), "configuration.json");

    public static ApplicationSettings Load(string path, out string? warning)
    {
        warning = null;
        if (!Exists(path)) return new ApplicationSettings();
        var result = ApplicationSettingsStorage.Load(path);
        if (!result.Succeeded || result.Settings is null)
            throw new InvalidDataException("Cannot load settings: " + string.Join("; ", result.Errors.Select(e => e.Message)));
        var settings = result.Settings;
        if (result.Errors.Count > 0) warning = string.Join("; ", result.Errors.Select(e => e.Message));
        if (settings.RequiresMigration)
        {
            string legacyBase = Path.Combine(Path.GetDirectoryName(path)!, "singbox-base.json");
            if (File.Exists(legacyBase))
            {
                var old = SingBoxBaseSettings.TryRead(JsonNode.Parse(File.ReadAllText(legacyBase)) as JsonObject);
                if (!old.Succeeded) throw new InvalidDataException("Cannot load legacy sing-box settings.");
                if (old.Settings is { } b)
                    settings = new ApplicationSettings(settings.StorageDirectory, settings.Language, settings.Theme, settings.SingBoxPath,
                        new SingBoxBaseSettings(settings.BaseSettings.Logging, settings.BaseSettings.LocalProxy, settings.BaseSettings.SystemProxy, settings.BaseSettings.Tun,
                            b.Log, b.Dns, b.Inbounds, b.Outbounds, b.Route, b.Experimental), settings.LegacyConnections, true, settings.Tray);
            }
        }
        return settings;
    }
}
