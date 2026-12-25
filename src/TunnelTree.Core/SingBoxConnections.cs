using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace TunnelTree.Core;

/// <summary>One Clash API connection record. Missing optional fields stay null; they are not invented.</summary>
public sealed record SingBoxActiveConnection(
    string Id,
    string? Network,
    string? Host,
    string? DestinationIp,
    string? DestinationPort,
    string? SourceIp,
    string? SourcePort,
    string? ProcessName,
    string? ProcessPath,
    IReadOnlyList<string> Chains,
    string? Rule,
    string? RulePayload,
    DateTimeOffset? StartedAtUtc,
    long Upload,
    long Download);

public sealed record ActiveConnectionKey(string ProfileId, string ConnectionId);

public sealed record ActiveConnectionRow(
    ActiveConnectionKey Key,
    string ProfileName,
    string ProcessName,
    string Domain,
    string DestinationIp,
    string DestinationPort,
    string Protocol,
    string ExitNode,
    string Chain,
    long Upload,
    long Download,
    double? UploadPerSecond,
    double? DownloadPerSecond,
    TimeSpan? Duration,
    string ConnectionId,
    string ProcessPath,
    string SourceAddress,
    string Rule,
    string RulePayload,
    string StartedAt,
    bool Stale);

public enum ActiveConnectionSort
{
    Profile, Process, Domain, DestinationIp, Port, Protocol, ExitNode, Traffic, Speed, Duration
}

/// <summary>Parses Clash <c>/connections</c> records and maps technical outbound tags to profile names.</summary>
public static class SingBoxConnections
{
    public const string Unknown = "Unknown";

    public static IReadOnlyList<SingBoxActiveConnection> Parse(JsonElement connections)
    {
        if (connections.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return [];
        if (connections.ValueKind != JsonValueKind.Array)
            throw new JsonException("Invalid connections snapshot.");
        var list = new List<SingBoxActiveConnection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in connections.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) throw new JsonException("Invalid connection record.");
            if (!item.TryGetProperty("id", out var idValue) || idValue.ValueKind != JsonValueKind.String ||
                string.IsNullOrEmpty(idValue.GetString()))
                throw new JsonException("Missing connection ID.");
            string id = idValue.GetString()!;
            if (!seen.Add(id)) throw new JsonException("Duplicate connection ID.");
            list.Add(ReadConnection(item, id));
        }
        return list;
    }

    public static IReadOnlyDictionary<string, string> MapTags(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [VpnRoutingPlan.DirectTag] = "Direct",
            ["direct"] = "Direct"
        };
        var stack = new Stack<VpnNode>(profile.RootNodes);
        while (stack.TryPop(out var node))
        {
            if (node.ConnectionId is string connectionId)
            {
                string tag = SingBoxConfigBuilder.GetNodeTag(node.Id, connectionId);
                names[tag] = catalog.TryGetValue(connectionId, out var connection) ? connection.Name : "Missing connection";
            }
            foreach (var child in node.Children) stack.Push(child);
        }
        return names;
    }

    public static string DisplayName(string? tag, IReadOnlyDictionary<string, string> names)
    {
        if (string.IsNullOrWhiteSpace(tag)) return Unknown;
        return names.TryGetValue(tag, out var name) && !string.IsNullOrWhiteSpace(name) ? name : tag;
    }

    public static string FormatChain(IReadOnlyList<string> chains, IReadOnlyDictionary<string, string> names)
    {
        if (chains.Count == 0) return Unknown;
        // Clash API reverses OutboundChain, so the matched outbound is first. Display traffic order.
        return string.Join(" → ", chains.Reverse().Select(tag => DisplayName(tag, names)));
    }

    public static string ExitNode(IReadOnlyList<string> chains, IReadOnlyDictionary<string, string> names) =>
        chains.Count == 0 ? Unknown : DisplayName(chains[0], names);

    internal static SingBoxActiveConnection ReadConnection(JsonElement item, string id)
    {
        JsonElement metadata = default;
        bool hasMetadata = item.TryGetProperty("metadata", out metadata) && metadata.ValueKind == JsonValueKind.Object;
        string? processPath = hasMetadata ? ReadText(metadata, "processPath") : null;
        string? processName = hasMetadata ? ReadText(metadata, "process") : null;
        processName ??= ProcessNameFromPath(processPath);
        var chains = new List<string>();
        if (item.TryGetProperty("chains", out var chain) && chain.ValueKind == JsonValueKind.Array)
            foreach (var tag in chain.EnumerateArray())
                if (tag.ValueKind == JsonValueKind.String && tag.GetString() is { Length: > 0 } value)
                    chains.Add(value);
        return new(id,
            hasMetadata ? ReadText(metadata, "network") : null,
            hasMetadata ? ReadText(metadata, "host") : null,
            hasMetadata ? ReadAddress(metadata, "destinationIP") : null,
            hasMetadata ? ReadText(metadata, "destinationPort") : null,
            hasMetadata ? ReadAddress(metadata, "sourceIP") : null,
            hasMetadata ? ReadText(metadata, "sourcePort") : null,
            processName,
            processPath,
            chains,
            ReadText(item, "rule"),
            EmptyToNull(ReadText(item, "rulePayload")),
            ReadTime(item, "start"),
            ReadOptionalCounter(item, "upload"),
            ReadOptionalCounter(item, "download"));
    }

    public static string? ProcessNameFromPath(string? processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath)) return null;
        string path = processPath.Trim();
        int user = path.LastIndexOf(" (", StringComparison.Ordinal);
        if (user > 0 && path.EndsWith(')')) path = path[..user];
        if (path.IndexOfAny(['/', '\\']) < 0) return null;
        try
        {
            string name = Path.GetFileName(path.TrimEnd('/', '\\'));
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (ArgumentException) { return null; }
    }

    private static string? ReadText(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => EmptyToNull(value.GetString()),
            JsonValueKind.Number => EmptyToNull(value.GetRawText()),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static string? ReadAddress(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.String) return EmptyToNull(value.GetString());
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (value.TryGetProperty("addr", out var addr) || value.TryGetProperty("Addr", out addr))
                return addr.ValueKind == JsonValueKind.String ? EmptyToNull(addr.GetString()) : null;
        }
        return null;
    }

    private static DateTimeOffset? ReadTime(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String) return null;
        return DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
            ? time : null;
    }

    private static long ReadOptionalCounter(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long n) && n >= 0 ? n : 0;

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>Merges per-profile Clash snapshots, computes rates from the actual interval and keeps the last good list on API errors.</summary>
public sealed class ActiveConnectionMonitor
{
    private readonly Dictionary<string, ProfileConnections> _profiles = new(StringComparer.Ordinal);

