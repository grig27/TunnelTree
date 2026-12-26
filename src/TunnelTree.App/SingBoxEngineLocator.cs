using System;
using System.IO;
using TunnelTree.Core;

namespace TunnelTree.App;

public sealed record SingBoxEngineLocation(string? Path, string Source);

public static class SingBoxEngineLocator
{
    public static string RelativeEnginePath => $@"artifacts\sing-box\{Services.EnginePackage.Pinned.AssetName}\sing-box.exe";

    public static string? Resolve(ApplicationSettings? settings = null) => Locate(settings).Path;

    public static SingBoxEngineLocation Locate(ApplicationSettings? settings = null, string? baseDirectory = null)
    {
        string root = baseDirectory ?? AppContext.BaseDirectory;
        if (settings is not null && !string.IsNullOrWhiteSpace(settings.SingBoxPath))
            return new(Path.GetFullPath(settings.SingBoxPath, root), "Settings");
        var portable = Path.Combine(root, "engine", "sing-box.exe");
        if (File.Exists(portable)) return new(portable, "Portable engine");
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, RelativeEnginePath.Replace('\\', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return new(candidate, "Pinned artifact");
        }
        return new(null, "Auto-detect (not found)");
    }
}
