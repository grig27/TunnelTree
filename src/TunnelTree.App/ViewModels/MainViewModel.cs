using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.App.Services;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.App.Views;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed class ProfileTreeItem : ObservableObject
{
    public VpnProfile Profile { get; }
    public VpnNode? Node { get; }
    public string Name { get; }
    public string FullPath { get; }
    public string TopologyName => Node is null ? LocalizationService.Get("Topology_Computer") : Name;
    private double? _uploadRate, _downloadRate;
    public double? UploadRate { get => _uploadRate; set => SetProperty(ref _uploadRate, value); }
    public double? DownloadRate { get => _downloadRate; set => SetProperty(ref _downloadRate, value); }
    private string _detail = "";
    public string Detail { get => _detail; set => SetProperty(ref _detail, value); }
    private string _trafficTotal = "";
    private string _trafficRate = "";
    private string _trafficStatus = LocalizationService.Get("Status_TrafficUnavailableUntilStart");
    public string TrafficTotal { get => _trafficTotal; set => SetProperty(ref _trafficTotal, value); }
    public string TrafficRate { get => _trafficRate; set => SetProperty(ref _trafficRate, value); }
    public string TrafficStatus { get => _trafficStatus; set => SetProperty(ref _trafficStatus, value); }
    public IReadOnlyList<ProfileTreeItem> Children { get; }
    internal string? TrafficTag { get; }

    public ProfileTreeItem(VpnProfile profile, VpnNode? node, IReadOnlyDictionary<string, VpnConnection> catalog, string? parentPath = null)
    {
        Profile = profile;
        Node = node;
        if (node is null) { Name = profile.Name; Detail = LocalizationService.Get("Common_Profile"); }
        else if (node.ConnectionId is string id && catalog.TryGetValue(id, out var connection))
        { Name = connection.Name; Detail = connection.Protocol; TrafficTag = SingBoxConfigBuilder.GetNodeTag(node.Id, id); }
        else { Name = LocalizationService.Get("Status_MissingConnection"); Detail = node.ConnectionId ?? ""; }
        FullPath = node is null ? LocalizationService.Get("Topology_Computer") : parentPath + " → " + Name;
        Children = (node?.Children ?? profile.RootNodes).Select(n => new ProfileTreeItem(profile, n, catalog, FullPath)).ToArray();
    }
}