    public void ApplySuccess(string profileId, string profileName, DateTimeOffset? startedAtUtc,
        IReadOnlyList<SingBoxActiveConnection> connections, IReadOnlyDictionary<string, string> tagNames,
        double monotonicSeconds, DateTimeOffset capturedAtUtc)
    {
        if (!_profiles.TryGetValue(profileId, out var state) || state.StartedAtUtc != startedAtUtc)
            _profiles[profileId] = state = new ProfileConnections { StartedAtUtc = startedAtUtc };
        state.ProfileName = profileName;
        state.TagNames = tagNames;
        state.Error = null;
        state.CapturedAtUtc = capturedAtUtc;
        double elapsed = monotonicSeconds - (state.PreviousSeconds ?? monotonicSeconds);
        bool hasInterval = state.PreviousSeconds is not null && double.IsFinite(elapsed) && elapsed > 0;
        var next = new Dictionary<string, LiveConnection>(StringComparer.Ordinal);
        foreach (var connection in connections)
        {
            bool seen = state.Previous.TryGetValue(connection.Id, out var before);
            double? upRate = null, downRate = null;
            if (hasInterval && seen && connection.Upload >= before.Upload && connection.Download >= before.Download)
            {
                upRate = (connection.Upload - before.Upload) / elapsed;
                downRate = (connection.Download - before.Download) / elapsed;
            }
            next[connection.Id] = new LiveConnection(connection, upRate, downRate);
        }
        state.Live = next;
        state.Previous = connections.ToDictionary(c => c.Id, c => (c.Upload, c.Download), StringComparer.Ordinal);
        state.PreviousSeconds = monotonicSeconds;
    }

    public void ApplyFailure(string profileId, string error)
    {
        if (!_profiles.TryGetValue(profileId, out var state))
            _profiles[profileId] = state = new ProfileConnections();
        state.Error = string.IsNullOrWhiteSpace(error) ? "Connections snapshot is stale." : error;
    }

    public void RemoveProfile(string profileId) => _profiles.Remove(profileId);

    public void RetainProfiles(IReadOnlySet<string> profileIds)
    {
        foreach (var id in _profiles.Keys.Where(id => !profileIds.Contains(id)).ToArray())
            _profiles.Remove(id);
    }

    public IReadOnlyList<ActiveConnectionRow> Query(string? profileId, string? search, ActiveConnectionSort sort,
        bool descending, DateTimeOffset now)
    {
        var rows = new List<ActiveConnectionRow>();
        foreach (var (id, state) in _profiles)
        {
            if (profileId is not null && !string.Equals(id, profileId, StringComparison.Ordinal)) continue;
            bool stale = state.Error is not null;
            foreach (var live in state.Live.Values)
                rows.Add(Project(id, state, live, stale, now));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            string needle = search.Trim();
            rows.RemoveAll(row => !Matches(row, needle));
        }
        rows.Sort((a, b) => Compare(a, b, sort, descending));
        return rows;
    }

    public int Count(string? profileId = null) =>
        _profiles.Where(p => profileId is null || string.Equals(p.Key, profileId, StringComparison.Ordinal))
            .Sum(p => p.Value.Live.Count);

    public bool AnyStale => _profiles.Values.Any(p => p.Error is not null);

    public string? StaleReason => string.Join("; ", _profiles.Values.Select(p => p.Error).Where(e => e is not null).Distinct());

