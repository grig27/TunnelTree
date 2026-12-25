using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed class ConnectionProfileFilter
{
    public string? ProfileId { get; }
    public string Name { get; }
    public ConnectionProfileFilter(string? profileId, string name) { ProfileId = profileId; Name = name; }
    public override string ToString() => Name;
}

public sealed partial class ActiveConnectionItem : ObservableObject
{
    public ActiveConnectionKey Key { get; }
    [ObservableProperty] private string _profileName = "";
    [ObservableProperty] private string _processName = "";
    [ObservableProperty] private string _domain = "";
    [ObservableProperty] private string _destinationIp = "";
    [ObservableProperty] private string _destinationPort = "";
    [ObservableProperty] private string _protocol = "";
    [ObservableProperty] private string _exitNode = "";
    [ObservableProperty] private string _trafficText = "";
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] private string _durationText = "";
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private bool _stale;
    internal ActiveConnectionRow Row { get; private set; } = null!;

    public ActiveConnectionItem(ActiveConnectionKey key) => Key = key;

    internal void Apply(ActiveConnectionRow row)
    {
        Row = row;
        ProfileName = row.ProfileName;
        ProcessName = row.ProcessName;
        Domain = row.Domain;
        DestinationIp = row.DestinationIp;
        DestinationPort = row.DestinationPort;
        Protocol = row.Protocol;
        ExitNode = row.ExitNode;
        TrafficText = $"↑ {FormatBytes(row.Upload)}  ↓ {FormatBytes(row.Download)}";
        SpeedText = row.Stale ? "stale" :
            row.UploadPerSecond is double up && row.DownloadPerSecond is double down
                ? $"↑ {FormatBytes(up)}/s  ↓ {FormatBytes(down)}/s" : "—";
        DurationText = row.Duration is { } duration ? FormatDuration(duration) : SingBoxConnections.Unknown;
        Stale = row.Stale;
        Details = FormatDetails(row);
    }

    internal static string FormatDetails(ActiveConnectionRow row)
    {
        var text = new StringBuilder();
        text.AppendLine("ID: " + row.ConnectionId);
        text.AppendLine("Profile: " + row.ProfileName);
        text.AppendLine("Process: " + row.ProcessName);
        text.AppendLine("Process path: " + row.ProcessPath);
        text.AppendLine("Source: " + row.SourceAddress);
        text.AppendLine("Domain: " + row.Domain);
        text.AppendLine("Destination: " + row.DestinationIp + ":" + row.DestinationPort);
        text.AppendLine("Protocol: " + row.Protocol);
        text.AppendLine("Exit node: " + row.ExitNode);
        text.AppendLine("Outbound chain: " + row.Chain);
        text.AppendLine("Rule: " + row.Rule);
        text.AppendLine("Rule payload: " + row.RulePayload);
        text.AppendLine("Started: " + row.StartedAt);
        text.AppendLine("Duration: " + (row.Duration is { } duration ? FormatDuration(duration) : SingBoxConnections.Unknown));
        text.AppendLine("Traffic: ↑ " + FormatBytes(row.Upload) + "  ↓ " + FormatBytes(row.Download));
        text.Append("Speed: " + (row.UploadPerSecond is double up && row.DownloadPerSecond is double down
            ? $"↑ {FormatBytes(up)}/s  ↓ {FormatBytes(down)}/s" : "—"));
        if (row.Stale) text.Append(" (stale snapshot)");
        return text.ToString();
    }

    private static readonly string[] ByteUnits = ["B", "KiB", "MiB", "GiB", "TiB"];
    private static string FormatBytes(double value)
    {
        int unit = 0;
        while (value >= 1024 && unit < ByteUnits.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "0" : "0.##") + " " + ByteUnits[unit];
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.TotalHours >= 1 ? duration.ToString(@"h\:mm\:ss") : duration.ToString(@"m\:ss");
}