public sealed record DnsSourceChoice(string? Value, string Label)
{
    public override string ToString() => Label;
}

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly string _settingsPath = SettingsIntegration.GetDefaultSettingsPath();
    private ApplicationSettings _settings = new();
    private TunnelTreeConfiguration _configuration = new(TunnelTreeConfiguration.FormatVersion);
    private readonly SingBoxProcessManager _processManager = new();
    private ConfigurationIndex _index = new(new(TunnelTreeConfiguration.FormatVersion));
    private readonly Dictionary<string, ProfileTreeItem> _profileItems = new(StringComparer.Ordinal);
    private readonly bool _hasTunPrivileges = SingBoxRuntimePolicy.HasTunPrivileges();
    private VpnConnection? _previewConnection;
    private bool _previewShowsSecrets;
    private readonly Dictionary<string, int> _ports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RunningConfiguration> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProfileTreeItem> _runningTrees = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _restarting = new(StringComparer.Ordinal);
    private SystemDnsSnapshot _systemDns = SystemDnsSnapshot.Empty;
    private DateTimeOffset _nextDnsCheck;
    private readonly ProfileLogBuffer _logs = new();
    private readonly Dictionary<string, SingBoxTrafficSnapshot> _traffic = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _trafficErrors = new(StringComparer.Ordinal);
    private readonly ActiveConnectionMonitor _connectionMonitor = new();
    public ConnectionsViewModel ConnectionsMonitor { get; }
    private readonly DispatcherTimer _trafficTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _trafficLifetime = new();
    private bool _trafficRefreshing;
    private readonly Dictionary<string, string> _previews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _checks = new(StringComparer.Ordinal);
    private bool _loaded;
    private bool _closing;
    private bool _rebuilding;
    private static readonly JsonSerializerOptions PreviewOptions = TunnelTree.Core.TunnelTreeJson.Indented;

    public ObservableCollection<ProfileTreeItem> Profiles { get; } = new();
    public ObservableCollection<VpnConnection> Connections { get; } = new();
    public ApplicationSettings Settings => _settings;
    internal event EventHandler? TrayStatusChanged;
    public MainCommandState Actions { get; private set; } = null!;
    public bool CanChangeSettings => Actions?.Settings.Enabled == true;
    public bool CanChangeDnsStrategy => CanEditProfile;
    public IReadOnlyList<string> DnsStrategyOptions =>
    [
        DnsStrategyDisplay.Default,
        DnsStrategyDisplay.PreferIpv4,
        DnsStrategyDisplay.PreferIpv6,
        DnsStrategyDisplay.Ipv4Only,
        DnsStrategyDisplay.Ipv6Only
    ];
    public string SelectedDnsStrategy
    {
        get => DnsStrategyDisplay.FromStored(SelectedProfile?.DnsStrategy);
        set
        {
            if (_syncingDnsStrategy || SelectedProfile is not { } profile) return;
            if (!DnsStrategyDisplay.TryToStored(value, out var strategy)) return;
            if (string.Equals(profile.DnsStrategy, strategy, StringComparison.Ordinal)) return;
            ReplaceProfile(profile.WithDnsStrategy(strategy));
        }
    }
    private IReadOnlyList<DnsSourceChoice> _dnsSourceOptions = Array.Empty<DnsSourceChoice>();
    public IReadOnlyList<DnsSourceChoice> DnsSourceOptions => _dnsSourceOptions;
    public DnsSourceChoice? SelectedDnsSource
    {
        get => _dnsSourceOptions.FirstOrDefault(x => x.Value == SelectedProfile?.DnsSource);
        set
        {
            if (_syncingDnsStrategy || value is null || SelectedProfile is not { } profile || value.Value == profile.DnsSource) return;
            ReplaceProfile(profile.WithDnsSource(value.Value));
        }
    }

    private void RefreshDnsSources()
    {
        var options = new List<DnsSourceChoice>
        {
            new(null, LocalizationService.Get("DnsSource_Application")),
            new(VpnProfile.SplitDns, LocalizationService.Get("DnsSource_Split"))
        };
        if (SelectedProfileItem is { } root)
        {
            var stack = new Stack<ProfileTreeItem>(root.Children.Reverse());
            while (stack.TryPop(out var item))
            {
                foreach (var child in item.Children.Reverse()) stack.Push(child);
                if (item.Node is not { ConnectionId: string id } node ||
                    !_index.Connections.TryGetValue(id, out var connection) || connection.Protocol != "wireguard" ||
                    connection.Settings is not { } settings) continue;
                IReadOnlyList<string> addresses;
                try { addresses = WireGuardIni.ReadDnsServers(settings); }
                catch (InvalidOperationException) { addresses = Array.Empty<string>(); }
                string target = VpnRoutingPlan.NodeTarget(node.Id);
                if (addresses.Count > 0) options.Add(new(target, item.FullPath + " — " + addresses[0]));
                else if (target == SelectedProfile?.DnsSource)
                    options.Add(new(target, item.FullPath + " — " + LocalizationService.Get("DnsSource_Missing")));
            }
        }
        if (SelectedProfile?.DnsSource is { } selected && options.All(x => x.Value != selected))
            options.Add(new(selected, LocalizationService.Get("DnsSource_Missing")));
        if (!_dnsSourceOptions.SequenceEqual(options))
        {
            _dnsSourceOptions = options;
            OnPropertyChanged(nameof(DnsSourceOptions));
        }
        OnPropertyChanged(nameof(SelectedDnsSource));
    }

    public SingBoxRuntimeMode[] ModeOptions { get; } = [SingBoxRuntimeMode.Proxy, SingBoxRuntimeMode.Tun];
    [ObservableProperty] private SingBoxRuntimeMode _selectedMode = SingBoxRuntimeMode.Proxy;
    [ObservableProperty] private string _nodeSettingsJson = "";
    [ObservableProperty] private string _nodeSettingsTitle = "";
    [ObservableProperty] private bool _showNodeSecrets;
    public string ModeHint => SelectedMode == SingBoxRuntimeMode.Tun
        ? (_hasTunPrivileges ? LocalizationService.Get("ModeHint_TunReady") : LocalizationService.Get("ModeHint_TunAdmin"))
        : LocalizationService.Get("ModeHint_Proxy");
    private VpnConnection? SelectedNodeConnection => SelectedTreeItem?.Node?.ConnectionId is string id
        ? _index.Connections.GetValueOrDefault(id) : null;
    private bool _inspectCatalog;
    internal void SetCatalogInspection(bool value)
    {
        if (_inspectCatalog == value) return;
        _inspectCatalog = value;
        ResetSecretsAndRefreshPreview();
        RefreshActions();
    }
    private VpnConnection? InspectedConnection =>
        _inspectCatalog || SelectedTreeItem?.Node is null ? SelectedConnection : SelectedNodeConnection;

    // Profile selection and node selection are independent; the list keeps its profile selected
    // while the topology selects any descendant instance.
    public ProfileTreeItem? SelectedProfileItem
    {
        get => SelectedProfile is { } p ? _profileItems.GetValueOrDefault(p.Id) : null;
        set
        {
            if (!_rebuilding && value is not null && value.Profile.Id != SelectedProfile?.Id)
                SelectedTreeItem = value;
        }
    }
    // Monitoring uses the immutable running tree. The editor always uses the saved tree.
    public ProfileTreeItem? MonitoringRoot => SelectedProfile is { } p && _runningTrees.TryGetValue(p.Id, out var running)
        ? running : SelectedProfileItem;
    public ProfileTreeItem? MonitoringSelection
    {
        get => MonitoringRoot is { } root ? FindItem(root, SelectedTreeItem?.Node?.Id) ?? root : null;
        set
        {
            if (_rebuilding || value is null || SelectedProfileItem is not { } saved || value.Profile.Id != saved.Profile.Id) return;
            var target = FindItem(saved, value.Node?.Id) ?? saved;
            if (!ReferenceEquals(target, SelectedTreeItem)) SelectedTreeItem = target;
        }
    }
    public string MonitoringPath => MonitoringSelection?.FullPath ?? "";
    public string SelectedTopologyPath => SelectedTreeItem?.FullPath ?? "";
    public bool HasPendingChanges => SelectedProfile is { } p && _pending.Contains(p.Id);
    public bool HasRunningConfiguration => SelectedProfile is { } p && _running.ContainsKey(p.Id);
    public string PendingSettingsText => LocalizationService.Get("Pending_Settings");
    public string RunningConfigTitle => LocalizationService.Get("Pending_RunningJson");
    public string DesiredConfigTitle => LocalizationService.Get("Pending_SavedJson");
    [ObservableProperty] private string _runningConfigPreview = "";
    public string EditorParentPath => LocalizationService.Format("Topology_ParentPath", SelectedTopologyPath);
    public string EditorCatalogConnection => LocalizationService.Format("Topology_SelectedCatalog", SelectedConnection?.Name ?? LocalizationService.Get("Hint_SelectConnection"));
    public string ProposedTopologyPath => SelectedConnection is { } connection && SelectedTreeItem is { } item
        ? LocalizationService.Format("Topology_ProposedPath", item.FullPath + " → " + connection.Name)
        : "";
    public string CatalogUsageText => SelectedConnection is { } connection
        ? LocalizationService.Format("Topology_CatalogUsage", _index.References(connection.Id).Count,
            string.Join(", ", _index.References(connection.Id).Select(p => p.Name)))
        : "";
    internal Window? ProfileEditorOwner { get; set; }


    [ObservableProperty] private ProfileTreeItem? _selectedTreeItem;
    [ObservableProperty] private VpnConnection? _selectedConnection;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _processStateText = LocalizationService.Get("Common_Stopped");
    [ObservableProperty] private string _generatedConfigPreview = "";
    [ObservableProperty] private string _checkConfigResult = "";

    public string SelectedProfileName => SelectedTreeItem?.Profile.Name ?? LocalizationService.Get("Status_NoProfile");
    public string SelectedNodeName => SelectedTreeItem?.Node is null ? "" : SelectedTreeItem.Name;
    public string SelectedRoutingSummary
    {
        get
        {
            if (SelectedProfile is not { } p) return "";
            if (p.Routing is not { } plan) return LocalizationService.Get("Status_RoutingAutomatic");
            if (SelectedTreeItem?.Node is not { } node)
                return LocalizationService.Format("Status_RoutingSummary", plan.Groups.Count, plan.OrderedRules().Count());
            string target = VpnRoutingPlan.NodeTarget(node.Id);
            var rules = plan.Groups.OrderBy(g => g.Priority).SelectMany(g => g.Rules.OrderBy(r => r.Priority)
                .Where(r => r.Target == target).Select(r =>
                    $"{g.Priority}/{r.Priority}  {r.Kind}: {r.Values.Replace("\r","").Replace("\n",", ")}" +
                    (!g.Enabled || !r.Enabled ? LocalizationService.Get("Status_RuleDisabled") : ""))).ToArray();
            return (plan.FinalTarget == target ? LocalizationService.Get("Status_DefaultExit") : "") +
                (rules.Length == 0 ? LocalizationService.Get("Status_NoNodeRules") : string.Join("\n", rules));
        }
    }
    public string ProxyAddress => SelectedProfile is { } p && _running.TryGetValue(p.Id, out var running)
        ? $"{running.ProxyType} {running.ListenAddress}:{running.Port}" : LocalizationService.Get("Status_AssignedOnConnect");
    private VpnProfile? SelectedProfile => SelectedTreeItem?.Profile;
    private bool AnyActive => _processManager.GetAllStates().Any(Active);
    private static bool Active(SingBoxProcessInfo info) => MainCommandState.IsActive(info);
    private bool CanEdit => _loaded && !_closing;
    private bool CanEditProfile => Actions?.RenameProfile.Enabled == true;
    private bool CanDeleteProfile => Actions?.DeleteProfile.Enabled == true;
    private bool CanReconnect => SelectedProfile is { } p && HasPendingChanges && !_closing &&
        !_restarting.Contains(p.Id) && _processManager.GetState(p.Id).State == SingBoxProcessState.Running;
    private bool _syncingDnsStrategy;
    private bool CanEditInspectedConnection => Actions?.EditInspectedConnection.Enabled == true;
    private bool CanEditConnection => Actions?.EditConnection.Enabled == true;
    private bool CanDeleteConnection => Actions?.DeleteConnection.Enabled == true;
    private bool CanAddRoot => Actions?.AddRoot.Enabled == true;
    private bool CanEditNode => Actions?.DeleteNode.Enabled == true;
    private bool CanAddChild => Actions?.AddChild.Enabled == true;
    private bool CanGenerate => Actions?.Generate.Enabled == true;
    private bool CanConnect => Actions?.Connect.Enabled == true && (SelectedProfile is not { } p || !_restarting.Contains(p.Id));
    private bool CanDisconnect => Actions?.Disconnect.Enabled == true;

    public MainViewModel()
    {
        ConnectionsMonitor = new ConnectionsViewModel(_connectionMonitor);
        LocalizationService.LanguageChanged += (_, _) => Dispatcher.UIThread.Post(RefreshLocalizedUi);
        _processManager.StateChanged += (_, info) =>
        {
            ApplicationJournal.Current.Write("session", $"Profile={info.ProfileId}; mode={info.Mode}; state={info.State}; PID={info.ProcessId?.ToString() ?? "-"}; exit={info.ExitCode?.ToString() ?? "-"}");
            Dispatcher.UIThread.Post(() =>
            {
                var current = _processManager.GetState(info.ProfileId);
                if (!Active(current))
                {
                    _ports.Remove(info.ProfileId);
                    _running.Remove(info.ProfileId);
                    _runningTrees.Remove(info.ProfileId);
                    _pending.Remove(info.ProfileId);
                }
                if (_traffic.TryGetValue(info.ProfileId, out var previous) &&
                    (current.State == SingBoxProcessState.Starting || current.StartedAtUtc != previous.StartedAtUtc))
                    _traffic.Remove(info.ProfileId);
                _trafficErrors.Remove(info.ProfileId);
                if (!Active(current) || current.State == SingBoxProcessState.Starting)
                    _connectionMonitor.RemoveProfile(info.ProfileId);
                RefreshProfileRuntime(info.ProfileId, current);
                ProjectConnections();
                NotifyTrayStatus();
            });
        };
        // The pipe reader writes directly to a bounded, thread-safe buffer; no per-line UI work.
        _processManager.LogReceived += (_, e) =>
        {
            AppendLog(e.ProfileId, e.Stream, e.Line);
            // Preserve the detailed per-profile log. Only the manager's numeric check status
            // belongs in the application journal; never duplicate the engine's output.
            if (e.Stream == "check" && e.Line.StartsWith("ExitCode=", StringComparison.Ordinal) &&
                int.TryParse(e.Line.AsSpan(9), out int exit))
                ApplicationJournal.Current.Write("check", $"Profile={e.ProfileId}; exit={exit}");
        };
        ApplicationJournal.Current.Write("app", $"Settings: {_settingsPath}; TUN privileges={_hasTunPrivileges}");
        _rebuilding = true;
        try
        {
            _settings = SettingsIntegration.Load(_settingsPath, out var warning);
            string path = SettingsIntegration.ConfigurationPath(_settings);
            if (SettingsIntegration.Exists(path))
            {
                var result = TunnelTreeConfigurationStorage.Load(path);
                if (!result.Succeeded || result.Configuration is null)
                    throw new InvalidDataException(LocalizationService.Get("Error_CannotLoadCatalog") + string.Join("; ", result.Errors.Select(e => e.Message)));
                _configuration = result.Configuration;
                if (result.Errors.Count > 0) warning = string.Join("; ", result.Errors.Select(e => e.Message));
            }
            else if (_settings.LegacyConnections.Count != 0)
            {
                _configuration = new(TunnelTreeConfiguration.FormatVersion, _settings.LegacyConnections);
                TunnelTreeConfigurationStorage.Save(_configuration, path);
                warning = LocalizationService.Get("Status_LegacyMigrated");
            }
            SelectedMode = _settings.BaseSettings.Tun?.Enabled == true ? SingBoxRuntimeMode.Tun : SingBoxRuntimeMode.Proxy;
            _loaded = true;
            Status = warning ?? LocalizationService.Format("Status_DataPath", path);
            ApplyTheme();
            ApplicationJournal.Current.Write("storage", $"Loaded catalog: {path}; profiles={_configuration.Profiles.Count}; connections={_configuration.Connections.Count}; mode={SelectedMode}; warning={warning is not null}");
            LogEngineSelection("Settings loaded");
        }
        catch (Exception ex)
        {
            Status = LocalizationService.Format("Status_LoadFailed", UiText.Exception(ex));
            ApplicationJournal.Current.Failure("Load settings/catalog", ex);
        }
        Rebuild();
        _trafficTimer.Tick += async (_, _) =>
        {
            MonitorNetworkDns();
            await RefreshTrafficAsync();
        };
        _trafficTimer.Start();
    }

    private void RefreshLocalizedUi()
    {
        foreach (var (id, running) in _running)
            _runningTrees[id] = new ProfileTreeItem(running.Profile, null, running.Catalog);
        OnPropertyChanged(nameof(DnsStrategyOptions));
        OnPropertyChanged(nameof(SelectedDnsStrategy));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(ApplicationLogPath));
        Rebuild();
        ProjectConnections(true);
        NotifyTrayStatus();
    }

    private void ApplyTheme()
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = _settings.Theme switch { "Light" => ThemeVariant.Light, "Dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
    }

    public bool ApplySettings(ApplicationSettings settings, out string error)
    {
        error = "";
        if (!CanEdit) { error = LocalizationService.Get("Error_SettingsBlocked"); return false; }
        try
        {
            var oldPath = SettingsIntegration.ConfigurationPath(_settings);
            var newPath = SettingsIntegration.ConfigurationPath(settings);
            if (!string.Equals(oldPath, newPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                if (SettingsIntegration.Exists(newPath)) throw new IOException(LocalizationService.Get("Error_DestinationCatalog"));
                TunnelTreeConfigurationStorage.Save(_configuration, newPath);
            }
            ApplicationSettingsStorage.Save(settings, _settingsPath);
            if (_settings.Tray.StartWithWindows != settings.Tray.StartWithWindows)
            {
                try { Services.WindowsStartupRegistration.Apply(settings.Tray.StartWithWindows); }
                catch (Exception ex) { ApplicationJournal.Current.Failure("Apply Windows startup", ex); }
            }
            _settings = settings;
            LocalizationService.Apply(settings.Language);
            _rebuilding = true;
            try { SelectedMode = settings.BaseSettings.Tun?.Enabled == true ? SingBoxRuntimeMode.Tun : SingBoxRuntimeMode.Proxy; }
            finally { _rebuilding = false; }
            foreach (var id in _ports.Keys.Where(id => !Active(_processManager.GetState(id))).ToArray()) _ports.Remove(id);
            _previews.Clear(); _checks.Clear();
            if (AnyActive) CaptureSystemDns();
            RefreshPendingConfigurations();
            ApplyTheme();
            Status = LocalizationService.Format("Status_SettingsSaved", newPath) +
                (_pending.Count > 0 ? " | " + LocalizationService.Get("Pending_Settings") : "");
            ApplicationJournal.Current.Write("storage", $"Settings saved; catalog={newPath}");
            LogEngineSelection("Settings saved");
            RefreshState();
            NotifyTrayStatus();
            return true;
        }
        catch (Exception ex) { error = UiText.Exception(ex); ApplicationJournal.Current.Failure("Save settings", ex); return false; }
    }

    private bool Commit(TunnelTreeConfiguration updated, string? profileId = null, string? nodeId = null, string? connectionId = null)
    {
        if (!CanEdit) return false;
        try
        {
            TunnelTreeConfigurationStorage.Save(updated, SettingsIntegration.ConfigurationPath(_settings));
            _configuration = updated;
            var ids = updated.Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in _traffic.Keys.Where(id => !ids.Contains(id)).ToArray()) _traffic.Remove(id);
            foreach (var id in _trafficErrors.Keys.Where(id => !ids.Contains(id)).ToArray()) _trafficErrors.Remove(id);
            _connectionMonitor.RetainProfiles(ids);
            _previews.Clear(); _checks.Clear();
            Status = LocalizationService.Get("Status_Saved");
            ApplicationJournal.Current.Write("storage", $"Catalog saved; profiles={updated.Profiles.Count}; connections={updated.Connections.Count}");
            RefreshPendingConfigurations();
            if (_pending.Count > 0) Status += " | " + LocalizationService.Get("Pending_Settings");
            Rebuild(profileId, nodeId, connectionId);
            NotifyTrayStatus();
            return true;
        }
        catch (Exception ex) { Status = LocalizationService.Format("Status_SaveFailed", UiText.Exception(ex)); ApplicationJournal.Current.Failure("Save catalog", ex); return false; }
    }

    private void Rebuild(string? profileId = null, string? nodeId = null, string? connectionId = null)
    {
        profileId ??= SelectedProfile?.Id;
        nodeId ??= SelectedTreeItem?.Node?.Id;
        connectionId ??= SelectedConnection?.Id;
        _rebuilding = true;
        try
        {
            _index = new ConfigurationIndex(_configuration);
            var catalog = _index.Connections;
            Connections.Clear();
            foreach (var c in _configuration.Connections) Connections.Add(c);
            Profiles.Clear();
            _profileItems.Clear();
            foreach (var profile in _configuration.Profiles)
            {
                var item = new ProfileTreeItem(profile, null, catalog);
                Profiles.Add(item);
                _profileItems.Add(profile.Id, item);
            }
            var root = Profiles.FirstOrDefault(p => p.Profile.Id == profileId) ?? Profiles.FirstOrDefault();
            SelectedTreeItem = root is null ? null : FindItem(root, nodeId) ?? root;
            SelectedConnection = (connectionId is not null ? catalog.GetValueOrDefault(connectionId) : null) ?? Connections.FirstOrDefault();
            ShowNodeSecrets = false;
        }
        finally { _rebuilding = false; }
        RefreshState();
    }

    private static ProfileTreeItem? FindItem(ProfileTreeItem item, string? nodeId)
    {
        if (nodeId is null || item.Node?.Id == nodeId) return item;
        foreach (var child in item.Children) if (FindItem(child, nodeId) is { } found) return found;
        return null;
    }

    partial void OnSelectedTreeItemChanged(ProfileTreeItem? value)
    {
        if (_rebuilding) return;
        ResetSecretsAndRefreshPreview();
        NotifySelection();
        RefreshSelectedRuntime();
        RefreshActions();
    }

    partial void OnSelectedConnectionChanged(VpnConnection? value)
    {
        if (_rebuilding) return;
        OnPropertyChanged(nameof(CatalogUsageText));
        OnPropertyChanged(nameof(ProposedTopologyPath));
        OnPropertyChanged(nameof(EditorCatalogConnection));
        ResetSecretsAndRefreshPreview();
        RefreshActions();
    }

    partial void OnSelectedModeChanged(SingBoxRuntimeMode value)
    {
        if (_rebuilding) return;
        OnPropertyChanged(nameof(ModeHint));
        RefreshActions();
    }

    partial void OnShowNodeSecretsChanged(bool value) { if (!_rebuilding) RefreshNodeSettings(); }

    private void ResetSecretsAndRefreshPreview()
    {
        if (ShowNodeSecrets) ShowNodeSecrets = false; // the property callback refreshes once
        else RefreshNodeSettings();
    }

    private void RefreshNodeSettings()
    {
        var connection = InspectedConnection;
        NodeSettingsTitle = connection is null ? LocalizationService.Get("Status_SelectNodeOrCatalog") :
            LocalizationService.Format(!_inspectCatalog && SelectedTreeItem?.Node is not null ? "Status_NodeConnection" : "Status_CatalogConnection", connection.Name);
        // Immutable connection instances change on save; process events and repeated selections cannot change their JSON.
        if (ReferenceEquals(_previewConnection, connection) && _previewShowsSecrets == ShowNodeSecrets) return;
        var settings = connection?.Settings;
        NodeSettingsJson = settings is null ? "" : (ShowNodeSecrets ? settings : SingBoxDiagnostics.Redact(settings))!.ToJsonString(PreviewOptions);
        _previewConnection = connection;
        _previewShowsSecrets = ShowNodeSecrets;
    }

    [RelayCommand(CanExecute = nameof(CanEditInspectedConnection))]
    private Task EditInspectedConnectionAsync() => EditConnectionCoreAsync(InspectedConnection);

    private void NotifySelection()
    {
        OnPropertyChanged(nameof(SelectedProfileName));
        OnPropertyChanged(nameof(SelectedProfileItem));
        NotifyMonitoringSelection();
        OnPropertyChanged(nameof(SelectedTopologyPath));
        OnPropertyChanged(nameof(EditorParentPath));
        OnPropertyChanged(nameof(EditorCatalogConnection));
        OnPropertyChanged(nameof(CatalogUsageText));
        OnPropertyChanged(nameof(ProposedTopologyPath));
        OnPropertyChanged(nameof(SelectedNodeName));
        OnPropertyChanged(nameof(SelectedRoutingSummary));
        _syncingDnsStrategy = true;
        RefreshDnsSources();
        OnPropertyChanged(nameof(SelectedDnsStrategy));
        _syncingDnsStrategy = false;
        OnPropertyChanged(nameof(CanChangeDnsStrategy));
    }

    private void NotifyMonitoringSelection()
    {
        OnPropertyChanged(nameof(MonitoringRoot));
        OnPropertyChanged(nameof(MonitoringSelection));
        OnPropertyChanged(nameof(MonitoringPath));
    }

    // Full tree refresh only on load/save/settings/close, never on a selection or config preview.
    private void RefreshState()
    {
        foreach (var item in Profiles) UpdateProfileRuntime(item, _processManager.GetState(item.Profile.Id));
        RefreshSelectedRuntime();
        RefreshNodeSettings();
        NotifySelection();
        OnPropertyChanged(nameof(ModeHint));
        RefreshActions();
        NotifyTrayStatus();
    }

    private void UpdateProfileRuntime(ProfileTreeItem item, SingBoxProcessInfo state)
    {
        item.Detail = TrayPresentation.ProcessStateText(state.State) + (Active(state) ? " " + state.Mode : "") +
            (_ports.TryGetValue(item.Profile.Id, out int port) ? $" :{port}" : "") +
            (_pending.Contains(item.Profile.Id) ? " | " + LocalizationService.Get("Pending_Short") : "");
        UpdateTrafficTree(item, state);
        if (_runningTrees.TryGetValue(item.Profile.Id, out var runningTree) && !ReferenceEquals(item, runningTree))
        {
            runningTree.Detail = item.Detail;
            UpdateTrafficTree(runningTree, state);
        }
    }

    private void RefreshProfileRuntime(string id, SingBoxProcessInfo? state = null)
    {
        state ??= _processManager.GetState(id);
        if (!Active(state)) _ports.Remove(id);
        if (_profileItems.TryGetValue(id, out var item)) UpdateProfileRuntime(item, state);
        if (SelectedProfile?.Id == id)
        {
            NotifyMonitoringSelection();
            RefreshSelectedRuntime(state);
        }
        RefreshActions();
        NotifyTrayStatus();
    }

    private void RefreshSelectedRuntime(SingBoxProcessInfo? info = null)
    {
        var p = SelectedProfile;
        info ??= p is null ? null : _processManager.GetState(p.Id);
        if (p is not null && info is not null && !Active(info)) _ports.Remove(p.Id);
        ProcessStateText = info is null ? LocalizationService.Get("Common_Stopped") : TrayPresentation.ProcessStateText(info.State) + (Active(info) ? " | " + info.Mode : "") +
            (info.ProcessId is int pid ? $" | PID {pid}" : "") +
            (info.State == SingBoxProcessState.Running ? " | " + LocalizationService.Get("Status_ProcessUnverified") : "") +
            (info.LastError is null ? "" : " | " + info.LastError);
        GeneratedConfigPreview = p is not null && _previews.TryGetValue(p.Id, out var preview) ? preview : "";
        CheckConfigResult = p is not null && _checks.TryGetValue(p.Id, out var check) ? check : "";
        RunningConfigPreview = p is not null && _running.TryGetValue(p.Id, out var running)
            ? (_processManager.RuntimePreview(p.Id) is { Length: > 0 } actual ? actual : running.RedactedPreview) : "";
        OnPropertyChanged(nameof(ProxyAddress));
        OnPropertyChanged(nameof(HasPendingChanges));
        OnPropertyChanged(nameof(HasRunningConfiguration));
        OnPropertyChanged(nameof(PendingSettingsText));
        ReconnectCommand.NotifyCanExecuteChanged();
    }

    private void RefreshActions()
    {
        var previous = Actions;
        var next = MainCommandState.Evaluate(_index, _processManager.GetAllStates(), _loaded, _closing,
            SelectedProfile, SelectedTreeItem?.Node, SelectedConnection, InspectedConnection, SelectedMode, _hasTunPrivileges);
        if (next == previous) return;
        Actions = next;
        OnPropertyChanged(nameof(Actions));
        // A changed tooltip is not necessarily a change in CanExecute.
        if (previous?.Settings.Enabled != next.Settings.Enabled) OnPropertyChanged(nameof(CanChangeSettings));
        if (previous?.AddProfile.Enabled != next.AddProfile.Enabled) AddProfileCommand.NotifyCanExecuteChanged();
        if (previous?.RenameProfile.Enabled != next.RenameProfile.Enabled)
        {
            RenameProfileCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanChangeDnsStrategy));
        }
        if (previous?.DeleteProfile.Enabled != next.DeleteProfile.Enabled) DeleteProfileCommand.NotifyCanExecuteChanged();
        if (previous?.AddConnection.Enabled != next.AddConnection.Enabled) AddConnectionCommand.NotifyCanExecuteChanged();
        if (previous?.EditConnection.Enabled != next.EditConnection.Enabled) EditConnectionCommand.NotifyCanExecuteChanged();
        if (previous?.DeleteConnection.Enabled != next.DeleteConnection.Enabled) DeleteConnectionCommand.NotifyCanExecuteChanged();
        if (previous?.EditInspectedConnection.Enabled != next.EditInspectedConnection.Enabled) EditInspectedConnectionCommand.NotifyCanExecuteChanged();
        if (previous?.AddRoot.Enabled != next.AddRoot.Enabled) AddRootNodeCommand.NotifyCanExecuteChanged();
        if (previous?.AddChild.Enabled != next.AddChild.Enabled) AddChildNodeCommand.NotifyCanExecuteChanged();
        if (previous?.DeleteNode.Enabled != next.DeleteNode.Enabled)
        {
            DeleteNodeCommand.NotifyCanExecuteChanged();
            MoveNodeCommand.NotifyCanExecuteChanged();
        }
        if (previous?.EditRouting.Enabled != next.EditRouting.Enabled) EditRoutingCommand.NotifyCanExecuteChanged();
        if (previous?.Generate.Enabled != next.Generate.Enabled) GenerateConfigCommand.NotifyCanExecuteChanged();
        if (previous?.Check.Enabled != next.Check.Enabled) CheckConfigCommand.NotifyCanExecuteChanged();
        if (previous?.Connect.Enabled != next.Connect.Enabled) ConnectCommand.NotifyCanExecuteChanged();
        if (previous?.Disconnect.Enabled != next.Disconnect.Enabled) DisconnectCommand.NotifyCanExecuteChanged();
    }

    private bool CanMutateProfileNow(string id)
    {
        if (CanEdit && _configuration.Profiles.Any(p => p.Id == id)) return true;
        Status = LocalizationService.Get("Hint_NotLoaded");
        RefreshActions();
        return false;
    }

    private bool CanMutateConnectionNow(string id)
    {
        if (CanEdit && _index.Connections.ContainsKey(id)) return true;
        Status = LocalizationService.Get("Hint_NotLoaded");
        RefreshActions();
        return false;
    }

    private static Window? MainOwner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
    private Window? Owner => ProfileEditorOwner ?? MainOwner;
    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N");

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task AddProfileAsync()
    {
        if (Owner is not { } owner) return;
        var value = await new TextPromptWindow(LocalizationService.Get("Dialog_NewProfile"), LocalizationService.Get("Dialog_ProfileName"), LocalizationService.Get("Common_New")).ShowDialogAndGetResult(owner);
        if (string.IsNullOrWhiteSpace(value)) return;
        var profile = new VpnProfile(NewId("prof-"), value.Trim());
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections, _configuration.Profiles.Append(profile).ToArray()), profile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task RenameProfileAsync()
    {
        if (SelectedProfile is not { } p || Owner is not { } owner) return;
        var value = await new TextPromptWindow(LocalizationService.Get("Dialog_RenameProfile"), LocalizationService.Get("Dialog_ProfileName"), p.Name).ShowDialogAndGetResult(owner);
        if (!string.IsNullOrWhiteSpace(value)) ReplaceProfile(p.WithName(value.Trim()));
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is not { } p || Owner is not { } owner) return;
        if (await new ConfirmWindow(LocalizationService.Get("Dialog_DeleteProfile"), LocalizationService.Format("Dialog_DeleteNamed", p.Name)).ShowDialogAndGetResult(owner) != true) return;
        if (!CanMutateProfileNow(p.Id) || Active(_processManager.GetState(p.Id)) || _restarting.Contains(p.Id)) return;
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections, _configuration.Profiles.Where(x => x.Id != p.Id).ToArray()));
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private Task AddConnectionAsync() => EditConnectionCoreAsync(null);

    [RelayCommand(CanExecute = nameof(CanEditConnection))]
    private Task EditConnectionAsync() => EditConnectionCoreAsync(SelectedConnection);

    private async Task EditConnectionCoreAsync(VpnConnection? original)
    {
        if (Owner is not { } owner) return;
        try
        {
            JsonDocument doc;
            string source;
            string? engine = SingBoxEngineLocator.Resolve(_settings);
            if (engine is not null && File.Exists(engine))
            {
                try { doc = await SingBoxSchemaProvider.LoadForEngineAsync(engine, Path.Combine(SettingsIntegration.ResolvePath(_settings.StorageDirectory), "schema-cache")); source = LocalizationService.Get("Status_SchemaFromEngine"); }
                catch (Exception ex) { doc = SingBoxSchemaProvider.LoadBundled(); source = LocalizationService.Format("Status_SchemaBundledUnavailable", UiText.Exception(ex)); }
            }
            else { doc = SingBoxSchemaProvider.LoadBundled(); source = LocalizationService.Get("Status_SchemaBundledNoEngine"); }
            using (doc)
            {
                var editor = new ConnectionEditorWindow(original, new SchemaEditorModel(doc.RootElement), LocalizationService.SchemaLanguage, source);
                var result = await editor.ShowDialog<VpnConnection?>(owner);
                if (result is null || (original is not null && !CanMutateConnectionNow(original.Id))) return;
                var catalog = original is null ? _configuration.Connections.Append(result) : _configuration.Connections.Select(c => c.Id == result.Id ? result : c);
                Commit(new(TunnelTreeConfiguration.FormatVersion, catalog.ToArray(), _configuration.Profiles), connectionId: result.Id);
            }
        }
        catch (Exception ex) { Status = LocalizationService.Format("Status_ConnectionEditor", UiText.Exception(ex)); }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteConnection))]
    private async Task DeleteConnectionAsync()
    {
        if (SelectedConnection is not { } c || Owner is not { } owner) return;
        var references = _index.References(c.Id);
        if (references.Count > 0) { Status = LocalizationService.Format("Status_ConnectionUsedBy", string.Join(", ", references.Select(p => p.Name))); return; }
        if (await new ConfirmWindow(LocalizationService.Get("Dialog_DeleteConnection"), LocalizationService.Format("Dialog_DeleteNamed", c.Name)).ShowDialogAndGetResult(owner) != true) return;
        if (_index.References(c.Id).Count != 0) { RefreshActions(); return; }
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections.Where(x => x.Id != c.Id).ToArray(), _configuration.Profiles));
    }

    private async Task<bool> ConfirmWireGuardReuseAsync(VpnProfile profile, VpnConnection connection)
    {
        // Reusing a parent node is fine. Creating another instance of the same
        // WireGuard client settings can make both instances compete for one peer.
        if (connection.Protocol == "wireguard" && _index.References(connection.Id).Any(p => p.Id == profile.Id))
        {
            if (Owner is not { } owner) return false;
            var dialog = new ConfirmWindow(LocalizationService.Get("Topology_DuplicateWireGuardTitle"),
                LocalizationService.Format("Topology_DuplicateWireGuardMessage", connection.Name), defaultYes: false)
                { Width = 560, Height = 220 };
            if (await dialog.ShowDialogAndGetResult(owner) != true) return false;
        }
        // Do not commit a stale profile after the confirmation.
        if (!ReferenceEquals(_configuration.Profiles.FirstOrDefault(x => x.Id == profile.Id), profile))
        {
            Status = LocalizationService.Get("DeleteBranch_ProfileChanged");
            return false;
        }
        return CanMutateProfileNow(profile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanAddRoot))]
    private async Task AddRootNodeAsync()
    {
        if (SelectedProfile is not { } p || SelectedConnection is not { } c || !CanMutateProfileNow(p.Id)) return;
        if (!await ConfirmWireGuardReuseAsync(p, c)) return;
        var node = new VpnNode(NewId("node-"), c.Id);
        ReplaceProfile(p.WithRootNodes(p.RootNodes.Append(node).ToArray()), node.Id);
    }

    [RelayCommand(CanExecute = nameof(CanAddChild))]
    private async Task AddChildNodeAsync()
    {
        if (SelectedProfile is not { } p || SelectedTreeItem?.Node is not { } parent || SelectedConnection is not { } c || !CanMutateProfileNow(p.Id)) return;
        if (!await ConfirmWireGuardReuseAsync(p, c)) return;
        var child = new VpnNode(NewId("node-"), c.Id);
        ReplaceProfile(p.WithRootNodes(Rewrite(p.RootNodes, parent.Id, n => new VpnNode(n.Id, n.ConnectionId, n.Children.Append(child).ToArray()))), child.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditNode))]
    private async Task MoveNodeAsync()
    {
        if (SelectedProfile is not { } p || SelectedTreeItem?.Node is not { } node ||
            SelectedProfileItem is not { } root || Owner is not { } owner || !CanMutateProfileNow(p.Id)) return;
        var dialog = new MoveBranchWindow(root, SelectedTreeItem);
        var result = await dialog.ShowDialog<VpnProfile?>(owner);
        if (result is null) return;
        if (!ReferenceEquals(_configuration.Profiles.FirstOrDefault(x => x.Id == p.Id), p))
        {
            Status = LocalizationService.Get("DeleteBranch_ProfileChanged");
            return;
        }
        ReplaceProfile(result, node.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditNode))]
    private async Task DeleteNodeAsync()
    {
        if (SelectedProfile is not { } p || SelectedTreeItem?.Node is not { } node || Owner is not { } owner) return;
        if (!CanMutateProfileNow(p.Id)) return;
        var plan = new BranchDeletion(p, node.Id);
        VpnProfile? result;
        if (plan.RequiresRoutingDecision)
            result = await new DeleteBranchWindow(plan, SelectedTreeItem.FullPath, _index.Connections).ShowDialog<VpnProfile?>(owner);
        else
        {
            if (await new ConfirmWindow(LocalizationService.Get("Dialog_DeleteBranch"), LocalizationService.Format("Dialog_DeleteBranchMessage", SelectedTreeItem.Name)).ShowDialogAndGetResult(owner) != true) return;
            result = plan.Apply(false, null);
        }
        if (result is null) return;
        // A modal normally prevents edits; do not overwrite a newer profile if one appeared.
        if (!ReferenceEquals(_configuration.Profiles.FirstOrDefault(x => x.Id == p.Id), p))
        {
            Status = LocalizationService.Get("DeleteBranch_ProfileChanged");
            return;
        }
        ReplaceProfile(result, plan.ParentId);
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task EditRoutingAsync()
    {
        if (SelectedProfile is not { } p || Owner is not { } owner) return;
        var dialog = new RoutingEditorWindow(p, _index.Connections, SelectedTreeItem?.Node?.Id);
        var result = await dialog.ShowDialog<VpnProfile?>(owner);
        if (dialog.Accepted && result is not null) ReplaceProfile(result, SelectedTreeItem?.Node?.Id);
    }

    private void ReplaceProfile(VpnProfile p, string? nodeId = null)
    {
        if (!CanMutateProfileNow(p.Id)) return;
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections, _configuration.Profiles.Select(x => x.Id == p.Id ? p : x).ToArray()), p.Id, nodeId);
    }

    private static IReadOnlyList<VpnNode> Rewrite(IEnumerable<VpnNode> nodes, string target, Func<VpnNode, VpnNode?> replace) =>
        nodes.Select(n => n.Id == target ? replace(n) : new VpnNode(n.Id, n.ConnectionId, Rewrite(n.Children, target, replace))).OfType<VpnNode>().ToArray();

    private int GetPort(string id, bool forRestart = false)
    {
        if (_ports.TryGetValue(id, out int port) && (!forRestart ||
            _running.TryGetValue(id, out var running) &&
            running.ConfiguredPort == ConfiguredProxyPort &&
            running.ListenAddress == (_settings.BaseSettings.LocalProxy?.ListenAddress ?? "127.0.0.1"))) return port;
        int first = _settings.BaseSettings.LocalProxy?.ListenPort ?? 2080;
        if (first is < 1 or > 65535) throw new InvalidOperationException(LocalizationService.Get("Error_InvalidProxyPort"));
        for (int candidate = first; candidate <= 65535; candidate++)
        {
            if (_ports.ContainsValue(candidate)) continue;
            try { var test = new TcpListener(IPAddress.Parse(_settings.BaseSettings.LocalProxy?.ListenAddress ?? "127.0.0.1"), candidate); test.Start(); test.Stop(); return candidate; }
            catch (SocketException) { }
        }
        throw new InvalidOperationException(LocalizationService.Get("Error_NoLoopbackPort"));
    }

    private SingBoxRuntimeMode ModeFor(VpnProfile profile)
    {
        var info = _processManager.GetState(profile.Id);
        return Active(info) ? info.Mode : SelectedMode;
    }

    private int ConfiguredProxyPort => _settings.BaseSettings.LocalProxy?.ListenPort ?? 2080;

    public SystemDnsSnapshot ReadSystemDns(string? editedTunName = null)
    {
        var excluded = _running.Values.Select(r => r.TunInterface).OfType<string>()
            .Append(_settings.BaseSettings.Tun?.InterfaceName ?? "TunnelTree");
        if (!string.IsNullOrWhiteSpace(editedTunName)) excluded = excluded.Append(editedTunName);
        return SystemDnsSnapshot.Capture(excluded, _systemDns.InterfaceName);
    }

    private SystemDnsSnapshot CaptureSystemDns() => _systemDns = ReadSystemDns();

    private void MonitorNetworkDns()
    {
        if (_closing || !AnyActive || _settings.BaseSettings.Tun is not { MonitorSystemDns: true } tun ||
            (tun.DnsMode != PrimaryDnsMode.System && !tun.BootstrapDnsAutomatic) ||
            DateTimeOffset.UtcNow < _nextDnsCheck) return;
        _nextDnsCheck = DateTimeOffset.UtcNow.AddSeconds(5);
        var old = _systemDns;
        var current = CaptureSystemDns();
        if (old.InterfaceName == current.InterfaceName && old.Servers.SequenceEqual(current.Servers)) return;
        ApplicationJournal.Current.Write("dns", $"System DNS changed; interface={current.InterfaceName}; servers={string.Join(", ", current.Servers)}");
        RefreshPendingConfigurations();
        RefreshState();
    }

    private JsonObject Build(VpnProfile profile, int port, SingBoxRuntimeMode mode) =>
        SingBoxRuntimePolicy.BuildRuntime(profile, _index.Connections, _settings.BaseSettings, port, mode, _systemDns);

    private void RefreshPendingConfigurations()
    {
        // Called only on saves/network changes (not on traffic samples).
        // Build against the current catalog, even before Rebuild refreshes the UI index.
        var catalog = _configuration.Connections.ToDictionary(c => c.Id, StringComparer.Ordinal);
        if (_running.Count == 0) return;
        string? enginePath;
        try { enginePath = SingBoxEngineLocator.Resolve(_settings); }
        catch (Exception) { enginePath = null; }
        foreach (var (id, running) in _running)
        {
            if (!Active(_processManager.GetState(id))) continue;
            var profile = _configuration.Profiles.FirstOrDefault(p => p.Id == id);
            if (profile is null) continue;
            bool changed;
            try
            {
                var config = SingBoxRuntimePolicy.BuildRuntime(profile, catalog, _settings.BaseSettings, GetPort(id, true), running.Mode, _systemDns);
                changed = !running.Matches(enginePath, ConfiguredProxyPort, config);
                _previews[id] = SingBoxDiagnostics.Redact(config)!.ToJsonString(PreviewOptions);
            }
            catch (Exception ex)
            {
                changed = true;
                _previews[id] = LocalizationService.Format("Status_GenerateError", UiText.Exception(ex));
            }
            bool wasPending = _pending.Contains(id);
            if (changed) _pending.Add(id); else _pending.Remove(id);
            if (wasPending != changed)
                ApplicationJournal.Current.Write("config", $"Profile={id}; pending restart={changed}");
        }
    }

    private RunningConfiguration PrepareRunning(VpnProfile profile, string engine, SingBoxRuntimeMode mode, int port)
    {
        var config = Build(profile, port, mode);
        LogConfiguration("Connect", profile, mode, config);
        return new RunningConfiguration(profile, _index.Connections, engine, mode, port, ConfiguredProxyPort, config);
    }

    private async Task StartPreparedAsync(RunningConfiguration snapshot)
    {
        string id = snapshot.Profile.Id;
        if (Active(_processManager.GetState(id))) return;
        _ports[id] = snapshot.Port;
        _running[id] = snapshot;
        _runningTrees[id] = new ProfileTreeItem(snapshot.Profile, null, snapshot.Catalog);
        _pending.Remove(id);
        _previews[id] = snapshot.RedactedPreview;
        AppendLog(id, "manager", LocalizationService.Format("Status_StartingMode", snapshot.Mode, snapshot.Port));
        try
        {
            await _processManager.StartAsync(id, snapshot.EnginePath, snapshot.CreateRuntimeJson(), mode: snapshot.Mode, enableDiagnostics: true);
        }
        finally
        {
            if (!Active(_processManager.GetState(id)))
            {
                _ports.Remove(id);
                _running.Remove(id);
                _runningTrees.Remove(id);
                _pending.Remove(id);
            }
            RefreshProfileRuntime(id);
        }
    }

    private void LogEngineSelection(string operation)
    {
        try { ApplicationJournal.Current.Engine(operation, SingBoxEngineLocator.Locate(_settings)); }
        catch (Exception ex) { ApplicationJournal.Current.Failure("Resolve engine path", ex); }
    }

    private string ResolveEngineForOperation(string operation)
    {
        if (Services.EngineInstaller.IsInstalling)
            throw new InvalidOperationException(LocalizationService.Get("Engine_Busy"));
        var location = SingBoxEngineLocator.Locate(_settings);
        ApplicationJournal.Current.Engine(operation, location);
        return location.Path is { } path && System.IO.File.Exists(path) ? path :
            throw new InvalidOperationException(LocalizationService.Get("Error_SelectSingBox"));
    }

    private static void LogConfiguration(string operation, VpnProfile profile, SingBoxRuntimeMode mode, JsonObject config)
    {
        var final = config["route"]?["final"]?.ToString() ?? "-";
        var dnsFinal = config["dns"]?["final"]?.ToString();
        var servers = (config["dns"]?["servers"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? [];
        var dns = servers.FirstOrDefault(server => server["tag"]?.ToString() == dnsFinal);
        var bootstrap = servers.FirstOrDefault(server => server["tag"]?.ToString() == "tt-dns-bootstrap")?["server"]?.ToString() ?? "-";
        string dnsExit = dns is null ? "n/a" : dns["detour"]?.ToString() ?? "direct (no detour)";
        ApplicationJournal.Current.Write("config", $"{operation}; profile={profile.Id}; mode={mode}; final={final}; bootstrap DNS={bootstrap}; primary DNS={dns?["server"]?.ToString() ?? "-"}; primary DNS exit={dnsExit}; DNS source={profile.DnsSource ?? "application"}; DNS rules={(config["dns"]?["rules"] as JsonArray)?.Count ?? 0}");
    }

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private void GenerateConfig()
    {
        if (SelectedProfile is not { } p) return;
        try
        {
            var mode = ModeFor(p);
            CaptureSystemDns();
            if (AnyActive) RefreshPendingConfigurations();
            var config = Build(p, GetPort(p.Id, Active(_processManager.GetState(p.Id))), mode);
            _previews[p.Id] = SingBoxDiagnostics.Redact(config)!.ToJsonString(PreviewOptions);
            LogConfiguration("Generate", p, mode, config);
        }
        catch (Exception e) { _previews[p.Id] = LocalizationService.Format("Status_GenerateError", UiText.Exception(e)); ApplicationJournal.Current.Failure("Generate config", e); }
        RefreshSelectedRuntime();
    }

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task CheckConfigAsync()
    {
        if (SelectedProfile is not { } p) return;
        try
        {
            var mode = ModeFor(p);
            CaptureSystemDns();
            if (AnyActive) RefreshPendingConfigurations();
            var config = Build(p, GetPort(p.Id, Active(_processManager.GetState(p.Id))), mode);
            var engine = ResolveEngineForOperation("Check configuration");
            LogConfiguration("Check", p, mode, config);
            var check = await _processManager.CheckAsync(engine, config.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact), mode: mode);
            _checks[p.Id] = $"ExitCode={check.ExitCode}\n{check.Output}\n{check.Error}";
            AppendLog(p.Id, "check", _checks[p.Id]);
            ApplicationJournal.Current.Write("check", $"Manual check; profile={p.Id}; exit={check.ExitCode}");
        }
        catch (Exception ex) { _checks[p.Id] = LocalizationService.Format("Status_CheckFailed", UiText.Exception(ex)); AppendLog(p.Id, "check", _checks[p.Id]); ApplicationJournal.Current.Failure("Check config", ex); }
        RefreshSelectedRuntime();
    }

    [RelayCommand(CanExecute = nameof(CanConnect), AllowConcurrentExecutions = true)]
    private async Task ConnectAsync()
    {
        if (SelectedProfile is not { } p) return;
        try
        {
            var engine = ResolveEngineForOperation("Connect");
            var mode = SelectedMode;
            if (mode == SingBoxRuntimeMode.Tun)
            {
                if (!SingBoxRuntimePolicy.HasTunPrivileges())
                    throw new InvalidOperationException(LocalizationService.Get("Error_TunAdmin"));
                if (Owner is not { } owner) return;
                var confirm = new ConfirmWindow(LocalizationService.Get("Dialog_TunTitle"), LocalizationService.Get("Dialog_TunConfirm"));
                confirm.Height = 200;
                if (await confirm.ShowDialogAndGetResult(owner) != true) return;
                if (AnyActive) throw new InvalidOperationException(LocalizationService.Get("Error_StopOthersForTun"));
            }
            if (Active(_processManager.GetState(p.Id)) || _restarting.Contains(p.Id)) return;
            p = _configuration.Profiles.FirstOrDefault(x => x.Id == p.Id) ?? throw new InvalidOperationException("Profile no longer exists.");
            CaptureSystemDns();
            ApplicationJournal.Current.Write("dns", $"System DNS before start; interface={_systemDns.InterfaceName}; servers={string.Join(", ", _systemDns.Servers)}");
            if (AnyActive) RefreshPendingConfigurations();
            await StartPreparedAsync(PrepareRunning(p, engine, mode, GetPort(p.Id)));
        }
        catch (Exception ex) { Status = LocalizationService.Format("Status_ConnectFailed", UiText.Exception(ex)); AppendLog(p.Id, "manager", Status); ApplicationJournal.Current.Failure("Connect", ex); }
        RefreshProfileRuntime(p.Id);
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect), AllowConcurrentExecutions = true)]
    private async Task DisconnectAsync()
    {
        if (SelectedProfile is not { } p) return;
        try
        {
            ApplicationJournal.Current.Write("session", $"Disconnect requested; profile={p.Id}");
            await _processManager.StopAsync(p.Id);
        }
        catch (Exception ex) { AppendLog(p.Id, "manager", LocalizationService.Format("Status_StopFailed", UiText.Exception(ex))); ApplicationJournal.Current.Failure("Disconnect", ex); }
        RefreshProfileRuntime(p.Id);
    }

    private void AppendLog(string id, string stream, string line) => _logs.Append(id, stream, line);
    public ProfileLogSnapshot? ReadLog(string? id, long revision = -1) => _logs.Read(id, revision);
    public string ApplicationLogPath => ApplicationJournal.Current.FilePath ?? LocalizationService.Get("Status_InMemoryLog");

    [RelayCommand]
    private void ClearLog() { if (SelectedProfile is { } p) _logs.Clear(p.Id); }

    private async Task RefreshTrafficAsync()
    {
        if (_closing || _trafficRefreshing) return;
        var active = _processManager.GetAllStates().Where(s => s.State == SingBoxProcessState.Running).ToArray();
        if (active.Length == 0) return;
        _trafficRefreshing = true;
        try
        {
            // HTTP and JSON parsing stay off the UI thread. Only small counter strings are projected here.
            var token = _trafficLifetime.Token;
            var samples = await Task.Run(() => Task.WhenAll(active.Select(s => _processManager.GetTrafficAsync(s.ProfileId, token))), token);
            if (_closing || token.IsCancellationRequested) return;
            foreach (var sample in samples)
            {
                var state = _processManager.GetState(sample.ProfileId);
                if (state.State != SingBoxProcessState.Running || state.StartedAtUtc != sample.StartedAtUtc) continue;
                if (sample.Succeeded) { _traffic[sample.ProfileId] = sample; _trafficErrors.Remove(sample.ProfileId); }
                else _trafficErrors[sample.ProfileId] = sample.Error ?? LocalizationService.Get("Status_TrafficUnavailable");
                ApplyConnectionSample(sample, state);
                if (_profileItems.TryGetValue(sample.ProfileId, out var item)) UpdateTrafficTree(item, state);
                if (_runningTrees.TryGetValue(sample.ProfileId, out var runningTree)) UpdateTrafficTree(runningTree, state);
            }
            _connectionMonitor.RetainProfiles(active.Select(s => s.ProfileId).ToHashSet(StringComparer.Ordinal));
            ProjectConnections();
            NotifyTrayStatus();
        }
        catch (OperationCanceledException) when (_trafficLifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            // A failed monitoring tick must never take down the UI or the engine.
            if (!_closing)
                foreach (var state in active)
                {
                    _trafficErrors[state.ProfileId] = LocalizationService.Get("Status_TrafficRefreshFailed");
                    _connectionMonitor.ApplyFailure(state.ProfileId, LocalizationService.Get("Status_TrafficRefreshFailed"));
                    if (_profileItems.TryGetValue(state.ProfileId, out var item)) UpdateTrafficTree(item, _processManager.GetState(state.ProfileId));
                    if (_runningTrees.TryGetValue(state.ProfileId, out var runningTree)) UpdateTrafficTree(runningTree, _processManager.GetState(state.ProfileId));
                }
            if (!_closing) ProjectConnections();
            if (!_closing) NotifyTrayStatus();
        }
        finally { _trafficRefreshing = false; }
    }

    private void UpdateTrafficTree(ProfileTreeItem item, SingBoxProcessInfo state)
    {
        _traffic.TryGetValue(item.Profile.Id, out var snapshot);
        if (snapshot?.StartedAtUtc != state.StartedAtUtc) snapshot = null;
        _trafficErrors.TryGetValue(item.Profile.Id, out string? error);
        ProjectTraffic(item, state.State == SingBoxProcessState.Running, snapshot, error);
    }

    private static void ProjectTraffic(ProfileTreeItem item, bool running, SingBoxTrafficSnapshot? snapshot, string? error)
    {
        TrafficCounters? counters = snapshot?.Profile;
        bool node = item.Node is not null;
        if (node)
        {
            counters = null;
            if (item.TrafficTag is string tag && snapshot is not null)
                snapshot.Nodes.TryGetValue(tag, out counters);
        }
        string approx = node ? "≈ " : "";
        item.TrafficTotal = counters is null ? LocalizationService.Get("Traffic_TotalEmpty") :
            LocalizationService.Format("Traffic_Total", approx, FormatBytes(counters.Upload), FormatBytes(counters.Download));
        item.TrafficRate = !running ? (counters is null ? "" : LocalizationService.Get("Traffic_SpeedZero")) :
            error is not null ? LocalizationService.Get("Traffic_SpeedStale") :
            counters?.UploadPerSecond is double up && counters.DownloadPerSecond is double down
                ? LocalizationService.Format("Traffic_Speed", approx, FormatBytes(up), FormatBytes(down))
                : LocalizationService.Get("Traffic_SpeedEmpty");
        item.UploadRate = running && error is null ? counters?.UploadPerSecond : null;
        item.DownloadRate = running && error is null ? counters?.DownloadPerSecond : null;
        item.TrafficStatus = (node
            ? LocalizationService.Get("Traffic_NodeHint")
            : LocalizationService.Get("Traffic_ProfileHint")) +
            (error is not null ? " " + error : "") +
            (running && counters is null ? LocalizationService.Get("Traffic_WaitingSample") :
             !running && counters is not null ? LocalizationService.Get("Traffic_LastSession") : "");
        foreach (var child in item.Children) ProjectTraffic(child, running, snapshot, error);
    }

    private void ApplyConnectionSample(SingBoxTrafficSnapshot sample, SingBoxProcessInfo state)
    {
        if (!sample.Succeeded)
        {
            _connectionMonitor.ApplyFailure(sample.ProfileId, sample.Error ?? LocalizationService.Get("Status_ConnectionsStale"));
            return;
        }
        var running = _running.GetValueOrDefault(sample.ProfileId);
        var profile = running?.Profile ?? _configuration.Profiles.FirstOrDefault(p => p.Id == sample.ProfileId);
        string name = profile?.Name ?? sample.ProfileId;
        var tags = running?.Tags ?? (profile is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : SingBoxConnections.MapTags(profile, _index.Connections));
        double monotonic = sample.MonotonicSeconds ?? sample.CapturedAtUtc.ToUnixTimeMilliseconds() / 1000d;
        _connectionMonitor.ApplySuccess(sample.ProfileId, name, sample.StartedAtUtc ?? state.StartedAtUtc,
            sample.ActiveConnections, tags, monotonic, sample.CapturedAtUtc);
    }

    internal void ProjectConnections(bool force = false) =>
        ConnectionsMonitor.Project(DateTimeOffset.Now, force);

    internal ActiveConnectionMonitor ConnectionMonitor => _connectionMonitor;

    private static readonly string[] ByteUnits = ["B", "KiB", "MiB", "GiB", "TiB"];
    private static string FormatBytes(double value)
    {
        int unit = 0;
        while (value >= 1024 && unit < ByteUnits.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "0" : "0.##", System.Globalization.CultureInfo.CurrentCulture) + " " + ByteUnits[unit];
    }

    public IReadOnlyList<VpnProfile> DiagnosticProfiles => _configuration.Profiles;
    public string? SelectedProfileId => SelectedProfile?.Id;
    public Task<SingBoxDiagnosticSnapshot> GetDiagnosticsAsync(string id, CancellationToken token, IReadOnlyList<string>? endpoints = null) =>
        _processManager.GetDiagnosticsAsync(id, token, endpoints);
    public string DiagnosticLog(string id) => _logs.Text(id);
    public string DiagnosticPreview(string id) => _running.TryGetValue(id, out var running) ? running.RedactedPreview : _previews.GetValueOrDefault(id) ?? "";
    public string DiagnosticCheck(string id) => _checks.TryGetValue(id, out var result) ? result : "";
    public string DiagnosticEnginePath => SingBoxEngineLocator.Resolve(_settings) ?? LocalizationService.Get("Status_NotConfigured");
    public string DiagnosticProxy(string id) => _running.TryGetValue(id, out var running) ? $"{running.ListenAddress}:{running.Port}" : LocalizationService.Get("Status_NotAssigned");

    public async Task StopOwnedProcessesAsync()
    {
        _closing = true;
        _trafficTimer.Stop();
        _trafficLifetime.Cancel();
        RefreshState();
        try { await _processManager.DisposeAsync(); }
        catch (Exception ex) { ApplicationJournal.Current.Failure("Shutdown owned sessions", ex); _closing = false; RefreshState(); throw; }
        ApplicationJournal.Current.Write("app", "Owned sessions stopped.");
        NotifyTrayStatus();
    }

    internal bool IsShuttingDown => _closing;
    internal bool HasActiveProfiles => AnyActive;

    internal TrayRuntimeSnapshot CaptureTraySnapshot()
    {
        var states = _processManager.GetAllStates();
        var byId = states.ToDictionary(s => s.ProfileId, StringComparer.Ordinal);
        var profiles = new List<TrayProfileRuntime>(_configuration.Profiles.Count);
        foreach (var profile in _configuration.Profiles)
        {
            var state = byId.GetValueOrDefault(profile.Id) ?? new SingBoxProcessInfo(profile.Id, SingBoxProcessState.Stopped, null, null, null, null);
            var commands = MainCommandState.Evaluate(_index, states, _loaded, _closing, profile, null, null, null, SelectedMode, _hasTunPrivileges);
            profiles.Add(TrayPresentation.EvaluateProfile(profile, state, commands));
        }
        var status = TrayPresentation.StatusOf(states);
        var traffic = TrayPresentation.SumTraffic(states, _traffic, _trafficErrors);
        bool canStopAll = !_closing && states.Any(Active);
        return new(status, profiles, traffic, canStopAll, TrayPresentation.FormatToolTip(status, profiles, traffic));
    }

    internal void SelectProfile(string profileId)
    {
        if (_profileItems.TryGetValue(profileId, out var item)) SelectedTreeItem = item;
    }

    internal async Task StartProfileAsync(string profileId)
    {
        if (ProfileEditorOwner is { } editor) { editor.Activate(); return; }
        SelectProfile(profileId);
        if (ConnectCommand.CanExecute(null)) await ConnectAsync();
        else Status = Actions?.Connect.Hint ?? LocalizationService.Get("Error_CannotStartProfile");
    }

    internal async Task StopProfileAsync(string profileId)
    {
        if (ProfileEditorOwner is { } editor) { editor.Activate(); return; }
        SelectProfile(profileId);
        if (DisconnectCommand.CanExecute(null)) await DisconnectAsync();
    }

    [RelayCommand(CanExecute = nameof(CanReconnect))]
    private async Task ReconnectAsync()
    {
        if (SelectedProfile is { } p) await RestartProfileAsync(p.Id, fromEditor: true);
    }

    internal async Task RestartProfileAsync(string profileId, bool fromEditor = false)
    {
        if (!fromEditor && ProfileEditorOwner is { } editor) { editor.Activate(); return; }
        SelectProfile(profileId);
        var initial = _processManager.GetState(profileId);
        if (!Active(initial))
        {
            if (ConnectCommand.CanExecute(null)) await ConnectAsync();
            return;
        }
        if (_closing || initial.State != SingBoxProcessState.Running || !_restarting.Add(profileId)) return;
        ReconnectCommand.NotifyCanExecuteChanged();
        ConnectCommand.NotifyCanExecuteChanged();
        try
        {
            var profile = _configuration.Profiles.First(p => p.Id == profileId);
            CaptureSystemDns();
            var engine = ResolveEngineForOperation("Reconnect");
            var snapshot = PrepareRunning(profile, engine, initial.Mode, GetPort(profileId, true));
            var check = await _processManager.CheckAsync(engine, snapshot.CreateRuntimeJson(), mode: initial.Mode);
            _checks[profileId] = $"ExitCode={check.ExitCode}\n{check.Output}\n{check.Error}";
            if (check.ExitCode != 0)
                throw new InvalidOperationException(LocalizationService.Get("Pending_PreflightFailed"));
            // Never interrupt the old connection if the saved configuration changed during preflight.
            var latest = _configuration.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (_closing || !ReferenceEquals(initial, _processManager.GetState(profileId)) || latest is null ||
                !snapshot.Matches(SingBoxEngineLocator.Resolve(_settings), ConfiguredProxyPort,
                    Build(latest, snapshot.Port, initial.Mode)))
                throw new InvalidOperationException(LocalizationService.Get("Pending_ChangedDuringCheck"));
            await _processManager.StopAsync(profileId);
            if (_closing || Active(_processManager.GetState(profileId))) return;
            CaptureSystemDns();
            latest = _configuration.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (latest is null || !snapshot.Matches(SingBoxEngineLocator.Resolve(_settings), ConfiguredProxyPort,
                Build(latest, snapshot.Port, initial.Mode)))
                throw new InvalidOperationException(LocalizationService.Get("Pending_ChangedDuringCheck"));
            await StartPreparedAsync(snapshot);
        }
        catch (Exception ex)
        {
            Status = LocalizationService.Format("Status_ConnectFailed", UiText.Exception(ex));
            AppendLog(profileId, "manager", Status);
            ApplicationJournal.Current.Failure("Reconnect", ex);
        }
        finally
        {
            _restarting.Remove(profileId);
            ConnectCommand.NotifyCanExecuteChanged();
            RefreshPendingConfigurations();
            RefreshProfileRuntime(profileId);
        }
    }

    internal async Task StopAllProfilesAsync()
    {
        if (_closing) return;
        try
        {
            ApplicationJournal.Current.Write("session", "Stop all profiles requested.");
            await _processManager.StopAllAsync();
        }
        catch (Exception ex)
        {
            Status = LocalizationService.Format("Status_StopAllFailed", UiText.Exception(ex));
            ApplicationJournal.Current.Failure("Stop all profiles", ex);
        }
        RefreshState();
    }

    private void NotifyTrayStatus() => TrayStatusChanged?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private static void Exit()
    {
        if (MainOwner is MainWindow window) window.RequestExit();
        else MainOwner?.Close();
    }
}
