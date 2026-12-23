using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.Core;
using TunnelTree.App;
using TunnelTree.App.Views;

namespace TunnelTree.App.ViewModels;

public sealed class NodeViewModel : ObservableObject
{
    private readonly VpnNode _node;

    public NodeViewModel(VpnNode node)
    {
        _node = node ?? throw new ArgumentNullException(nameof(node));
        Children = new ObservableCollection<NodeViewModel>();
        foreach (var child in _node.Children)
            Children.Add(new NodeViewModel(child));
    }

    public string Id => _node.Id;
    public string? ConnectionId => _node.ConnectionId;
    public IReadOnlyList<VpnNode> ChildrenData => _node.Children;
    public ObservableCollection<NodeViewModel> Children { get; }

    public IEnumerable<NodeViewModel> ChildrenView => Children;

    public void RefreshChildren()
    {
        Children.Clear();
        foreach (var child in _node.Children)
            Children.Add(new NodeViewModel(child));
    }
}

public sealed class ProfileViewModel : ObservableObject
{
    private VpnProfile _profile;

    public ProfileViewModel(VpnProfile profile)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Roots = new ObservableCollection<NodeViewModel>();
        foreach (var root in _profile.RootNodes)
            Roots.Add(new NodeViewModel(root));
    }

    public string Id => _profile.Id;

    public string Name
    {
        get => _profile.Name;
        set
        {
            if (value == _profile.Name) return;
            // VpnProfile is immutable; create a new instance preserving roots.
            var updated = new VpnProfile(_profile.Id, value ?? string.Empty, _profile.RootNodes);
            _profile = updated;
            OnPropertyChanged(nameof(Name));
        }
    }

    public IReadOnlyList<VpnNode> RootNodesData => _profile.RootNodes;
    public ObservableCollection<NodeViewModel> Roots { get; }

    public IEnumerable<NodeViewModel> Children => Roots;

    public VpnProfile Profile => _profile;

    public void ReplaceProfile(VpnProfile profile)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        RefreshRoots();
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(RootNodesData));
    }

    public void RefreshRoots()
    {
        Roots.Clear();
        foreach (var root in _profile.RootNodes)
            Roots.Add(new NodeViewModel(root));
    }
}

public sealed class ConnectionCatalogViewModel : ObservableObject
{
    public ObservableCollection<VpnConnection> Connections { get; } = new();

