using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
using TunnelTree.App.Models;
using TunnelTree.App.Views;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed class ProfileTreeItem : ObservableObject
{
    public VpnProfile Profile { get; }
    public VpnNode? Node { get; }
    public string Name { get; }
    private string _detail = "";
    public string Detail { get => _detail; set => SetProperty(ref _detail, value); }
    public IReadOnlyList<ProfileTreeItem> Children { get; }

    public ProfileTreeItem(VpnProfile profile, VpnNode? node, IReadOnlyDictionary<string, VpnConnection> catalog)
    {
        Profile = profile;
        Node = node;
        if (node is null) { Name = profile.Name; Detail = "Profile"; }
        else if (node.ConnectionId is string id && catalog.TryGetValue(id, out var connection))
        { Name = connection.Name; Detail = connection.Settings?["type"]?.ToString() ?? connection.Section; }
        else { Name = "Missing connection"; Detail = node.ConnectionId ?? ""; }
        Children = (node?.Children ?? profile.RootNodes).Select(n => new ProfileTreeItem(profile, n, catalog)).ToArray();
    }
}

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly string _settingsPath = SettingsIntegration.GetDefaultSettingsPath();
    private ApplicationSettings _settings = new();
    private TunnelTreeConfiguration _configuration = new(TunnelTreeConfiguration.FormatVersion);
    private readonly SingBoxProcessManager _processManager = new();
    private readonly Dictionary<string, int> _ports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StringBuilder> _logs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _previews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _checks = new(StringComparer.Ordinal);
    private bool _loaded;
    private bool _closing;
    private bool _rebuilding;
    private const int LogLimit = 100_000;
    private static readonly JsonSerializerOptions PreviewOptions = new(JsonSerializerOptions.Default) { WriteIndented = true };

    public ObservableCollection<ProfileTreeItem> Profiles { get; } = new();
    public ObservableCollection<VpnConnection> Connections { get; } = new();
    public ApplicationSettings Settings => _settings;
    public bool CanChangeSettings => _loaded && !_closing && !AnyActive;
    public SingBoxRuntimeMode[] ModeOptions { get; } = [SingBoxRuntimeMode.Proxy, SingBoxRuntimeMode.Tun];
    [ObservableProperty] private SingBoxRuntimeMode _selectedMode = SingBoxRuntimeMode.Proxy;
    [ObservableProperty] private string _nodeSettingsJson = "";
    [ObservableProperty] private string _nodeSettingsTitle = "";
    [ObservableProperty] private bool _showNodeSecrets;
    public string ModeHint => SelectedMode == SingBoxRuntimeMode.Tun
        ? (SingBoxRuntimePolicy.HasTunPrivileges() ? "TUN: system routes/DNS; exclusive session." : "TUN: run TunnelTree as administrator.")
        : "Proxy: per-profile loopback listener.";
    private VpnConnection? SelectedNodeConnection => SelectedTreeItem?.Node?.ConnectionId is string id
        ? _configuration.Connections.FirstOrDefault(c => c.Id == id) : null;
    private VpnConnection? InspectedConnection => SelectedTreeItem?.Node is not null ? SelectedNodeConnection : SelectedConnection;

    [ObservableProperty] private ProfileTreeItem? _selectedTreeItem;
    [ObservableProperty] private VpnConnection? _selectedConnection;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _processStateText = "Stopped";
    [ObservableProperty] private string _processLogText = "";
    [ObservableProperty] private string _generatedConfigPreview = "";
    [ObservableProperty] private string _checkConfigResult = "";

    public string SelectedProfileName => SelectedTreeItem?.Profile.Name ?? "No profile selected";
    public string SelectedNodeName => SelectedTreeItem?.Node is null ? "" : SelectedTreeItem.Name;
    public string ProxyAddress => SelectedTreeItem is { } item && _ports.TryGetValue(item.Profile.Id, out int port)
        ? $"{_settings.BaseSettings.LocalProxy?.Type.ToString() ?? "Mixed"} {_settings.BaseSettings.LocalProxy?.ListenAddress ?? "127.0.0.1"}:{port}" : "Assigned on connect";
    private VpnProfile? SelectedProfile => SelectedTreeItem?.Profile;
    private bool AnyActive => _processManager.GetAllStates().Any(Active);
    private static bool Active(SingBoxProcessInfo info) => info.ProcessId is not null || info.State is SingBoxProcessState.Starting or SingBoxProcessState.Running or SingBoxProcessState.Stopping;
    private bool IsActive(string id) => Active(_processManager.GetState(id));
    private bool CanEdit => _loaded && !_closing;
    private bool CanEditProfile => CanEdit && SelectedProfile is { } p && !IsActive(p.Id);
    private bool CanEditInspectedConnection => CanEdit && InspectedConnection is { } c && !_configuration.Profiles.Any(p => IsActive(p.Id) && References(p, c.Id));
    private bool CanEditConnection => CanEdit && SelectedConnection is { } c && !_configuration.Profiles.Any(p => IsActive(p.Id) && References(p, c.Id));
    private bool CanAddRoot => CanEditProfile && SelectedConnection is not null;
    private bool CanEditNode => CanEditProfile && SelectedTreeItem?.Node is not null;
    private bool CanAddChild => CanEditNode && SelectedConnection is not null;
    private bool CanGenerate => CanEdit && SelectedProfile is { RootNodes.Count: > 0 };
    private bool CanConnect => CanGenerate && !IsActive(SelectedProfile!.Id) &&
        !_processManager.GetAllStates().Any(info => Active(info) &&
            (SelectedMode == SingBoxRuntimeMode.Tun || info.Mode == SingBoxRuntimeMode.Tun));
    private bool CanDisconnect => !_closing && SelectedProfile is { } p && IsActive(p.Id);
    private static bool References(VpnProfile p, string id) => Walk(p.RootNodes).Any(n => n.ConnectionId == id);

    public MainViewModel()
    {
        _processManager.StateChanged += (_, info) => Dispatcher.UIThread.Post(() =>
        {
            if (!Active(_processManager.GetState(info.ProfileId))) _ports.Remove(info.ProfileId);
            RefreshState();
        });
        _processManager.LogReceived += (_, e) => Dispatcher.UIThread.Post(() => AppendLog(e.ProfileId, e.Stream, e.Line));
        try
        {
            _settings = SettingsIntegration.Load(_settingsPath, out var warning);
            string path = SettingsIntegration.ConfigurationPath(_settings);
            if (SettingsIntegration.Exists(path))
            {
                var result = TunnelTreeConfigurationStorage.Load(path);
                if (!result.Succeeded || result.Configuration is null)
                    throw new InvalidDataException("Cannot load catalog: " + string.Join("; ", result.Errors.Select(e => e.Message)));
                _configuration = result.Configuration;
                if (result.Errors.Count > 0) warning = string.Join("; ", result.Errors.Select(e => e.Message));
            }
            else if (_settings.LegacyConnections.Count != 0)
            {
                _configuration = new(TunnelTreeConfiguration.FormatVersion, _settings.LegacyConnections);
                TunnelTreeConfigurationStorage.Save(_configuration, path);
                warning = "Legacy connection catalog migrated. Old settings retained.";
            }
            SelectedMode = _settings.BaseSettings.Tun?.Enabled == true ? SingBoxRuntimeMode.Tun : SingBoxRuntimeMode.Proxy;
            _loaded = true;
            Status = warning ?? $"Data: {path}";
            ApplyTheme();
        }
        catch (Exception ex) { Status = "Data loading failed; editing disabled to protect existing files. " + ex.Message; }
        Rebuild();
    }

    private void ApplyTheme()
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = _settings.Theme switch { "Light" => ThemeVariant.Light, "Dark" => ThemeVariant.Dark, _ => ThemeVariant.Default };
    }

    public bool ApplySettings(ApplicationSettings settings, out string error)
    {
        error = "";
        if (!CanChangeSettings) { error = "Stop all profiles before changing settings."; return false; }
        try
        {
            var oldPath = SettingsIntegration.ConfigurationPath(_settings);
            var newPath = SettingsIntegration.ConfigurationPath(settings);
            if (!string.Equals(oldPath, newPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                if (SettingsIntegration.Exists(newPath)) throw new IOException("Destination already contains a catalog. Select an empty data directory.");
                TunnelTreeConfigurationStorage.Save(_configuration, newPath);
            }
            ApplicationSettingsStorage.Save(settings, _settingsPath);
            _settings = settings;
            SelectedMode = settings.BaseSettings.Tun?.Enabled == true ? SingBoxRuntimeMode.Tun : SingBoxRuntimeMode.Proxy;
            _ports.Clear(); _previews.Clear(); _checks.Clear();
            ApplyTheme();
            Status = $"Settings saved. Data: {newPath}";
            RefreshState();
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private bool Commit(TunnelTreeConfiguration updated, string? profileId = null, string? nodeId = null, string? connectionId = null)
    {
        if (!CanEdit) return false;
        try
        {
            TunnelTreeConfigurationStorage.Save(updated, SettingsIntegration.ConfigurationPath(_settings));
            _configuration = updated;
            _previews.Clear(); _checks.Clear();
            Status = "Saved.";
            Rebuild(profileId, nodeId, connectionId);
            return true;
        }
        catch (Exception ex) { Status = "Save failed: " + ex.Message; return false; }
    }

    private void Rebuild(string? profileId = null, string? nodeId = null, string? connectionId = null)
    {
        profileId ??= SelectedProfile?.Id;
        nodeId ??= SelectedTreeItem?.Node?.Id;
        connectionId ??= SelectedConnection?.Id;
        _rebuilding = true;
        try
        {
            var catalog = _configuration.Connections.ToDictionary(c => c.Id, StringComparer.Ordinal);
            Connections.Clear();
            foreach (var c in catalog.Values) Connections.Add(c);
            Profiles.Clear();
            foreach (var profile in _configuration.Profiles) Profiles.Add(new(profile, null, catalog));
            var root = Profiles.FirstOrDefault(p => p.Profile.Id == profileId) ?? Profiles.FirstOrDefault();
            SelectedTreeItem = root is null ? null : FindItem(root, nodeId) ?? root;
            SelectedConnection = Connections.FirstOrDefault(c => c.Id == connectionId) ?? Connections.FirstOrDefault();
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

    partial void OnSelectedTreeItemChanged(ProfileTreeItem? value) { ShowNodeSecrets = false; if (!_rebuilding) RefreshState(); }
    partial void OnSelectedConnectionChanged(VpnConnection? value) { ShowNodeSecrets = false; if (!_rebuilding) RefreshState(); }
    partial void OnSelectedModeChanged(SingBoxRuntimeMode value) { OnPropertyChanged(nameof(ModeHint)); if (!_rebuilding) RefreshState(); }
    partial void OnShowNodeSecretsChanged(bool value) => RefreshNodeSettings();

    private void RefreshNodeSettings()
    {
        var connection = InspectedConnection;
        NodeSettingsTitle = connection is null ? "Select a node or catalog connection." :
            (SelectedTreeItem?.Node is not null ? "Node connection: " : "Catalog connection: ") + connection.Name;
        var settings = connection?.Settings;
        NodeSettingsJson = settings is null ? "" : (ShowNodeSecrets ? settings : SingBoxDiagnostics.Redact(settings))!.ToJsonString(PreviewOptions);
    }

    [RelayCommand(CanExecute = nameof(CanEditInspectedConnection))]
    private Task EditInspectedConnectionAsync() => EditConnectionCoreAsync(InspectedConnection);


    private void RefreshState()
    {
        foreach (var item in Profiles)
        {
            var state = _processManager.GetState(item.Profile.Id);
            item.Detail = state.State.ToString() + (Active(state) ? " " + state.Mode : "") + (_ports.TryGetValue(item.Profile.Id, out int port) ? $" :{port}" : "");
        }
        var p = SelectedProfile;
        var info = p is null ? null : _processManager.GetState(p.Id);
        if (p is not null && info is not null && !Active(info)) _ports.Remove(p.Id);
        ProcessStateText = info is null ? "Stopped" : $"{info.State}" + (Active(info) ? " | " + info.Mode : "") +
            (info.ProcessId is int pid ? $" | PID {pid}" : "") +
            (info.State == SingBoxProcessState.Running ? " | process running, connectivity unverified" : "") +
            (info.LastError is null ? "" : " | " + info.LastError);
        ProcessLogText = p is not null && _logs.TryGetValue(p.Id, out var log) ? log.ToString() : "";
        GeneratedConfigPreview = p is not null && _previews.TryGetValue(p.Id, out var preview) ? preview : "";
        CheckConfigResult = p is not null && _checks.TryGetValue(p.Id, out var check) ? check : "";
        RefreshNodeSettings();
        OnPropertyChanged(nameof(ModeHint)); OnPropertyChanged(nameof(SelectedProfileName)); OnPropertyChanged(nameof(SelectedNodeName)); OnPropertyChanged(nameof(ProxyAddress)); OnPropertyChanged(nameof(CanChangeSettings));
        AddProfileCommand.NotifyCanExecuteChanged(); RenameProfileCommand.NotifyCanExecuteChanged(); DeleteProfileCommand.NotifyCanExecuteChanged();
        EditInspectedConnectionCommand.NotifyCanExecuteChanged();
        AddConnectionCommand.NotifyCanExecuteChanged(); EditConnectionCommand.NotifyCanExecuteChanged(); DeleteConnectionCommand.NotifyCanExecuteChanged();
        AddRootNodeCommand.NotifyCanExecuteChanged(); AddChildNodeCommand.NotifyCanExecuteChanged(); DeleteNodeCommand.NotifyCanExecuteChanged();
        GenerateConfigCommand.NotifyCanExecuteChanged(); CheckConfigCommand.NotifyCanExecuteChanged(); ConnectCommand.NotifyCanExecuteChanged(); DisconnectCommand.NotifyCanExecuteChanged();
    }

    private static Window? Owner => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
    private static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N");

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task AddProfileAsync()
    {
        if (Owner is not { } owner) return;
        var value = await new TextPromptWindow("New profile", "Profile name:", "New profile").ShowDialogAndGetResult(owner);
        if (string.IsNullOrWhiteSpace(value)) return;
        var profile = new VpnProfile(NewId("prof-"), value.Trim());
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections, _configuration.Profiles.Append(profile).ToArray()), profile.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task RenameProfileAsync()
    {
        if (SelectedProfile is not { } p || Owner is not { } owner) return;
        var value = await new TextPromptWindow("Rename profile", "Profile name:", p.Name).ShowDialogAndGetResult(owner);
        if (!string.IsNullOrWhiteSpace(value)) ReplaceProfile(new(p.Id, value.Trim(), p.RootNodes));
    }

    [RelayCommand(CanExecute = nameof(CanEditProfile))]
    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is not { } p || Owner is not { } owner) return;
        if (await new ConfirmWindow("Delete profile", $"Delete '{p.Name}'?").ShowDialogAndGetResult(owner) != true) return;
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
                try { doc = await SingBoxSchemaProvider.LoadForEngineAsync(engine, Path.Combine(SettingsIntegration.ResolvePath(_settings.StorageDirectory), "schema-cache")); source = "Schema from selected sing-box"; }
                catch (Exception ex) { doc = SingBoxSchemaProvider.LoadBundled(); source = "Bundled schema (engine schema unavailable): " + ex.Message; }
            }
            else { doc = SingBoxSchemaProvider.LoadBundled(); source = "Bundled schema (no engine selected)"; }
            using (doc)
            {
                var editor = new ConnectionEditorWindow(original, new SchemaEditorModel(doc.RootElement), _settings.Language, source);
                var result = await editor.ShowDialog<VpnConnection?>(owner);
                if (result is null) return;
                var catalog = original is null ? _configuration.Connections.Append(result) : _configuration.Connections.Select(c => c.Id == result.Id ? result : c);
                Commit(new(TunnelTreeConfiguration.FormatVersion, catalog.ToArray(), _configuration.Profiles), connectionId: result.Id);
            }
        }
        catch (Exception ex) { Status = "Connection editor: " + ex.Message; }
    }

    [RelayCommand(CanExecute = nameof(CanEditConnection))]
    private async Task DeleteConnectionAsync()
    {
        if (SelectedConnection is not { } c || Owner is not { } owner) return;
        var references = _configuration.Profiles.Where(p => References(p, c.Id)).Select(p => p.Name).ToArray();
        if (references.Length > 0) { Status = "Connection is used by: " + string.Join(", ", references); return; }
        if (await new ConfirmWindow("Delete connection", $"Delete '{c.Name}'?").ShowDialogAndGetResult(owner) != true) return;
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections.Where(x => x.Id != c.Id).ToArray(), _configuration.Profiles));
    }

    [RelayCommand(CanExecute = nameof(CanAddRoot))]
    private void AddRootNode()
    {
        if (SelectedProfile is not { } p || SelectedConnection is not { } c) return;
        var node = new VpnNode(NewId("node-"), c.Id);
        ReplaceProfile(new(p.Id, p.Name, p.RootNodes.Append(node).ToArray()), node.Id);
    }

    [RelayCommand(CanExecute = nameof(CanAddChild))]
    private void AddChildNode()
    {
        if (SelectedProfile is not { } p || SelectedTreeItem?.Node is not { } parent || SelectedConnection is not { } c) return;
        var child = new VpnNode(NewId("node-"), c.Id);
        ReplaceProfile(new(p.Id, p.Name, Rewrite(p.RootNodes, parent.Id, n => new VpnNode(n.Id, n.ConnectionId, n.Children.Append(child).ToArray()))), child.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditNode))]
    private async Task DeleteNodeAsync()
    {
        if (SelectedProfile is not { } p || SelectedTreeItem?.Node is not { } node || Owner is not { } owner) return;
        if (await new ConfirmWindow("Delete branch", $"Delete '{SelectedTreeItem.Name}' and its children?").ShowDialogAndGetResult(owner) != true) return;
        ReplaceProfile(new(p.Id, p.Name, Rewrite(p.RootNodes, node.Id, _ => null)));
    }

    private void ReplaceProfile(VpnProfile p, string? nodeId = null) =>
        Commit(new(TunnelTreeConfiguration.FormatVersion, _configuration.Connections, _configuration.Profiles.Select(x => x.Id == p.Id ? p : x).ToArray()), p.Id, nodeId);

    private static IReadOnlyList<VpnNode> Rewrite(IEnumerable<VpnNode> nodes, string target, Func<VpnNode, VpnNode?> replace) =>
        nodes.Select(n => n.Id == target ? replace(n) : new VpnNode(n.Id, n.ConnectionId, Rewrite(n.Children, target, replace))).OfType<VpnNode>().ToArray();

    private static IEnumerable<VpnNode> Walk(IEnumerable<VpnNode> roots)
    {
        var stack = new Stack<VpnNode>(roots);
        while (stack.TryPop(out var n)) { yield return n; foreach (var child in n.Children) stack.Push(child); }
    }

    private int GetPort(string id)
    {
        if (_ports.TryGetValue(id, out int port)) return port;
        int first = _settings.BaseSettings.LocalProxy?.ListenPort ?? 2080;
        if (first is < 1 or > 65535) throw new InvalidOperationException("Invalid proxy port in settings.");
        for (int candidate = first; candidate <= 65535; candidate++)
        {
            if (_ports.ContainsValue(candidate)) continue;
            try { var test = new TcpListener(IPAddress.Parse(_settings.BaseSettings.LocalProxy?.ListenAddress ?? "127.0.0.1"), candidate); test.Start(); test.Stop(); return candidate; }
            catch (SocketException) { }
        }
        throw new InvalidOperationException("No available loopback port.");
    }

    private SingBoxRuntimeMode ModeFor(VpnProfile profile)
    {
        var info = _processManager.GetState(profile.Id);
        return Active(info) ? info.Mode : SelectedMode;
    }

    private JsonObject Build(VpnProfile profile, int port, SingBoxRuntimeMode mode) =>
        SingBoxRuntimePolicy.BuildRuntime(profile, _configuration.Connections.ToDictionary(c => c.Id), _settings.BaseSettings, port, mode);

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private void GenerateConfig()
    {
        if (SelectedProfile is not { } p) return;
        try { _previews[p.Id] = SingBoxDiagnostics.Redact(Build(p, GetPort(p.Id), ModeFor(p)))!.ToJsonString(PreviewOptions); }
        catch (Exception e) { _previews[p.Id] = "Error: " + e.Message; }
        RefreshState();
    }

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task CheckConfigAsync()
    {
        if (SelectedProfile is not { } p) return;
        try
        {
            var mode = ModeFor(p);
            var config = Build(p, GetPort(p.Id), mode);
            var engine = SingBoxEngineLocator.Resolve(_settings) ?? throw new InvalidOperationException("Select sing-box in Settings.");
            var check = await _processManager.CheckAsync(engine, config.ToJsonString(), mode: mode);
            _checks[p.Id] = $"ExitCode={check.ExitCode}\n{check.Output}\n{check.Error}";
            AppendLog(p.Id, "check", _checks[p.Id]);
        }
        catch (Exception ex) { _checks[p.Id] = "Check failed: " + ex.Message; AppendLog(p.Id, "check", _checks[p.Id]); }
        RefreshState();
    }

    [RelayCommand(CanExecute = nameof(CanConnect), AllowConcurrentExecutions = true)]
    private async Task ConnectAsync()
    {
        if (SelectedProfile is not { } p) return;
        try
        {
            var engine = SingBoxEngineLocator.Resolve(_settings) ?? throw new InvalidOperationException("Select sing-box in Settings.");
            var mode = SelectedMode;
            if (mode == SingBoxRuntimeMode.Tun)
            {
                if (!SingBoxRuntimePolicy.HasTunPrivileges())
                    throw new InvalidOperationException("TUN requires administrator rights on Windows. Restart TunnelTree as administrator.");
                if (Owner is not { } owner) return;
                var confirm = new ConfirmWindow("TUN", "TUN changes system routes and DNS. Stop other VPN clients first. Start this exclusive TUN session?");
                confirm.Height = 200;
                if (await confirm.ShowDialogAndGetResult(owner) != true) return;
                if (AnyActive) throw new InvalidOperationException("Stop all other profiles before starting TUN.");
            }
            int port = GetPort(p.Id);
            var config = Build(p, port, mode);
            _ports[p.Id] = port;
            _previews[p.Id] = SingBoxDiagnostics.Redact(config)!.ToJsonString(PreviewOptions);
            AppendLog(p.Id, "manager", $"Starting {mode} with loopback port {port}. Windows system proxy is disabled.");
            await _processManager.StartAsync(p.Id, engine, config.ToJsonString(), mode: mode, enableDiagnostics: true);
        }
        catch (Exception ex) { Status = "Connect: " + ex.Message; AppendLog(p.Id, "manager", Status); }
        RefreshState();
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect), AllowConcurrentExecutions = true)]
    private async Task DisconnectAsync()
    {
        if (SelectedProfile is not { } p) return;
        try { await _processManager.StopAsync(p.Id); }
        catch (Exception ex) { AppendLog(p.Id, "manager", "Stop failed: " + ex.Message); }
        RefreshState();
    }

    private void AppendLog(string id, string stream, string line)
    {
        if (!_logs.TryGetValue(id, out var log)) _logs[id] = log = new StringBuilder();
        log.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(" [").Append(stream).Append("] ").AppendLine(line);
        if (log.Length > LogLimit) log.Remove(0, log.Length - LogLimit);
        if (SelectedProfile?.Id == id) ProcessLogText = log.ToString();
    }

    [RelayCommand]
    private void ClearLog() { if (SelectedProfile is { } p) { _logs.Remove(p.Id); ProcessLogText = ""; } }

    public IReadOnlyList<VpnProfile> DiagnosticProfiles => _configuration.Profiles;
    public string? SelectedProfileId => SelectedProfile?.Id;
    public Task<SingBoxDiagnosticSnapshot> GetDiagnosticsAsync(string id, System.Threading.CancellationToken token) =>
        _processManager.GetDiagnosticsAsync(id, token);
    public string DiagnosticLog(string id) => _logs.TryGetValue(id, out var log) ? log.ToString() : "";
    public string DiagnosticPreview(string id) => _previews.TryGetValue(id, out var preview) ? preview : "";
    public string DiagnosticCheck(string id) => _checks.TryGetValue(id, out var result) ? result : "";
    public string DiagnosticEnginePath => SingBoxEngineLocator.Resolve(_settings) ?? "Not configured";
    public string DiagnosticProxy(string id) => _ports.TryGetValue(id, out int port) ? $"{_settings.BaseSettings.LocalProxy?.ListenAddress ?? "127.0.0.1"}:{port}" : "Not assigned";

    public async Task StopOwnedProcessesAsync()
    {
        _closing = true;
        RefreshState();
        try { await _processManager.DisposeAsync(); }
        catch { _closing = false; RefreshState(); throw; }
    }

    [RelayCommand] private static void Exit() => Owner?.Close();
}
