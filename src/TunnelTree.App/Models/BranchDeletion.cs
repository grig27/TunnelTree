using System;
using System.Collections.Generic;
using System.Linq;
using TunnelTree.Core;

namespace TunnelTree.App.Models;

/// <summary>A detached deletion plan. Routing references use node instances, not catalog IDs.
/// The caller must explicitly resolve affected exits before saving the changed profile.</summary>
internal sealed class BranchDeletion
{
    private readonly VpnProfile _profile;
    private readonly HashSet<string> _removedTargets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _remainingTargets = new(StringComparer.Ordinal) { VpnRoutingPlan.Direct };
    public IReadOnlyList<VpnNode> RemainingRoots { get; }
    public string? ParentId { get; private set; }
    public int AffectedRuleCount { get; }
    public bool AffectsFinal { get; }
    public bool RequiresRoutingDecision => AffectedRuleCount != 0 || AffectsFinal;

    public BranchDeletion(VpnProfile profile, string nodeId)
    {
        _profile = profile;
        void CollectRemoved(VpnNode node)
        {
            _removedTargets.Add(VpnRoutingPlan.NodeTarget(node.Id));
            foreach (var child in node.Children) CollectRemoved(child);
        }
        IReadOnlyList<VpnNode> Prune(IEnumerable<VpnNode> nodes, string? parentId)
        {
            var result = new List<VpnNode>();
            foreach (var node in nodes)
            {
                if (node.Id == nodeId)
                {
                    ParentId = parentId;
                    CollectRemoved(node);
                    continue;
                }
                _remainingTargets.Add(VpnRoutingPlan.NodeTarget(node.Id));
                result.Add(new VpnNode(node.Id, node.ConnectionId, Prune(node.Children, node.Id)));
            }
            return result;
        }
        RemainingRoots = Prune(profile.RootNodes, null);
        if (_removedTargets.Count == 0) throw new ArgumentException("Node not found.", nameof(nodeId));
        if (profile.Routing is { } routing)
        {
            AffectedRuleCount = routing.Groups.Sum(g => g.Rules.Count(r => _removedTargets.Contains(r.Target)));
            AffectsFinal = _removedTargets.Contains(routing.FinalTarget);
        }
    }

    public VpnProfile Apply(bool removeAffectedRules, string? replacementTarget)
    {
        bool needsReplacement = AffectsFinal || (AffectedRuleCount != 0 && !removeAffectedRules);
        if (needsReplacement && (replacementTarget is null || !_remainingTargets.Contains(replacementTarget)))
            throw new ArgumentException("Choose a remaining exit.", nameof(replacementTarget));

        var result = _profile.WithRootNodes(RemainingRoots);
        if (!RequiresRoutingDecision || _profile.Routing is not { } routing) return result;
        var groups = routing.Groups.Select(g => new VpnRouteGroup(g.Name, g.Priority, g.Enabled,
            g.Rules.Where(r => !removeAffectedRules || !_removedTargets.Contains(r.Target))
                .Select(r => _removedTargets.Contains(r.Target) ? r with { Target = replacementTarget! } : r).ToArray())).ToArray();
        return result.WithRouting(new VpnRoutingPlan(AffectsFinal ? replacementTarget! : routing.FinalTarget, groups));
    }
}
