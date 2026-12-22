using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TunnelTree.App.Services;

/// <summary>
/// Loads the bundled offline schema or generates a schema matching a local sing-box executable.
/// Callers own and must dispose the returned JsonDocument.
/// </summary>
public static class SingBoxSchemaProvider
{
    private const string ResourceName = "TunnelTree.SingBox.Schema.json";
    private const string Draft = "https://json-schema.org/draft/2020-12/schema";
    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromSeconds(30);

    public static JsonDocument LoadBundled()
    {
        using var stream = typeof(SingBoxSchemaProvider).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Bundled sing-box schema is missing.");
        return ValidateAndOwn(JsonDocument.Parse(stream));
    }

    /// <summary>
    /// Cached schemas are separated by the actual executable's SHA-256, not just its version.
    /// A failed regeneration never replaces the last valid cached file.
    /// This does not start a VPN or modify the system network.
    /// </summary>
    public static async Task<JsonDocument> LoadForEngineAsync(
        string executablePath,
        string cacheDirectory,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        string executable = Path.GetFullPath(executablePath);
        string directory = Path.GetFullPath(cacheDirectory);
        string fingerprint = await FingerprintAsync(executable, cancellationToken);
        Directory.CreateDirectory(directory);
        string cached = Path.Combine(directory, $"sing-box-{fingerprint}.schema.json");

        if (!forceRefresh && File.Exists(cached))
        {
            try
            {
                return await ReadValidatedAsync(cached, cancellationToken);
            }
            catch (JsonException)
            {
                // Regenerate corrupted cache.
            }
            catch (InvalidDataException)
            {
                // Regenerate a cache that is not a compatible schema.
            }
            catch (FileNotFoundException)
            {
                // The cache was removed concurrently.
            }
        }

        string temporary = Path.Combine(directory, $"schema-{Guid.NewGuid():N}.tmp");
        try
        {
            await GenerateAsync(executable, temporary, cancellationToken);
            JsonDocument document = await ReadValidatedAsync(temporary, cancellationToken);
            try
            {
                // Do not store a schema under the wrong fingerprint if the binary was replaced.
                if (fingerprint != await FingerprintAsync(executable, cancellationToken))
                    throw new IOException("sing-box changed while its schema was being generated.");

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, cached, overwrite: true);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static async Task<string> FingerprintAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }

    private static async Task<JsonDocument> ReadValidatedAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return ValidateAndOwn(await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken));
    }

    private static JsonDocument ValidateAndOwn(JsonDocument document)
    {
        try
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("$schema", out var dialect) ||
                dialect.ValueKind != JsonValueKind.String ||
                dialect.GetString() != Draft ||
                !root.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("$defs", out var definitions) ||
                definitions.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected a sing-box Draft 2020-12 configuration schema.");

            foreach (string section in new[] { "endpoints", "inbounds", "outbounds" })
            {
                if (!properties.TryGetProperty(section, out var item) || item.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException($"Missing schema section: {section}");
            }

            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static async Task GenerateAsync(
        string executable, string destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(GenerationTimeout);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("schema");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(destination);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException("Could not start sing-box.");

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(standardOutput, standardError).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            TryTerminate(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("sing-box schema generation timed out.");
        }

        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"sing-box schema exited with code {process.ExitCode}: {await standardError}");

        if (!File.Exists(destination))
            throw new InvalidDataException("sing-box did not produce a schema file.");
    }

    private static void TryTerminate(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
