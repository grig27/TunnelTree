using System;
using System.Collections.Generic;
using System.Linq;
using TunnelTree.Core;

namespace TunnelTree.App.Models;

/// <summary>Move an existing instance (including descendants) without changing IDs or routing references.</summary>
internal sealed class BranchMove
{
    private readonly VpnProfile _profile;
    private readonly VpnNode _branch;
    private readonly IReadOnlyList<VpnNode> _remaining;
    private readonly HashSet<string> _descendants = new(StringComparer.Ordinal);
    public string? OriginalParentId { get; private set; }

    public BranchMove(VpnProfile profile, string nodeId)
    {
        _profile = profile;
        VpnNode? branch = null;
        IReadOnlyList<VpnNode> Remove(IEnumerable<VpnNode> nodes, string? parentId)
        {
            var result = new List<VpnNode>();
            foreach (var node in nodes)
            {
                if (node.Id == nodeId)
                {
                    branch = node;
                    OriginalParentId = parentId;
                }
                else result.Add(new VpnNode(node.Id, node.ConnectionId, Remove(node.Children, node.Id)));
            }
            return result;
        }
        _remaining = Remove(profile.RootNodes, null);
        _branch = branch ?? throw new ArgumentException("Node not found.", nameof(nodeId));
        void Collect(VpnNode node)
        {
            _descendants.Add(node.Id);
            foreach (var child in node.Children) Collect(child);
        }
        Collect(_branch);
    }

    public bool ExcludesParent(string? parentId) => parentId is not null && _descendants.Contains(parentId);

    public VpnProfile Apply(string? newParentId)
    {
        if (ExcludesParent(newParentId)) throw new ArgumentException("Cannot move a branch into its own subtree.", nameof(newParentId));
        if (newParentId == OriginalParentId) return _profile;
        if (newParentId is null) return _profile.WithRootNodes(_remaining.Append(_branch).ToArray());
        bool found = false;
        IReadOnlyList<VpnNode> Attach(IEnumerable<VpnNode> nodes) => nodes.Select(node =>
        {
            if (node.Id != newParentId) return new VpnNode(node.Id, node.ConnectionId, Attach(node.Children));
            found = true;
            return new VpnNode(node.Id, node.ConnectionId, node.Children.Append(_branch).ToArray());
        }).ToArray();
        var roots = Attach(_remaining);
        if (!found) throw new ArgumentException("New parent not found.", nameof(newParentId));
        return _profile.WithRootNodes(roots);
    }
}