    public IReadOnlyList<(string ProfileId, string ProfileName)> ActiveProfiles =>
        _profiles.Select(p => (p.Key, p.Value.ProfileName)).OrderBy(p => p.Item2, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private static ActiveConnectionRow Project(string profileId, ProfileConnections state, LiveConnection live, bool stale, DateTimeOffset now)
    {
        var c = live.Connection;
        TimeSpan? duration = c.StartedAtUtc is { } start && now >= start ? now - start : null;
        string source = FormatEndpoint(c.SourceIp, c.SourcePort);
        return new(
            new(profileId, c.Id),
            string.IsNullOrWhiteSpace(state.ProfileName) ? profileId : state.ProfileName,
            Display(c.ProcessName),
            Display(c.Host),
            Display(c.DestinationIp),
            Display(c.DestinationPort),
            FormatProtocol(c.Network),
            SingBoxConnections.ExitNode(c.Chains, state.TagNames),
            SingBoxConnections.FormatChain(c.Chains, state.TagNames),
            c.Upload, c.Download, live.UploadPerSecond, live.DownloadPerSecond, duration,
            c.Id, Display(c.ProcessPath), source, Display(c.Rule), Display(c.RulePayload),
            c.StartedAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? SingBoxConnections.Unknown,
            stale);
    }

    private static bool Matches(ActiveConnectionRow row, string needle) =>
        Contains(row.ProcessName, needle) || Contains(row.ProcessPath, needle) || Contains(row.Domain, needle) ||
        Contains(row.DestinationIp, needle) || Contains(row.SourceAddress, needle) || Contains(row.ExitNode, needle) ||
        Contains(row.Chain, needle);

    private static bool Contains(string value, string needle) =>
        value.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static int Compare(ActiveConnectionRow a, ActiveConnectionRow b, ActiveConnectionSort sort, bool descending)
    {
        int result = sort switch
        {
            ActiveConnectionSort.Profile => string.Compare(a.ProfileName, b.ProfileName, StringComparison.CurrentCultureIgnoreCase),
            ActiveConnectionSort.Process => string.Compare(a.ProcessName, b.ProcessName, StringComparison.CurrentCultureIgnoreCase),
            ActiveConnectionSort.Domain => string.Compare(a.Domain, b.Domain, StringComparison.CurrentCultureIgnoreCase),
            ActiveConnectionSort.DestinationIp => string.Compare(a.DestinationIp, b.DestinationIp, StringComparison.OrdinalIgnoreCase),
            ActiveConnectionSort.Port => ComparePort(a.DestinationPort, b.DestinationPort),
            ActiveConnectionSort.Protocol => string.Compare(a.Protocol, b.Protocol, StringComparison.OrdinalIgnoreCase),
            ActiveConnectionSort.ExitNode => string.Compare(a.ExitNode, b.ExitNode, StringComparison.CurrentCultureIgnoreCase),
            ActiveConnectionSort.Traffic => (a.Upload + a.Download).CompareTo(b.Upload + b.Download),
            ActiveConnectionSort.Speed => ((a.UploadPerSecond ?? -1) + (a.DownloadPerSecond ?? -1))
                .CompareTo((b.UploadPerSecond ?? -1) + (b.DownloadPerSecond ?? -1)),
            ActiveConnectionSort.Duration => Nullable.Compare(a.Duration, b.Duration),
            _ => 0
        };
        if (result == 0) result = string.Compare(a.Key.ProfileId, b.Key.ProfileId, StringComparison.Ordinal);
        if (result == 0) result = string.Compare(a.Key.ConnectionId, b.Key.ConnectionId, StringComparison.Ordinal);
        return descending ? -result : result;
    }

    private static int ComparePort(string a, string b) =>
        int.TryParse(a, out int left) && int.TryParse(b, out int right) ? left.CompareTo(right)
            : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);

    private static string FormatProtocol(string? network)
    {
        if (string.IsNullOrWhiteSpace(network)) return SingBoxConnections.Unknown;
        return network.Equals("tcp", StringComparison.OrdinalIgnoreCase) ? "TCP"
            : network.Equals("udp", StringComparison.OrdinalIgnoreCase) ? "UDP"
            : network;
    }

    private static string FormatEndpoint(string? ip, string? port)
    {
        if (ip is null && port is null) return SingBoxConnections.Unknown;
        if (ip is null) return SingBoxConnections.Unknown + ":" + port;
        if (port is null) return ip;
        return ip.Contains(':') && !ip.StartsWith('[') ? $"[{ip}]:{port}" : $"{ip}:{port}";
    }

    private static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? SingBoxConnections.Unknown : value;

    private sealed class ProfileConnections
    {
        public string ProfileName { get; set; } = "";
        public DateTimeOffset? StartedAtUtc { get; set; }
        public DateTimeOffset CapturedAtUtc { get; set; }
        public IReadOnlyDictionary<string, string> TagNames { get; set; } = new Dictionary<string, string>();
        public Dictionary<string, LiveConnection> Live { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, (long Upload, long Download)> Previous { get; set; } = new(StringComparer.Ordinal);
        public double? PreviousSeconds { get; set; }
        public string? Error { get; set; }
    }

    private sealed record LiveConnection(SingBoxActiveConnection Connection, double? UploadPerSecond, double? DownloadPerSecond);
}
