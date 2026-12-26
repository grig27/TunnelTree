using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TunnelTree.App.Services;

public sealed record EngineInstallProgress(string Stage, long Received = 0, long? Total = null);
public sealed record EngineInstallResult(string Path, string Version, string? BackupDirectory);

// No UI, shell scripts, reflected serializers, elevation or VPN changes.
public static class EngineInstaller
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    public static bool IsSupported => OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    public static bool IsInstalling => Gate.CurrentCount == 0;
    private const long MaximumArchiveBytes = 256L * 1024 * 1024;
    private const long MaximumExtractedBytes = 512L * 1024 * 1024;

    public static async Task<EngineInstallResult> InstallAsync(string baseDirectory, IProgress<EngineInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Windows x64 is required.");
        if (!await Gate.WaitAsync(0, cancellationToken)) throw new InvalidOperationException("Engine installation is already running.");
        string? staging = null;
        try
        {
            var package = EnginePackage.Pinned;
            string root = Path.GetFullPath(baseDirectory);
            string engine = Path.Combine(root, "engine");
            staging = Path.Combine(root, ".engine-install-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            string archive = Path.Combine(staging, "package.zip");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            await DownloadAsync(package.DownloadUri, archive, progress, timeout.Token).ConfigureAwait(false);
            progress?.Report(new("Engine_Verifying"));
            await VerifyArchiveAsync(archive, package.Sha256, timeout.Token).ConfigureAwait(false);
            progress?.Report(new("Engine_Extracting"));
            string extracted = Path.Combine(staging, "unpacked");
            string candidate = await Task.Run(() => ExtractVerifiedPackage(archive, extracted, package.AssetName, timeout.Token), timeout.Token).ConfigureAwait(false);
            // The archive is verified before any executable is launched.
            string version = await ProbeVersionAsync(Path.Combine(candidate, "sing-box.exe"), timeout.Token).ConfigureAwait(false);
            if (!IsPinnedVersion(version)) throw new InvalidDataException("Downloaded engine version does not match the pinned release.");
            await File.WriteAllTextAsync(Path.Combine(candidate, "UPSTREAM-SOURCE.txt"),
                $"sing-box {package.Version}\nOfficial release: {package.ReleaseUri}\nCorresponding upstream source: {package.SourceUri}\n", timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            progress?.Report(new("Engine_Installing"));
            string? backup = InstallDirectory(candidate, engine);
            return new(Path.Combine(engine, "sing-box.exe"), version, backup);
        }
        finally
        {
            try { if (staging is not null && Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Gate.Release();
        }
    }

    private static async Task DownloadAsync(Uri uri, string archive, IProgress<EngineInstallProgress>? progress, CancellationToken token)
    {
        using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        if (total > MaximumArchiveBytes) throw new InvalidDataException("Engine archive exceeds the download limit.");
        using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        byte[] buffer = new byte[81920];
        long received = 0;
        var clock = Stopwatch.StartNew();
        progress?.Report(new("Engine_Downloading", 0, total));
        int count;
        while ((count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            received += count;
            if (received > MaximumArchiveBytes) throw new InvalidDataException("Engine archive exceeds the download limit.");
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            if (clock.ElapsedMilliseconds >= 100)
            {
                progress?.Report(new("Engine_Downloading", received, total));
                clock.Restart();
            }
        }
        if (total is long size && received != size) throw new EndOfStreamException("Incomplete engine download.");
        progress?.Report(new("Engine_Downloading", received, total));
    }

    internal static async Task VerifyArchiveAsync(string archive, string expectedHash, CancellationToken token)
    {
        await using var file = File.OpenRead(archive);
        byte[] hash = await SHA256.HashDataAsync(file, token).ConfigureAwait(false);
        if (!Convert.ToHexString(hash).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Engine archive SHA-256 mismatch.");
    }

    internal static string ExtractVerifiedPackage(string archive, string destination, string assetName, CancellationToken token)
    {
        // Only the expected release subtree is extracted. Reject rooted paths, dot segments,
        // alternate data streams, symlinks and oversized entries, even for a verified archive.
        using var zip = ZipFile.OpenRead(archive);
        Directory.CreateDirectory(destination);
        long bytes = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            var parts = name.TrimEnd('/').Split('/');
            if (parts.Length == 0 || parts[0] != assetName ||
                parts.Any(p => string.IsNullOrEmpty(p) || p == "." || p == ".." || p.Contains(':') || p.EndsWith('.') || p.EndsWith(' ')) ||
                (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new InvalidDataException("Unexpected path in engine archive.");
            string path = Path.Combine(destination, Path.Combine(parts));
            if (name.EndsWith('/')) { Directory.CreateDirectory(path); continue; }
            bytes = checked(bytes + entry.Length);
            if (bytes > MaximumExtractedBytes) throw new InvalidDataException("Engine archive exceeds the extraction limit.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: false);
        }
        string candidate = Path.Combine(destination, assetName);
        if (!File.Exists(Path.Combine(candidate, "sing-box.exe"))) throw new InvalidDataException("Engine executable is missing from the archive.");
        return candidate;
    }

    // Only touch the dedicated portable engine directory; retain any old directory as backup.
    internal static string? InstallDirectory(string candidate, string engine)
    {
        string? backup = null;
        if (Directory.Exists(engine))
        {
            if ((File.GetAttributes(engine) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The portable engine directory is a reparse point.");
            backup = engine + ".backup-" + Guid.NewGuid().ToString("N");
            Directory.Move(engine, backup);
        }
        try { Directory.Move(candidate, engine); }
        catch
        {
            if (backup is not null && !Directory.Exists(engine)) Directory.Move(backup, engine);
            throw;
        }
        return backup;
    }

    public static bool IsPinnedVersion(string versionOutput) =>
        versionOutput.Split('\n', 2)[0].Trim().Equals("sing-box version " + EnginePackage.Pinned.Version, StringComparison.Ordinal);

    public static async Task<string> ProbeVersionAsync(string path, CancellationToken token)
    {
        var info = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(path), WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("version");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Cannot start sing-box.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await Task.WhenAll(output, error).WaitAsync(timeout.Token).ConfigureAwait(false);
            string version = (await output.ConfigureAwait(false)).Trim();
            if (process.ExitCode != 0 || !version.StartsWith("sing-box version ", StringComparison.Ordinal))
                throw new InvalidDataException("The selected executable did not report a sing-box version.");
            return version;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
            throw;
        }
    }

    public static async Task<string> CheckUpstreamAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/SagerNet/sing-box/releases?per_page=1");
        request.Headers.UserAgent.ParseAdd("TunnelTree");
        using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return doc.RootElement[0].GetProperty("tag_name").GetString() ?? throw new InvalidDataException("Release tag not found.");
    }
}
