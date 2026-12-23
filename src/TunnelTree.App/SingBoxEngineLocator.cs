using System;
using System.IO;
using TunnelTree.Core;

namespace TunnelTree.App;

public static class SingBoxEngineLocator
{
    public const string RelativeEnginePath = @"artifacts\sing-box\sing-box-1.15.0-beta.4-windows-amd64\sing-box.exe";

    public static string? Resolve(ApplicationSettings? settings = null)
    {
        if (settings is not null && !string.IsNullOrWhiteSpace(settings.SingBoxPath))
            return SettingsIntegration.ResolvePath(settings.SingBoxPath);
        var portable = Path.Combine(AppContext.BaseDirectory, "engine", "sing-box.exe");
        if (File.Exists(portable)) return portable;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, RelativeEnginePath);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
