using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace TunnelTree.Core;

public sealed record SingBoxProcessMetrics(long WorkingSetBytes, long PrivateMemoryBytes, TimeSpan CpuTime, int Threads);
public sealed record SingBoxApiSnapshot(string Endpoint, bool Succeeded, string Text);
public sealed record SingBoxDiagnosticSnapshot(SingBoxProcessInfo Info, string? EnginePath, int? ApiPort,
    SingBoxProcessMetrics? Metrics, string RuntimeJson, string Preflight, IReadOnlyList<SingBoxApiSnapshot> Api,
    DateTimeOffset CapturedAtUtc);

internal sealed class SingBoxApiAccess
{
    internal int Port { get; }
    internal string Secret { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    internal SingBoxApiAccess(int port) => Port = port;
    internal void Apply(JsonObject config) => config["experimental"] = new JsonObject
    {
        ["clash_api"] = new JsonObject { ["external_controller"] = $"127.0.0.1:{Port}", ["secret"] = Secret }
    };
}

internal static class SingBoxLiveDiagnostics
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = Timeout.InfiniteTimeSpan };
    private const int MaxResponse = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Pretty = new(JsonSerializerOptions.Default) { WriteIndented = true };

    internal static async Task<IReadOnlyList<SingBoxApiSnapshot>> QueryAsync(SingBoxApiAccess access, Func<string, string> redact,
        CancellationToken token, IReadOnlyList<string>? requested = null)
    {
        var allowed = new[] { "version", "configs", "connections", "proxies", "rules", "traffic", "memory" };
        var endpoints = requested is null ? allowed : allowed.Where(e => requested.Contains(e, StringComparer.Ordinal)).ToArray();
        return await Task.WhenAll(endpoints.Select(e => QueryEndpointAsync(access, e, e is "traffic" or "memory", redact, token))).ConfigureAwait(false);
    }

    private static async Task<SingBoxApiSnapshot> QueryEndpointAsync(SingBoxApiAccess access, string endpoint, bool stream, Func<string, string> redact, CancellationToken token)
    {
        try
        {
            string text = await ReadEndpointAsync(access, endpoint, stream, token).ConfigureAwait(false);
            var value = JsonNode.Parse(text);
            return new(endpoint, true, redact(SingBoxDiagnostics.Redact(value)?.ToJsonString(Pretty) ?? "null"));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return new(endpoint, false, "API request timed out."); }
        catch (HttpRequestException ex) when (ex.StatusCode is { } code)
        { return new(endpoint, false, $"HTTP {(int)code} ({code})"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        { return new(endpoint, false, "API unavailable: " + redact(ex.GetType().Name)); }
    }

    internal static async Task<string> ReadEndpointAsync(SingBoxApiAccess access, string endpoint, bool stream, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://127.0.0.1:{access.Port}/{endpoint}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Secret);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
        await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(body, Encoding.UTF8, true);
        var buffer = new char[4096];
        var text = new StringBuilder();
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false);
            if (count == 0) break;
            if (stream)
            {
                int newline = Array.IndexOf(buffer, '\n', 0, count);
                if (newline >= 0) { text.Append(buffer, 0, newline); break; }
            }
            text.Append(buffer, 0, count);
            if (text.Length > MaxResponse) throw new IOException("Response exceeded diagnostic size limit.");
        }
        if (text.Length > MaxResponse) throw new IOException("Response exceeded diagnostic size limit.");
        return text.ToString();
    }

    internal static SingBoxProcessMetrics? ReadMetrics(Process? process)
    {
        if (process is null) return null;
        try
        {
            process.Refresh();
            if (process.HasExited) return null;
            return new(process.WorkingSet64, process.PrivateMemorySize64, process.TotalProcessorTime, process.Threads.Count);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { return null; }
    }
}
