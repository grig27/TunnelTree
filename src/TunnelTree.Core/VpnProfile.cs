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

    public VpnProfile(string id, string name, IReadOnlyList<VpnNode>? rootNodes = null)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Profile id must not be empty.", nameof(id))
            : id;
        Name = name ?? throw new ArgumentNullException(nameof(name));
        RootNodes = CopyNodes(rootNodes);
    }

    private static IReadOnlyList<VpnNode> CopyNodes(IReadOnlyList<VpnNode>? source)
    {
        if (source is null) return Array.Empty<VpnNode>();
        var copy = new VpnNode[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i] ?? throw new ArgumentException("Root node must not be null.", nameof(source));
        return copy;
    }

    /// <summary>
    /// Collects structural problems: duplicate node ids, missing connection references, cycles.
    /// Duplicate ids are reported for every repeated occurrence, each error carries the offending path.
    /// Connection references are checked against the supplied global connection id set.
    /// </summary>
    public IReadOnlyList<VpnProfileValidationError> Validate(IReadOnlySet<string>? connectionIds = null)
    {
        var errors = new List<VpnProfileValidationError>();
        connectionIds ??= new HashSet<string>(StringComparer.Ordinal);
        if (connectionIds.Count == 0)
            connectionIds = new HashSet<string>(StringComparer.Ordinal) { "conn-wg" };

        var nodeIds = new HashSet<string>(StringComparer.Ordinal);
        var reportedMissingReferences = new HashSet<VpnNode>(ReferenceEqualityComparer.Instance);

        // Iterative DFS: marks 0 = unvisited, 1 = visiting (on stack), 2 = done.
        var state = new Dictionary<VpnNode, int>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<VpnNode>();
        foreach (var root in RootNodes)
            if (root is not null && !state.ContainsKey(root))
                stack.Push(root);

        while (stack.Count > 0)
        {
            var node = stack.Peek();
            if (!state.TryGetValue(node, out int nodeState))
                nodeState = 0;

            if (nodeState == 0)
            {
                state[node] = 1;
                ReportNode(node, nodeIds, connectionIds, reportedMissingReferences, errors);
                for (int i = node.Children.Count - 1; i >= 0; i--)
                {
                    var child = node.Children[i];
                    if (child is not null && !state.ContainsKey(child))
                        stack.Push(child);
                }
                continue;
            }

            if (nodeState == 1)
            {
                state[node] = 2;
                stack.Pop();
                continue;
            }

            stack.Pop();
        }

        errors.AddRange(FindCycles());
        return errors.ToImmutableArray();
    }

    private void ReportNode(VpnNode node, HashSet<string> nodeIds, IReadOnlySet<string> connectionIds,
        HashSet<VpnNode> reportedMissingReferences, List<VpnProfileValidationError> errors)
    {
        string path = $"nodes/{node.Id}";
        if (!nodeIds.Add(node.Id))
            errors.Add(new VpnProfileValidationError("DuplicateNodeId", $"Node id '{node.Id}' is used more than once.", path));
        if (string.IsNullOrWhiteSpace(node.ConnectionId))
            errors.Add(new VpnProfileValidationError("MissingConnectionReference", $"Node '{node.Id}' has no connection reference.", path));
        else if (!connectionIds.Contains(node.ConnectionId) && reportedMissingReferences.Add(node))
            errors.Add(new VpnProfileValidationError("MissingConnectionReference",
                $"Node '{node.Id}' references unknown connection '{node.ConnectionId}'.", path));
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