using System;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.App.Models;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R025Tests
{
    public static void Run(Action<bool, string> check)
    {
        var used = new VpnConnection("used", "Shared", "endpoints", new JsonObject { ["type"] = "wireguard", ["private_key"] = "synthetic" });
        var unused = new VpnConnection("unused", "Unused", "outbounds", null);
        var other = new VpnConnection("other", "Other", "outbounds", new JsonObject { ["type"] = "direct" });
        var child = new VpnNode("child", used.Id);
        var root = new VpnNode("root", used.Id, [child]);
        var profile = new VpnProfile("p1", "First", [root]);
        var shared = new VpnProfile("p2", "Second", [new VpnNode("second-root", used.Id)]);
        var separate = new VpnProfile("p3", "Independent", [new VpnNode("independent-root", other.Id)]);
        var empty = new VpnProfile("empty", "Empty");
        var index = new ConfigurationIndex(new TunnelTreeConfiguration(1, [used, unused, other], [profile, shared, separate, empty]));
        check(ReferenceEquals(index.Connections[used.Id], used) && index.References(used.Id).SequenceEqual(new[] { profile, shared }),
            "Catalog index deduplicates nested connection references by profile");
        check(index.References(unused.Id).Count == 0 && index.References("missing").Count == 0, "Unused and unknown connections have no references");
        var clone = used.Settings!;
        clone["type"] = "changed";
        check(used.Protocol == "wireguard" && unused.Protocol == "outbounds", "Scalar protocol lookup preserves defensive JSON isolation");
        MainCommandState State(VpnProfile? selected, VpnNode? node, VpnConnection? connection,
            SingBoxProcessInfo[]? states = null, VpnConnection? inspected = null, SingBoxRuntimeMode mode = SingBoxRuntimeMode.Proxy,
            bool admin = true, bool loaded = true, bool closing = false) =>
            MainCommandState.Evaluate(index, states ?? [], loaded, closing, selected, node, connection, inspected ?? connection, mode, admin);
        var none = State(null, null, null);
        check(none.AddProfile.Enabled && !none.Connect.Enabled && !none.DeleteConnection.Enabled && !none.AddRoot.Enabled,
            "No selection has appropriate command availability");
        var offline = State(profile, root, used);
        check(offline.EditConnection.Enabled && !offline.DeleteConnection.Enabled &&
            offline.DeleteConnection.Hint.Contains("First") && offline.DeleteConnection.Hint.Contains("Second"),
            "Referenced offline connection is editable but cannot be deleted; names are in hint");
        check(offline.AddChild.Enabled && offline.AddRoot.Enabled && offline.EditRouting.Enabled && offline.Connect.Enabled,
            "Offline profile supports tree editing and connection");
        check(State(profile, root, unused).DeleteConnection.Enabled, "Unused connection can be deleted");
        var running = new SingBoxProcessInfo(profile.Id, SingBoxProcessState.Running, 42, null, null, null);
        var active = State(profile, root, used, [running]);
        check(active.EditConnection.Enabled && active.EditInspectedConnection.Enabled && active.Settings.Enabled &&
            active.DeleteNode.Enabled && active.EditRouting.Enabled && active.AddRoot.Enabled &&
            !active.DeleteProfile.Enabled && !active.Connect.Enabled && active.Disconnect.Enabled,
            "Active profile allows desired edits but protects deletion and duplicate starts");
        var independent = State(separate, separate.RootNodes[0], unused, [running], other);
        check(independent.Connect.Enabled && independent.EditInspectedConnection.Enabled && independent.DeleteConnection.Enabled,
            "An independent proxy profile and unused catalog entries remain available");
        var sharedActive = State(shared, shared.RootNodes[0], unused, [running], used);
        check(sharedActive.EditConnection.Enabled && sharedActive.EditInspectedConnection.Enabled,
            "Catalog selection and inspected node have independent command states");
        check(!State(empty, null, unused).Connect.Enabled && !State(empty, null, unused).Generate.Enabled &&
            State(empty, null, unused).AddRoot.Enabled, "Empty profile allows a root but cannot start or generate");
        check(!State(separate, null, other, [running], mode: SingBoxRuntimeMode.Tun).Connect.Enabled &&
            !State(separate, null, other, mode: SingBoxRuntimeMode.Tun, admin: false).Connect.Enabled,
            "TUN exclusivity and privilege hint prevent unavailable starts");
        var tun = new SingBoxProcessInfo(profile.Id, SingBoxProcessState.Starting, null, null, null, null, SingBoxRuntimeMode.Tun);
        check(!State(separate, null, other, [tun]).Connect.Enabled, "Starting TUN blocks another proxy session");
        var retained = new SingBoxProcessInfo(profile.Id, SingBoxProcessState.Failed, 42, null, null, "retained process");
        check(State(shared, null, used, [retained]).EditConnection.Enabled && State(profile, root, used, [retained]).Disconnect.Enabled &&
            !State(profile, root, used, [retained]).DeleteProfile.Enabled,
            "Failed session with retained PID is still active");
        check(!State(profile, root, used, loaded: false).AddConnection.Enabled &&
            !State(profile, root, used, [running], closing: true).Disconnect.Enabled, "Unavailable configuration and closing are protected");
        check(offline == State(profile, child, used), "Moving between nodes with identical availability produces an equal snapshot");
        var renamed = new VpnProfile("p2", "Renamed", shared.RootNodes);
        var refreshed = new ConfigurationIndex(new TunnelTreeConfiguration(1, [used, unused, other], [profile, renamed]));
        check(refreshed.References(used.Id).Select(p => p.Name).SequenceEqual(new[] { "First", "Renamed" }),
            "Index rebuild replaces stale profile names");
    }
}
