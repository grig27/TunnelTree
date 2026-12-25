using System;
using System.Collections.Generic;
using System.Linq;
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
        string? edit = closing ? "TunnelTree is closing." : !loaded ? "Configuration has not been loaded safely." : null;
        string? profileEdit = edit ?? (profile is null ? "Select a profile in the tree." :
            profileActive ? "Stop the selected profile before editing it." : null);
        var references = selectedConnection is null ? Array.Empty<VpnProfile>() : index.References(selectedConnection.Id);
        string? ConnectionEdit(VpnConnection? connection, IReadOnlyList<VpnProfile> refs) => edit ??
            (connection is null ? "Select a connection in the catalog or tree." :
             refs.Any(p => active.Contains(p.Id)) ? "Stop all active profiles using this connection before editing it." : null);
        string? catalogEdit = ConnectionEdit(selectedConnection, references);
        string? inspectedEdit = ReferenceEquals(inspectedConnection, selectedConnection) ? catalogEdit :
            ConnectionEdit(inspectedConnection, inspectedConnection is null ? Array.Empty<VpnProfile>() : index.References(inspectedConnection.Id));
        string? deleteConnection = edit ?? (selectedConnection is null ? "Select a connection in the catalog." :
            references.Count > 0 ? "Used by: " + string.Join(", ", references.Select(p => p.Name)) + ". Remove the corresponding tree nodes first." : null);
        string? nodeEdit = profileEdit ?? (node is null ? "Select a connection node in the tree." : null);
        string? addRoot = profileEdit ?? (selectedConnection is null ? "Select the connection to add in the catalog." : null);
        string? addChild = nodeEdit ?? (selectedConnection is null ? "Select the child connection in the catalog." : null);
        string? generate = edit ?? (profile is null ? "Select a profile in the tree." :
            profile.RootNodes.Count == 0 ? "Add at least one connection to this profile." : null);
        string? connect = generate ?? (profileActive ? "This profile already has an active session." :
            mode == SingBoxRuntimeMode.Tun && !hasTunPrivileges ? "TUN requires administrator rights on Windows." :
            tunActive || (mode == SingBoxRuntimeMode.Tun && active.Count != 0) ? "TUN is exclusive; stop all other sessions first." : null);
        string? disconnect = closing ? "TunnelTree is closing." : !profileActive ? "Select a profile with an active session." : null;
        static CommandAvailability A(string description, string? blocked) => CommandAvailability.From(description, blocked);
        return new(
            A("Change application, engine, proxy and TUN settings.", edit ?? (active.Count > 0 ? "Stop all profiles before changing settings." : null)),
            A("Create an empty VPN profile.", edit),
            A("Rename the selected profile.", profileEdit),
            A("Delete the selected profile and its tree; catalog connections remain.", profileEdit),
            A("Create reusable connection settings in the catalog.", edit),
            A("Edit the selected catalog connection. Changes affect all profiles using it.", catalogEdit),
            A("Permanently remove this unused connection from the catalog.", deleteConnection),
            A("Edit the connection displayed in Node settings.", inspectedEdit),
            A("Add the selected catalog connection as an independent root of the profile.", addRoot),
            A("Add the selected catalog connection through the selected parent node.", addChild),
            A("Remove the selected branch and its children; catalog settings remain. Remove routing references first.", nodeEdit),
            A("Configure routing groups, rules, priorities and default exit.", profileEdit),
            A("Generate a masked sing-box configuration without starting a tunnel.", generate),
            A("Validate the generated configuration with sing-box check.", generate),
            A(mode == SingBoxRuntimeMode.Tun ? "Start an exclusive system TUN session (changes routes and DNS)." : "Start this profile with a loopback proxy.", connect),
            A("Stop the selected profile's owned sing-box session.", disconnect));
    }
}