    public void Load(IEnumerable<VpnConnection> connections)
    {
        Connections.Clear();
        foreach (var c in connections)
            Connections.Add(c);
    }
}

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly List<VpnProfile> _profiles = new();
    private readonly List<VpnConnection> _catalog = new();
    private readonly SingBoxProcessManager _processManager = new();
    private readonly StringBuilder _processLog = new();
    private const int MaxProcessLogChars = 24000;

    public ObservableCollection<ProfileViewModel> Profiles { get; } = new();
    public ConnectionCatalogViewModel Catalog { get; } = new();

    private object? _selectedTreeItem;
    public object? SelectedTreeItem
    {
        get => _selectedTreeItem;
        set
        {
            if (!SetProperty(ref _selectedTreeItem, value))
                return;

            if (value is ProfileViewModel profile)
            {
                SelectedProfile = profile;
                SelectedNode = null;
            }
            else if (value is NodeViewModel node)
            {
                SelectedNode = node;
                SelectedProfile = FindProfileContaining(node) ?? SelectedProfile;
            }
            else
            {
                SelectedNode = null;
            }
        }
    }

    private ProfileViewModel? _selectedProfile;
    public ProfileViewModel? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (SetProperty(ref _selectedProfile, value))
            {
                RenameProfileCommand.NotifyCanExecuteChanged();
                DeleteProfileCommand.NotifyCanExecuteChanged();
                AddRootNodeCommand.NotifyCanExecuteChanged();
                GenerateConfigCommand.NotifyCanExecuteChanged();
                CheckConfigCommand.NotifyCanExecuteChanged();
                ConnectCommand.NotifyCanExecuteChanged();
                DisconnectCommand.NotifyCanExecuteChanged();
                RefreshProcessState();
            }
        }
    }

    private NodeViewModel? _selectedNode;
    public NodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (SetProperty(ref _selectedNode, value))
            {
                AddChildNodeCommand.NotifyCanExecuteChanged();
                DeleteNodeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private VpnConnection? _selectedConnection;
    public VpnConnection? SelectedConnection
    {
        get => _selectedConnection;
        set
        {
            if (SetProperty(ref _selectedConnection, value))
            {
                EditConnectionCommand.NotifyCanExecuteChanged();
                DeleteConnectionCommand.NotifyCanExecuteChanged();
                AddRootNodeCommand.NotifyCanExecuteChanged();
                AddChildNodeCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string ValidationSummary => _validationSummary;
    private string _validationSummary = string.Empty;

    public MainViewModel()
    {
        // Synthetic in-memory data.
        var wg = new VpnConnection("conn-wg", "WireGuard home", "endpoint", new System.Text.Json.Nodes.JsonObject { ["type"] = "wireguard", ["mtu"] = 1420 });
        var oc = new VpnConnection("conn-oc", "OpenConnect office", "endpoint", new System.Text.Json.Nodes.JsonObject { ["type"] = "openconnect" });
        _catalog.Add(wg);
        _catalog.Add(oc);
        Catalog.Load(_catalog);

        var root = new VpnNode("node-1", "conn-wg");
        var profile = new VpnProfile("prof-home", "Home", new[] { root });
        _profiles.Add(profile);
        Profiles.Add(new ProfileViewModel(profile));

        SelectedTreeItem = Profiles.Count > 0 ? Profiles[0] : null;
        SelectedConnection = Catalog.Connections.Count > 0 ? Catalog.Connections[0] : null;
        _processManager.StateChanged += OnProcessStateChanged;
        _processManager.LogReceived += OnProcessLogReceived;
        RefreshProcessState();
        UpdateValidationSummary();
    }

    public Task StopOwnedProcessesAsync() => _processManager.StopAllAsync();

    public void AddProfile(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var id = "prof-" + Guid.NewGuid().ToString("N")[..8];
        var profile = new VpnProfile(id, name, Array.Empty<VpnNode>());
        _profiles.Add(profile);
        var vm = new ProfileViewModel(profile);
        Profiles.Add(vm);
        SelectedTreeItem = vm;
        UpdateValidationSummary();
    }

    public void RenameProfile(ProfileViewModel vm, string name)
    {
        if (vm is null || string.IsNullOrWhiteSpace(name)) return;
        vm.Name = name;
        UpdateValidationSummary();
    }

    public void DeleteProfile(ProfileViewModel vm)
    {
        if (vm is null) return;
        _profiles.RemoveAll(p => p.Id == vm.Id);
        Profiles.Remove(vm);
        if (SelectedProfile == vm)
        {
            SelectedTreeItem = null;
            SelectedProfile = null;
            SelectedNode = null;
        }
        UpdateValidationSummary();
    }

    public void AddRootNode(ProfileViewModel profileVm, VpnConnection connection)
    {
        if (profileVm is null || connection is null) return;
        var node = new VpnNode("node-" + Guid.NewGuid().ToString("N")[..8], connection.Id);
        var updated = new VpnProfile(profileVm.Id, profileVm.Name, new List<VpnNode>(profileVm.RootNodesData) { node });
        ReplaceProfile(profileVm, updated);
        UpdateValidationSummary();
    }

    public void AddChildNode(NodeViewModel parentVm, VpnConnection connection)
    {
        if (parentVm is null || connection is null) return;
        var parentNode = FindNodeData(SelectedProfile?.Profile, parentVm.Id);
        if (parentNode is null) return;

        var child = new VpnNode("node-" + Guid.NewGuid().ToString("N")[..8], connection.Id);
        var updatedChildren = new List<VpnNode>(parentNode.Children) { child };
        var updatedParent = new VpnNode(parentNode.Id, parentNode.ConnectionId, updatedChildren);
        ReplaceNodeInProfile(SelectedProfile?.Profile, parentNode.Id, updatedParent);
        UpdateValidationSummary();
    }

    public void DeleteNode(NodeViewModel nodeVm)
    {
        if (nodeVm is null || SelectedProfile is null) return;
        // Confirmation is handled by the view; this method performs the structural removal.
        var rootIndex = FindRootIndex(SelectedProfile.Profile, nodeVm.Id);
        if (rootIndex >= 0)
        {
            var roots = new List<VpnNode>(SelectedProfile.RootNodesData);
            roots.RemoveAt(rootIndex);
            var updated = new VpnProfile(SelectedProfile.Id, SelectedProfile.Name, roots);
            ReplaceProfile(SelectedProfile, updated);
        }
        else
        {
            RemoveChildFromParent(SelectedProfile.Profile, nodeVm.Id);
        }
        SelectedNode = null;
        UpdateValidationSummary();
    }

    private void ReplaceProfile(ProfileViewModel vm, VpnProfile updated)
    {
        var idx = _profiles.FindIndex(p => p.Id == vm.Id);
        if (idx >= 0) _profiles[idx] = updated;
        vm.ReplaceProfile(updated);
        OnPropertyChanged(nameof(Profiles));
    }

    private VpnNode? FindNodeData(VpnProfile? profile, string id)
    {
        if (profile is null) return null;
        foreach (var root in profile.RootNodes)
        {
            var found = FindNodeRecursive(root, id);
            if (found is not null) return found;
        }
        return null;
    }

    private VpnNode? FindNodeRecursive(VpnNode node, string id)
    {
        if (node.Id == id) return node;
        foreach (var child in node.Children)
        {
            var found = FindNodeRecursive(child, id);
            if (found is not null) return found;
        }
        return null;
    }

    private int FindRootIndex(VpnProfile profile, string id)
    {
        for (int i = 0; i < profile.RootNodes.Count; i++)
            if (profile.RootNodes[i].Id == id) return i;
        return -1;
    }

    private void ReplaceNodeInProfile(VpnProfile? profile, string targetId, VpnNode replacement)
    {
        if (profile is null) return;
        var roots = new List<VpnNode>();
        foreach (var root in profile.RootNodes)
            roots.Add(ReplaceRecursive(root, targetId, replacement) ?? root);
        var updated = new VpnProfile(profile.Id, profile.Name, roots);
        var vm = Profiles.FirstOrDefault(p => p.Id == profile.Id);
        if (vm is not null) ReplaceProfile(vm, updated);
    }

    private VpnNode? ReplaceRecursive(VpnNode node, string targetId, VpnNode replacement)
    {
        if (node.Id == targetId) return replacement;
        var children = new List<VpnNode>();
        bool changed = false;
        foreach (var child in node.Children)
        {
            var r = ReplaceRecursive(child, targetId, replacement);
            if (r is not null) { children.Add(r); changed = true; }
            else children.Add(child);
        }
        if (!changed) return null;
        return new VpnNode(node.Id, node.ConnectionId, children);
    }

    private void RemoveChildFromParent(VpnProfile profile, string childId)
    {
        var roots = new List<VpnNode>();
        foreach (var root in profile.RootNodes)
            roots.Add(RemoveRecursive(root, childId) ?? root);
        var updated = new VpnProfile(profile.Id, profile.Name, roots);
        var vm = Profiles.FirstOrDefault(p => p.Id == profile.Id);
        if (vm is not null) ReplaceProfile(vm, updated);
    }

    private VpnNode? RemoveRecursive(VpnNode node, string childId)
    {
        var children = new List<VpnNode>();
        bool changed = false;
        foreach (var child in node.Children)
        {
            if (child.Id == childId) { changed = true; continue; }
            var r = RemoveRecursive(child, childId);
            if (r is not null) { children.Add(r); changed = true; }
            else children.Add(child);
        }
        if (!changed) return null;
        return new VpnNode(node.Id, node.ConnectionId, children);
    }

    private void UpdateValidationSummary()
    {
        var connectionIds = new HashSet<string>(_catalog.Select(c => c.Id), StringComparer.Ordinal);
        var errors = new List<VpnProfileValidationError>();
        foreach (var p in _profiles)
            errors.AddRange(p.Validate(connectionIds));

        _validationSummary = errors.Count == 0 ? "Model valid." : string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}"));
        OnPropertyChanged(nameof(ValidationSummary));
    }

    [RelayCommand]
    private async Task AddConnectionAsync()
    {
        var window = new ConnectionEditorWindow(null, new TunnelTreeConfiguration(TunnelTreeConfiguration.FormatVersion, _catalog, _profiles));
        var result = await window.ShowDialogAndGetResult();
        if (result is null) return;
        _catalog.Add(result);
        Catalog.Load(_catalog);
        UpdateValidationSummary();
    }

    [RelayCommand(CanExecute = nameof(CanEditConnection))]
    private async Task EditConnectionAsync()
    {
        if (SelectedConnection is null) return;
        var window = new ConnectionEditorWindow(SelectedConnection, new TunnelTreeConfiguration(TunnelTreeConfiguration.FormatVersion, _catalog, _profiles));
        var result = await window.ShowDialogAndGetResult();
        if (result is null) return;
        var index = _catalog.FindIndex(c => c.Id == SelectedConnection.Id);
        if (index >= 0) _catalog[index] = result;
        Catalog.Load(_catalog);
        SelectedConnection = result;
        UpdateValidationSummary();
    }
    private bool CanEditConnection => SelectedConnection is not null;

    [RelayCommand(CanExecute = nameof(CanEditConnection))]
    private void DeleteConnection()
    {
        if (SelectedConnection is null) return;

        var referencingProfiles = _profiles
            .Where(p => p.RootNodes.Any(n => n.ConnectionId == SelectedConnection.Id))
            .Select(p => p.Name)
            .ToArray();

        if (referencingProfiles.Length > 0)
        {
            var message = $"Connection '{SelectedConnection.Name}' is referenced by profiles: {string.Join(", ", referencingProfiles)}. Remove those nodes first.";
            // In a real app show a MessageBox; here we keep it simple.
            return;
        }

        _catalog.RemoveAll(c => c.Id == SelectedConnection.Id);
        Catalog.Load(_catalog);
        if (SelectedConnection != null && !_catalog.Contains(SelectedConnection)) SelectedConnection = null;
        UpdateValidationSummary();
    }
    [RelayCommand]
    private async Task AddProfileAsync()
    {
        var owner = GetOwnerWindow();
        if (owner is null) return;
        var dialog = new TextPromptWindow("New profile", "Enter profile name:", "New profile");
        var result = await dialog.ShowDialogAndGetResult(owner);
        if (string.IsNullOrWhiteSpace(result)) return;
        AddProfile(result);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private async Task RenameProfileAsync()
    {
        if (SelectedProfile is null) return;
        var owner = GetOwnerWindow();
        if (owner is null) return;
        var dialog = new TextPromptWindow("Rename profile", "Enter new name:", SelectedProfile.Name);
        var result = await dialog.ShowDialogAndGetResult(owner);
        if (string.IsNullOrWhiteSpace(result)) return;
        RenameProfile(SelectedProfile, result);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private async Task DeleteProfileAsync()
    {
        if (SelectedProfile is null) return;
        var owner = GetOwnerWindow();
        if (owner is null) return;
        var confirm = new ConfirmWindow("Delete profile", $"Delete profile '{SelectedProfile.Name}'?");
        if (await confirm.ShowDialogAndGetResult(owner) != true) return;
        DeleteProfile(SelectedProfile);
    }
    private bool CanDeleteProfile => SelectedProfile is not null;

    [RelayCommand(CanExecute = nameof(CanDeleteNode))]
    private async Task DeleteNodeAsync()
    {
        if (SelectedNode is null) return;
        var owner = GetOwnerWindow();
        if (owner is null) return;
        var confirm = new ConfirmWindow("Delete node", $"Delete node '{SelectedNode.Id}' and its child branch?");
        if (await confirm.ShowDialogAndGetResult(owner) != true) return;
        DeleteNode(SelectedNode);
    }
    private bool CanDeleteNode => SelectedNode is not null;

    [RelayCommand(CanExecute = nameof(CanAddRootNode))]
    private void AddRootNode()
    {
        if (SelectedProfile is null || SelectedConnection is null) return;
        AddRootNode(SelectedProfile, SelectedConnection);
    }
    private bool CanAddRootNode => SelectedProfile is not null && SelectedConnection is not null;

    [RelayCommand(CanExecute = nameof(CanAddChildNode))]
    private void AddChildNode()
    {
        if (SelectedNode is null || SelectedConnection is null) return;
        AddChildNode(SelectedNode, SelectedConnection);
    }
    private bool CanAddChildNode => SelectedNode is not null && SelectedConnection is not null;

    // Existing commands preserved.
    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private void GenerateConfig()
    {
        if (SelectedProfile is null) return;
        try
        {
            var connections = _catalog.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var baseSettings = SingBoxEngineLocator.LoadLoopbackOnlyBaseSettings();
            var json = SingBoxConfigBuilder.Build(SelectedProfile.Profile, connections, baseSettings);
            var text = json.ToJsonString();
            var masked = MaskSecrets(text);
            // In a real app: open a preview window or set a property bound to a TextBox.
            // Here we keep it simple and store on the VM for binding.
            GeneratedConfigPreview = masked;
        }
        catch (InvalidOperationException ex)
        {
            GeneratedConfigPreview = $"Error: {ex.Message}";
        }
        OnPropertyChanged(nameof(GeneratedConfigPreview));
    }

    private string? _generatedConfigPreview;
    public string? GeneratedConfigPreview
    {
        get => _generatedConfigPreview;
        set => SetProperty(ref _generatedConfigPreview, value);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProfile))]
    private async Task CheckConfigAsync()
    {
        if (SelectedProfile is null) return;
        string? tempPath = null;
        try
        {
            var connections = _catalog.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var baseSettings = SingBoxEngineLocator.LoadLoopbackOnlyBaseSettings();
            var json = SingBoxConfigBuilder.Build(SelectedProfile.Profile, connections, baseSettings);

            tempPath = Path.Combine(Path.GetTempPath(), $"tunneltree-check-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(tempPath, json.ToJsonString());

            var enginePath = SingBoxEngineLocator.Resolve();
            if (string.IsNullOrWhiteSpace(enginePath) || !File.Exists(enginePath))
            {
                CheckConfigResult = "sing-box path not configured or not found.";
                OnPropertyChanged(nameof(CheckConfigResult));
                return;
            }

            var psi = new ProcessStartInfo
            {
                FileName = enginePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("check");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(tempPath);

            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                CheckConfigResult = "Failed to start sing-box.";
                OnPropertyChanged(nameof(CheckConfigResult));
                return;
            }

            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            CheckConfigResult = $"ExitCode={process.ExitCode}; Output={stdout.Trim()}; Error={stderr.Trim()}";
        }
        catch (Exception ex)
        {
            CheckConfigResult = $"Check failed: {ex.Message}";
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
            OnPropertyChanged(nameof(CheckConfigResult));
        }
    }

    private string? _checkConfigResult;
    public string? CheckConfigResult
    {
        get => _checkConfigResult;
        set => SetProperty(ref _checkConfigResult, value);
    }

    private static string MaskSecrets(string json)
    {
        // Simple mask for preview: replace quoted values of known sensitive keys.
        // Does not write to logs; keeps structure for UI inspection.
        return System.Text.RegularExpressions.Regex.Replace(
            json,
            "\"(private_key|password|secret|token|key)\"\\s*:\\s*\"[^\"]*\"",
            "\"$1\":\"***\"",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private ProfileViewModel? FindProfileContaining(NodeViewModel node)
    {
        foreach (var profile in Profiles)
        {
            if (ContainsNode(profile.Roots, node.Id))
                return profile;
        }
        return null;
    }

    private static bool ContainsNode(IEnumerable<NodeViewModel> nodes, string id)
    {
        foreach (var node in nodes)
        {
            if (node.Id == id) return true;
            if (ContainsNode(node.Children, id)) return true;
        }
        return false;
    }

    private static Window? GetOwnerWindow()
    {
        return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
    }

    private string _processStateText = "Stopped";
    public string ProcessStateText
    {
        get => _processStateText;
        private set => SetProperty(ref _processStateText, value);
    }

    private string _processLogText = string.Empty;
    public string ProcessLogText
    {
        get => _processLogText;
        private set => SetProperty(ref _processLogText, value);
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (SelectedProfile is null) return;

        var enginePath = SingBoxEngineLocator.Resolve();
        if (string.IsNullOrWhiteSpace(enginePath) || !File.Exists(enginePath))
        {
            ProcessStateText = "Failed: sing-box path not configured or not found.";
            return;
        }

        try
        {
            var connections = _catalog.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var baseSettings = SingBoxEngineLocator.LoadLoopbackOnlyBaseSettings();
            var json = SingBoxConfigBuilder.Build(SelectedProfile.Profile, connections, baseSettings);
            AppendProcessLog("manager", "Starting sing-box with loopback local proxy only. TUN, system proxy, routes and DNS are not changed.");
            await _processManager.StartAsync(SelectedProfile.Id, enginePath, json.ToJsonString());
        }
        catch (Exception ex)
        {
            AppendProcessLog("manager", "Connect failed: " + ex.Message);
            RefreshProcessState();
        }
    }

    private bool CanConnect =>
        SelectedProfile is not null &&
        _processManager.GetState(SelectedProfile.Id).State is SingBoxProcessState.Stopped or SingBoxProcessState.Failed;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        if (SelectedProfile is null) return;
        try
        {
            await _processManager.StopAsync(SelectedProfile.Id);
        }
        catch (Exception ex)
        {
            AppendProcessLog("manager", "Disconnect failed: " + ex.Message);
            RefreshProcessState();
        }
    }

    private bool CanDisconnect =>
        SelectedProfile is not null &&
        _processManager.GetState(SelectedProfile.Id).State is SingBoxProcessState.Starting or SingBoxProcessState.Running or SingBoxProcessState.Failed;

    private void OnProcessStateChanged(object? sender, SingBoxProcessInfo info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (SelectedProfile?.Id == info.ProfileId)
                RefreshProcessState();
        });
    }

    private void OnProcessLogReceived(object? sender, SingBoxLogEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (SelectedProfile is null || SelectedProfile.Id == e.ProfileId)
                AppendProcessLog(e.Stream, e.Line);
        });
    }

    private void RefreshProcessState()
    {
        if (SelectedProfile is null)
        {
            ProcessStateText = "Stopped";
        }
        else
        {
            var info = _processManager.GetState(SelectedProfile.Id);
            var pid = info.ProcessId is int processId ? $", PID={processId}" : string.Empty;
            var started = info.StartedAtUtc is DateTimeOffset startedAt ? $", started {startedAt.ToLocalTime():HH:mm:ss}" : string.Empty;
            var error = string.IsNullOrWhiteSpace(info.LastError) ? string.Empty : $", {info.LastError}";
            var meaning = info.State == SingBoxProcessState.Running
                ? " — process started, VPN connectivity is not confirmed"
                : string.Empty;
            ProcessStateText = $"{info.State}{pid}{started}{meaning}{error}";
        }

        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
    }

    private void AppendProcessLog(string stream, string line)
    {
        if (_processLog.Length > 0)
            _processLog.AppendLine();
        _processLog.Append('[').Append(stream).Append("] ").Append(line);
        if (_processLog.Length > MaxProcessLogChars)
            _processLog.Remove(0, _processLog.Length - MaxProcessLogChars);
        ProcessLogText = _processLog.ToString();
    }

    [RelayCommand]
    private static void Exit()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    }

    [RelayCommand]
    private static void Copy() { }

    [RelayCommand]
    private static void Paste() { }

    [RelayCommand]
    private static void About() { }
}
