using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;
using TunnelTree.App.Services;

namespace TunnelTree.Schema.Tests;

internal static class R042Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var package = EnginePackage.Pinned;
        check(package.DownloadUri.Host == "github.com" && package.DownloadUri.AbsolutePath.EndsWith($"/v{package.Version}/{package.AssetName}.zip", StringComparison.Ordinal),
            "Pinned official Windows engine URL");
        check(package.Sha256.Length == 64 && EngineInstaller.IsPinnedVersion($"sing-box version {package.Version}\r\nEnvironment: test") &&
            !EngineInstaller.IsPinnedVersion("sing-box version " + package.Version + ".other"), "Engine version check is exact, with pinned SHA-256");
        string root = Path.Combine(Path.GetTempPath(), "tt-engine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string zip = Path.Combine(root, "fixture.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry(package.AssetName + "/sing-box.exe").Open()))
                writer.Write("not executable; fixture only");
            string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
            EngineInstaller.VerifyArchiveAsync(zip, sha, CancellationToken.None).GetAwaiter().GetResult();
            check(Throws(() => EngineInstaller.VerifyArchiveAsync(zip, new string('0', 64), CancellationToken.None).GetAwaiter().GetResult()),
                "Installer rejects mismatched archive SHA-256");
            string candidate = EngineInstaller.ExtractVerifiedPackage(zip, Path.Combine(root, "expanded"), package.AssetName, CancellationToken.None);
            check(File.Exists(Path.Combine(candidate, "sing-box.exe")), "Installer extracts the pinned asset layout");
            string engine = Path.Combine(root, "engine");
            Directory.CreateDirectory(engine);
            File.WriteAllText(Path.Combine(engine, "custom.txt"), "preserve");
            check(Throws(() => EngineInstaller.InstallDirectory(Path.Combine(root, "missing"), engine)) &&
                File.ReadAllText(Path.Combine(engine, "custom.txt")) == "preserve", "Failed engine swap restores previous directory");
            string? backup = EngineInstaller.InstallDirectory(candidate, engine);
            check(File.Exists(Path.Combine(engine, "sing-box.exe")) && backup is not null &&
                File.ReadAllText(Path.Combine(backup, "custom.txt")) == "preserve", "Reinstall preserves old directory as backup");

            string evil = Path.Combine(root, "bad.zip");
            using (var archive = ZipFile.Open(evil, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry(package.AssetName + "/../../outside.txt").Open()))
                writer.Write("must not escape");
            check(Throws(() => EngineInstaller.ExtractVerifiedPackage(evil, Path.Combine(root, "bad"), package.AssetName, CancellationToken.None)) &&
                !File.Exists(Path.Combine(root, "outside.txt")), "Installer rejects zip traversal");
        }
        finally { Directory.Delete(root, true); }
    }

    // Only the explicit CI smoke test downloads and runs the pinned upstream binary.
    internal static void Download(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "tt-engine-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var installed = EngineInstaller.InstallAsync(root, null, CancellationToken.None).GetAwaiter().GetResult();
            check(File.Exists(installed.Path) && EngineInstaller.IsPinnedVersion(installed.Version) &&
                installed.BackupDirectory is null && Directory.GetDirectories(root).Length == 1, "Real pinned engine download, verification, installation and cleanup");
        }
        finally { Directory.Delete(root, true); }
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return true; }
    }
}
