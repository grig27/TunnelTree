using System;
using System.Collections.Generic;
using System.Linq;
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.Models;

/// <summary>Index of the current immutable configuration. Rebuilt only after loading or saving it.</summary>
internal sealed class ConfigurationIndex
{
    public IReadOnlyDictionary<string, VpnConnection> Connections { get; }
    private readonly Dictionary<string, List<VpnProfile>> _references = new(StringComparer.Ordinal);

    public ConfigurationIndex(TunnelTreeConfiguration configuration)
    {
        Connections = configuration.Connections.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var profile in configuration.Profiles)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var nodes = new Stack<VpnNode>(profile.RootNodes);
            while (nodes.TryPop(out var node))
            {
                if (node.ConnectionId is string id && seen.Add(id))
                {
                    if (!_references.TryGetValue(id, out var profiles)) _references[id] = profiles = new();
                    profiles.Add(profile);
                }
                foreach (var child in node.Children) nodes.Push(child);
            }
        }
    }

    public IReadOnlyList<VpnProfile> References(string id) =>
        _references.TryGetValue(id, out var profiles) ? profiles : Array.Empty<VpnProfile>();
}

public readonly record struct CommandAvailability(string Hint, bool Enabled)
{
    internal static CommandAvailability From(string description, string? blocked) =>
        new(blocked ?? description, blocked is null);
}

/// <summary>One UI snapshot supplies both CanExecute and the tooltip; no per-binding tree traversal.</summary>
public sealed record MainCommandState(
    CommandAvailability Settings, CommandAvailability AddProfile, CommandAvailability RenameProfile,
    CommandAvailability DeleteProfile, CommandAvailability AddConnection, CommandAvailability EditConnection,
    CommandAvailability DeleteConnection, CommandAvailability EditInspectedConnection, CommandAvailability AddRoot,
    CommandAvailability AddChild, CommandAvailability DeleteNode, CommandAvailability EditRouting,
    CommandAvailability Generate, CommandAvailability Check, CommandAvailability Connect, CommandAvailability Disconnect)
{
    internal static bool IsActive(SingBoxProcessInfo info) => info.ProcessId is not null ||
        info.State is SingBoxProcessState.Starting or SingBoxProcessState.Running or SingBoxProcessState.Stopping;

    internal static MainCommandState Evaluate(ConfigurationIndex index, IReadOnlyList<SingBoxProcessInfo> states,
        bool loaded, bool closing, VpnProfile? profile, VpnNode? node, VpnConnection? selectedConnection,
        VpnConnection? inspectedConnection, SingBoxRuntimeMode mode, bool hasTunPrivileges)
    {
        var active = new HashSet<string>(StringComparer.Ordinal);
        bool tunActive = false;
        foreach (var state in states)
        {
            if (!IsActive(state)) continue;
            active.Add(state.ProfileId);
            tunActive |= state.Mode == SingBoxRuntimeMode.Tun;
        }
        bool profileActive = profile is not null && active.Contains(profile.Id);
        string? edit = closing ? LocalizationService.Get("Hint_Closing") : !loaded ? LocalizationService.Get("Hint_NotLoaded") : null;
        string? profileEdit = edit ?? (profile is null ? LocalizationService.Get("Hint_SelectProfile") :
            profileActive ? LocalizationService.Get("Hint_StopProfileBeforeEdit") : null);
        var references = selectedConnection is null ? Array.Empty<VpnProfile>() : index.References(selectedConnection.Id);
        string? ConnectionEdit(VpnConnection? connection, IReadOnlyList<VpnProfile> refs) => edit ??
            (connection is null ? LocalizationService.Get("Hint_SelectConnection") :
             refs.Any(p => active.Contains(p.Id)) ? LocalizationService.Get("Hint_StopProfilesUsingConnection") : null);
        string? catalogEdit = ConnectionEdit(selectedConnection, references);
        string? inspectedEdit = ReferenceEquals(inspectedConnection, selectedConnection) ? catalogEdit :
            ConnectionEdit(inspectedConnection, inspectedConnection is null ? Array.Empty<VpnProfile>() : index.References(inspectedConnection.Id));
        string? deleteConnection = edit ?? (selectedConnection is null ? LocalizationService.Get("Hint_SelectCatalogConnection") :
            references.Count > 0 ? LocalizationService.Format("Hint_UsedByRemoveNodes", string.Join(", ", references.Select(p => p.Name))) : null);
        string? nodeEdit = profileEdit ?? (node is null ? LocalizationService.Get("Hint_SelectNode") : null);
        string? addRoot = profileEdit ?? (selectedConnection is null ? LocalizationService.Get("Hint_SelectCatalogToAdd") : null);
        string? addChild = nodeEdit ?? (selectedConnection is null ? LocalizationService.Get("Hint_SelectChildConnection") : null);
        string? generate = edit ?? (profile is null ? LocalizationService.Get("Hint_SelectProfile") :
            profile.RootNodes.Count == 0 ? LocalizationService.Get("Hint_AddConnectionFirst") : null);
        string? connect = generate ?? (profileActive ? LocalizationService.Get("Hint_ProfileAlreadyActive") :
            mode == SingBoxRuntimeMode.Tun && !hasTunPrivileges ? LocalizationService.Get("Hint_TunAdmin") :
            tunActive || (mode == SingBoxRuntimeMode.Tun && active.Count != 0) ? LocalizationService.Get("Hint_TunExclusive") : null);
        string? disconnect = closing ? LocalizationService.Get("Hint_Closing") : !profileActive ? LocalizationService.Get("Hint_SelectActiveProfile") : null;
        static CommandAvailability A(string description, string? blocked) => CommandAvailability.From(description, blocked);
        return new(
            A(LocalizationService.Get("Hint_Cmd_Settings"), edit ?? (active.Count > 0 ? LocalizationService.Get("Hint_StopAllBeforeSettings") : null)),
            A(LocalizationService.Get("Hint_Cmd_AddProfile"), edit),
            A(LocalizationService.Get("Hint_Cmd_RenameProfile"), profileEdit),
            A(LocalizationService.Get("Hint_Cmd_DeleteProfile"), profileEdit),
            A(LocalizationService.Get("Hint_Cmd_AddConnection"), edit),
            A(LocalizationService.Get("Hint_Cmd_EditConnection"), catalogEdit),
            A(LocalizationService.Get("Hint_Cmd_DeleteConnection"), deleteConnection),
            A(LocalizationService.Get("Hint_Cmd_EditInspected"), inspectedEdit),
            A(LocalizationService.Get("Hint_Cmd_AddRoot"), addRoot),
            A(LocalizationService.Get("Hint_Cmd_AddChild"), addChild),
            A(LocalizationService.Get("Hint_Cmd_DeleteNode"), nodeEdit),
            A(LocalizationService.Get("Hint_Cmd_EditRouting"), profileEdit),
            A(LocalizationService.Get("Hint_Cmd_Generate"), generate),
            A(LocalizationService.Get("Hint_Cmd_Check"), generate),
            A(mode == SingBoxRuntimeMode.Tun ? LocalizationService.Get("Hint_Cmd_ConnectTun") : LocalizationService.Get("Hint_Cmd_ConnectProxy"), connect),
            A(LocalizationService.Get("Hint_Cmd_Disconnect"), disconnect));
    }
}
