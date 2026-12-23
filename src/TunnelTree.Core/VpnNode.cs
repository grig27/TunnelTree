using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>
/// One connection instance inside a profile tree. Owns a unique node id and references a
/// <see cref="VpnConnection"/> by its id (<see cref="ConnectionId"/>); children form the cascade.
/// </summary>
public sealed class VpnNode
{
    public string Id { get; }
    public string? ConnectionId { get; }
    public IReadOnlyList<VpnNode> Children { get; }

    public VpnNode(string id, string? connectionId, IReadOnlyList<VpnNode>? children = null)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Node id must not be empty.", nameof(id))
            : id;
        ConnectionId = connectionId;
        Children = children is null ? Array.Empty<VpnNode>() : Array.AsReadOnly(Copy(children));
    }

    private static VpnNode[] Copy(IReadOnlyList<VpnNode> source)
    {
        var copy = new VpnNode[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i] ?? throw new ArgumentException("Child node must not be null.", nameof(source));
        return copy;
    }

    public JsonObject WriteJson()
    {
        var json = new JsonObject
        {
            ["id"] = Id
        };
        if (ConnectionId is not null)
            json["connectionId"] = ConnectionId;
        var children = new JsonArray();
        foreach (var child in Children)
            children.Add(child.WriteJson());
        json["children"] = children;
        return json;
    }
}
