using System;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Reusable VPN connection settings: identity, schema section and protocol-specific settings as JSON.</summary>
public sealed class VpnConnection
{
    public string Id { get; }
    public string Name { get; }
    public string Section { get; }
    public JsonObject? Settings { get; }

    public VpnConnection(string id, string name, string section, JsonObject? settings)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Connection id must not be empty.", nameof(id))
            : id;
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Section = string.IsNullOrWhiteSpace(section)
            ? throw new ArgumentException("Connection schema section must not be empty.", nameof(section))
            : section;
        Settings = settings is null ? null : (settings.DeepClone() as JsonObject);
    }

    public JsonObject WriteJson()
    {
        var json = new JsonObject
        {
            ["id"] = Id,
            ["name"] = Name,
            ["section"] = Section
        };
        if (Settings is not null)
            json["settings"] = Settings.DeepClone();
        return json;
    }
}