using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.App;

public static class SettingsIntegration
{
    public static ApplicationSettings LoadOrCreate(string settingsPath)
    {
        var result = ApplicationSettingsStorage.Load(settingsPath);
        if (result.Succeeded && result.Settings is not null)
            return result.Settings;

        var defaultSettings = new ApplicationSettings(
            ApplicationSettings.FormatVersion,
            Path.Combine(AppContext.BaseDirectory, "data"));
        ApplicationSettingsStorage.Save(defaultSettings, settingsPath);
        return defaultSettings;
    }

    public static void Save(ApplicationSettings settings, string settingsPath)
    {
        ApplicationSettingsStorage.Save(settings, settingsPath);
    }

    public static string GetDefaultSettingsPath()
    {
        return Path.Combine(AppContext.BaseDirectory, "settings.json");
    }
}
