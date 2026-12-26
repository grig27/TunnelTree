using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TunnelTree.App.Services;

// One pinned release shared by the installer, development setup and release packaging.
public sealed record EnginePackage(string Version, string Sha256)
{
    public string AssetName => $"sing-box-{Version}-windows-amd64";
    public Uri DownloadUri => new($"https://github.com/SagerNet/sing-box/releases/download/v{Version}/{AssetName}.zip");
    public string SourceUri => $"https://github.com/SagerNet/sing-box/tree/v{Version}";
    public string ReleaseUri => $"https://github.com/SagerNet/sing-box/releases/tag/v{Version}";
    public static EnginePackage Pinned { get; } = Load();

    private static EnginePackage Load()
    {
        using var stream = typeof(EnginePackage).Assembly.GetManifestResourceStream("TunnelTree.EnginePackage.json")
            ?? throw new InvalidDataException("Missing pinned engine manifest.");
        using var document = JsonDocument.Parse(stream);
        string version = document.RootElement.GetProperty("version").GetString()!;
        string sha256 = document.RootElement.GetProperty("sha256").GetString()!;
        if (string.IsNullOrWhiteSpace(version) || sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Invalid pinned engine manifest.");
        return new(version, sha256);
    }
}
