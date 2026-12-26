using System;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace TunnelTree.Core;

/// <summary>
/// Named profile: a forest of <see cref="VpnNode"/> instances that reference connections from a global catalog by id.
/// One root node is a single VPN; several roots are independent branches.
/// </summary>
public sealed class VpnProfile
{
    public string Id { get; }
    public string Name { get; }
    public IReadOnlyList<VpnNode> RootNodes { get; }
    public VpnRoutingPlan? Routing { get; }
    /// <summary>Null is Default: do not emit <c>dns.strategy</c>. Otherwise a sing-box DomainStrategy value.</summary>
    public string? DnsStrategy { get; }
    public const string SplitDns = "split";
    /// <summary>Null uses application DNS; split follows domain routing rules; node:ID uses that WireGuard node's DNS.</summary>
    public string? DnsSource { get; }

    public VpnProfile(string id, string name, IReadOnlyList<VpnNode>? rootNodes = null, VpnRoutingPlan? routing = null, string? dnsStrategy = null, string? dnsSource = null)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Profile id must not be empty.", nameof(id))
            : id;
        Name = name ?? throw new ArgumentNullException(nameof(name));
        RootNodes = CopyNodes(rootNodes);
        Routing = routing;
        DnsStrategy = DnsQueryStrategy.Normalize(dnsStrategy);
        if (dnsSource is not null && dnsSource != SplitDns &&
            (!dnsSource.StartsWith(VpnRoutingPlan.NodePrefix, StringComparison.Ordinal) || dnsSource.Length <= VpnRoutingPlan.NodePrefix.Length))
            throw new ArgumentException("Invalid DNS source.", nameof(dnsSource));
        DnsSource = dnsSource;
    }

    public VpnProfile WithName(string name) => new(Id, name, RootNodes, Routing, DnsStrategy, DnsSource);
    public VpnProfile WithRootNodes(IReadOnlyList<VpnNode> rootNodes) => new(Id, Name, rootNodes, Routing, DnsStrategy, DnsSource is { } source && source.StartsWith(VpnRoutingPlan.NodePrefix, StringComparison.Ordinal) &&
        !ContainsNode(rootNodes, source[VpnRoutingPlan.NodePrefix.Length..]) ? null : DnsSource);
    public VpnProfile WithRouting(VpnRoutingPlan? routing) => new(Id, Name, RootNodes, routing, DnsStrategy, DnsSource);
    public VpnProfile WithDnsStrategy(string? dnsStrategy) => new(Id, Name, RootNodes, Routing, dnsStrategy, DnsSource);
    public VpnProfile WithDnsSource(string? source) => new(Id, Name, RootNodes, Routing, DnsStrategy, source);

    private static bool ContainsNode(IEnumerable<VpnNode> nodes, string id)
    {
        var stack = new Stack<VpnNode>(nodes);
        var visited = new HashSet<VpnNode>(ReferenceEqualityComparer.Instance);
        while (stack.TryPop(out var node))
        {
            if (!visited.Add(node)) continue;
            if (node.Id == id) return true;
            foreach (var child in node.Children) stack.Push(child);
        }
        return false;
    }

    private static IReadOnlyList<VpnNode> CopyNodes(IReadOnlyList<VpnNode>? source)
    {
        if (source is null) return Array.Empty<VpnNode>();
        var copy = new VpnNode[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i] ?? throw new ArgumentException("Root node must not be null.", nameof(source));
        return Array.AsReadOnly(copy);
    }

    /// <summary>
    /// Collects structural problems: duplicate node ids, missing connection references, cycles.
    /// Duplicate ids are reported for every repeated occurrence, each error carries the offending path.
    /// When a catalog is supplied, all references are resolved against it (including an empty catalog).
    /// A null catalog validates structure only.
    /// </summary>
    public IReadOnlyList<VpnProfileValidationError> Validate(IReadOnlySet<string>? connectionIds = null)
    {
        var errors = new List<VpnProfileValidationError>();
        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<VpnNode>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<VpnNode>(RootNodes);
        while (stack.TryPop(out var node))
        {
            if (!nodeIds.Add(node.Id))
                errors.Add(new("DuplicateNodeId", $"Node id '{node.Id}' is used more than once.", $"nodes/{node.Id}"));
            if (string.IsNullOrWhiteSpace(node.ConnectionId) ||
                (connectionIds is not null && !connectionIds.Contains(node.ConnectionId)))
                errors.Add(new("MissingConnectionReference", $"Node '{node.Id}' has no valid connection reference.", $"nodes/{node.Id}"));
            if (!visited.Add(node)) continue;
            foreach (var child in node.Children) stack.Push(child);
        }

        if (DnsSource is { } source && source.StartsWith(VpnRoutingPlan.NodePrefix, StringComparison.Ordinal) &&
            !nodeIds.Contains(source[VpnRoutingPlan.NodePrefix.Length..]))
            errors.Add(new("InvalidDnsSource", "DNS source refers to a missing profile node.", "dnsSource"));
        errors.AddRange(FindCycles());
        if (Routing is not null) errors.AddRange(Routing.Validate(nodeIds));
        return errors.ToImmutableArray();
    }

    /// <summary>
    /// Cycle detection over node ids (works for trees rebuilt from JSON where the same logical node is
    /// a different instance). Self-references and repeated ids are handled conservatively.
    /// </summary>
    private IReadOnlyList<VpnProfileValidationError> FindCycles()
    {
        var errors = new List<VpnProfileValidationError>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var finished = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<(VpnNode Node, int ChildIndex)>();

        foreach (var root in RootNodes)
            if (root is not null)
                stack.Push((root, 0));

        while (stack.Count > 0)
        {
            var (node, index) = stack.Peek();
            string id = node.Id;

            if (index == 0)
            {
                if (finished.Contains(id))
                {
                    stack.Pop();
                    continue;
                }
                if (!visiting.Add(id))
                {
                    errors.Add(new VpnProfileValidationError("Cycle", $"Tree contains a cycle at node '{id}'.", $"nodes/{id}"));
                    stack.Pop();
                    continue;
                }
            }

            if (index < node.Children.Count)
            {
                var child = node.Children[index];
                stack.Pop();
                stack.Push((node, index + 1));
                if (child is not null)
                    stack.Push((child, 0));
                continue;
            }

            visiting.Remove(id);
            finished.Add(id);
            stack.Pop();
        }

        return errors;
    }
}