public sealed partial class ConnectionsViewModel : ViewModelBase
{
    private readonly Dictionary<ActiveConnectionKey, ActiveConnectionItem> _items = new();
    private readonly ActiveConnectionMonitor _monitor;
    [ObservableProperty] private bool _live = true;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private ConnectionProfileFilter? _selectedProfileFilter;
    [ObservableProperty] private ActiveConnectionItem? _selectedConnection;
    [ObservableProperty] private string _countText = "0 active connections";
    [ObservableProperty] private string _statusText = "Clash API lists tracked TCP/UDP flows. Some L3 traffic, including certain ICMP packets, may be absent.";
    [ObservableProperty] private string _detailsText = "Select a connection to inspect Clash API fields. Missing values are shown as Unknown.";
    [ObservableProperty] private ActiveConnectionSort _sort = ActiveConnectionSort.Profile;
    [ObservableProperty] private bool _sortDescending;
    public ObservableCollection<ActiveConnectionItem> Rows { get; } = new();
    public ObservableCollection<ConnectionProfileFilter> ProfileFilters { get; } = new();
    public bool TabVisible { get; set; }

    public ConnectionsViewModel(ActiveConnectionMonitor monitor)
    {
        _monitor = monitor;
        ProfileFilters.Add(new(null, "All running profiles"));
        SelectedProfileFilter = ProfileFilters[0];
    }

    partial void OnSearchChanged(string value) => Project(DateTimeOffset.Now, force: true);
    partial void OnSelectedProfileFilterChanged(ConnectionProfileFilter? value) => Project(DateTimeOffset.Now, force: true);
    partial void OnSelectedConnectionChanged(ActiveConnectionItem? value) =>
        DetailsText = value is null
            ? "Select a connection to inspect Clash API fields. Missing values are shown as Unknown."
            : value.Details;
    partial void OnLiveChanged(bool value) { if (value) Project(DateTimeOffset.Now, force: true); }

    public void RefreshFilters()
    {
        string? selected = SelectedProfileFilter?.ProfileId;
        var next = new List<ConnectionProfileFilter> { new(null, "All running profiles") };
        next.AddRange(_monitor.ActiveProfiles.Select(p => new ConnectionProfileFilter(p.ProfileId, p.ProfileName)));
        if (ProfileFilters.Count != next.Count || ProfileFilters.Zip(next).Any(pair =>
                pair.First.ProfileId != pair.Second.ProfileId || pair.First.Name != pair.Second.Name))
        {
            ProfileFilters.Clear();
            foreach (var item in next) ProfileFilters.Add(item);
        }
        SelectedProfileFilter = ProfileFilters.FirstOrDefault(f => f.ProfileId == selected) ?? ProfileFilters[0];
    }

    public void Project(DateTimeOffset now, bool force = false)
    {
        if (!force && (!TabVisible || !Live)) return;
        RefreshFilters();
        var rows = _monitor.Query(SelectedProfileFilter?.ProfileId, Search, Sort, SortDescending, now);
        var keep = new HashSet<ActiveConnectionKey>();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            keep.Add(row.Key);
            if (!_items.TryGetValue(row.Key, out var item))
            {
                item = new ActiveConnectionItem(row.Key);
                _items[row.Key] = item;
            }
            item.Apply(row);
            int current = Rows.IndexOf(item);
            if (current < 0) Rows.Insert(Math.Min(i, Rows.Count), item);
            else if (current != i) Rows.Move(current, i);
        }
        for (int i = Rows.Count - 1; i >= 0; i--)
            if (!keep.Contains(Rows[i].Key))
            {
                _items.Remove(Rows[i].Key);
                Rows.RemoveAt(i);
            }
        if (SelectedConnection is { } selected && !keep.Contains(selected.Key))
            SelectedConnection = null;
        else if (SelectedConnection is { } current)
            DetailsText = current.Details;
        int total = _monitor.Count(SelectedProfileFilter?.ProfileId);
        CountText = string.IsNullOrWhiteSpace(Search)
            ? $"{Rows.Count} active connection{(Rows.Count == 1 ? "" : "s")}"
            : $"{Rows.Count} of {total} active connection{(total == 1 ? "" : "s")}";
        StatusText = (_monitor.AnyStale
            ? "Snapshot is stale: " + _monitor.StaleReason + ". Previous connections are kept until a successful sample. "
            : "") +
            "Clash API lists tracked TCP/UDP flows. Some L3 traffic, including certain ICMP packets, may be absent.";
    }

    [RelayCommand]
    private void SortBy(string? column)
    {
        if (!Enum.TryParse(column, out ActiveConnectionSort sort)) return;
        if (Sort == sort) SortDescending = !SortDescending;
        else { Sort = sort; SortDescending = false; }
        Project(DateTimeOffset.Now, force: true);
    }

    public string CopyText() => SelectedConnection?.Details ?? "";
}
