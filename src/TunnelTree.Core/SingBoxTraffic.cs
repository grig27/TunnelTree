using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Bytes counted by sing-box and a rate averaged over the actual sampling interval.</summary>
public sealed record TrafficCounters(long Upload, long Download, double? UploadPerSecond = null, double? DownloadPerSecond = null);

public sealed record SingBoxTrafficSnapshot(string ProfileId, DateTimeOffset? StartedAtUtc,
    DateTimeOffset CapturedAtUtc, TrafficCounters? Profile, IReadOnlyDictionary<string, TrafficCounters> Nodes, string? Error,
    IReadOnlyList<SingBoxActiveConnection>? Connections = null, double? MonotonicSeconds = null)
{
    public bool Succeeded => Profile is not null && Error is null;
    public IReadOnlyList<SingBoxActiveConnection> ActiveConnections => Connections ?? [];
}

/// <summary>Session-local accumulator. Profile totals are authoritative; node totals are sampled logical payload,
/// not interface/peer counters. A completed flow that never appeared in a snapshot cannot be attributed.</summary>
public sealed class SingBoxTrafficAccumulator
{
    private readonly Dictionary<string, string?> _parents;
    private readonly Dictionary<string, (long Up, long Down)> _totals = new(StringComparer.Ordinal);
    private Dictionary<string, (long Up, long Down)> _previousFlows = new(StringComparer.Ordinal);
    private TrafficCounters? _previousProfile;
    private double? _previousSeconds;

    public SingBoxTrafficAccumulator(JsonObject config)
    {
        _parents = new(StringComparer.Ordinal);
        foreach (var section in new[] { "endpoints", "outbounds" })
            if (config[section] is JsonArray nodes)
                foreach (var node in nodes.OfType<JsonObject>())
                    if (node["tag"]?.ToString() is { Length: > 0 } tag)
                        _parents[tag] = node["detour"]?.ToString();
        foreach (var tag in _parents.Keys) _totals[tag] = (0, 0);
    }

    public SingBoxTrafficSnapshot Apply(string profileId, DateTimeOffset? started, string json, double monotonicSeconds,
        DateTimeOffset captured)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var up = ReadCounter(root, "uploadTotal");
        var down = ReadCounter(root, "downloadTotal");
        if (!root.TryGetProperty("connections", out var connections) ||
            connections.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null))
            throw new JsonException("Invalid connections snapshot.");

        // Parse and aggregate into temporary maps before mutating session state.
        var parsed = SingBoxConnections.Parse(connections);
        var next = new Dictionary<string, (long Up, long Down)>(StringComparer.Ordinal);
        var increments = _parents.Keys.ToDictionary(t => t, _ => (Up: 0L, Down: 0L), StringComparer.Ordinal);
        if (connections.ValueKind == JsonValueKind.Array)
            foreach (var connection in connections.EnumerateArray())
            {
                if (!connection.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.String ||
                    string.IsNullOrEmpty(idValue.GetString())) throw new JsonException("Missing connection ID.");
                string id = idValue.GetString()!;
                long flowUp = ReadCounter(connection, "upload"), flowDown = ReadCounter(connection, "download");
                if (!next.TryAdd(id, (flowUp, flowDown))) throw new JsonException("Duplicate connection ID.");
                var before = _previousFlows.GetValueOrDefault(id);
                long du = Delta(flowUp, before.Up), dd = Delta(flowDown, before.Down);
                if (!connection.TryGetProperty("chains", out var chain) || chain.ValueKind != JsonValueKind.Array) continue;
                // A detour parent may not be explicitly included by Clash. Count logical traffic through the
                // configured ancestor path once, not the encrypted/encapsulated bytes at that interface.
                var tags = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in chain.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) continue;
                    string? tag = item.GetString();
                    while (tag is not null && _parents.TryGetValue(tag, out var parent) && tags.Add(tag))
                        tag = parent;
                }
                foreach (string tag in tags)
                {
                    var prior = increments[tag];
                    increments[tag] = (Add(prior.Up, du), Add(prior.Down, dd));
                }
            }

        double elapsed = monotonicSeconds - (_previousSeconds ?? monotonicSeconds);
        bool hasRate = _previousProfile is not null && double.IsFinite(elapsed) && elapsed > 0 &&
                       up >= _previousProfile.Upload && down >= _previousProfile.Download;
        var profile = new TrafficCounters(up, down,
            hasRate ? (up - _previousProfile!.Upload) / elapsed : null,
            hasRate ? (down - _previousProfile!.Download) / elapsed : null);
        // Counter reset: don't carry old node data into a reset session.
        bool reset = _previousProfile is not null && (up < _previousProfile.Upload || down < _previousProfile.Download);
        if (reset)
        {
            _previousFlows.Clear();
            _previousProfile = null;
            _previousSeconds = null;
            foreach (string tag in _parents.Keys) _totals[tag] = (0, 0);
            return Apply(profileId, started, json, monotonicSeconds, captured);
        }
        var result = new Dictionary<string, TrafficCounters>(StringComparer.Ordinal);
        foreach (string tag in _parents.Keys)
        {
            var change = increments[tag];
            var prior = _totals[tag];
            var total = (Up: Add(prior.Up, change.Up), Down: Add(prior.Down, change.Down));
            _totals[tag] = total;
            result[tag] = new(total.Up, total.Down, hasRate ? change.Up / elapsed : null, hasRate ? change.Down / elapsed : null);
        }
        _previousProfile = profile;
        _previousSeconds = monotonicSeconds;
        _previousFlows = next;
        return new(profileId, started, captured, profile, result, null, parsed, monotonicSeconds);
    }

    internal static double MonotonicSeconds => (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
    private static long ReadCounter(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long n) && n >= 0
            ? n : throw new JsonException("Invalid traffic counter: " + name);
    private static long Delta(long current, long previous) => current >= previous ? current - previous : 0;
    private static long Add(long a, long b) => a > long.MaxValue - b ? long.MaxValue : a + b;
}
