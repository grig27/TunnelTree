using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Immutable configuration captured for one process, independent of later catalog edits.</summary>
public sealed class RunningConfiguration
{
    private readonly JsonObject _config;
    public VpnProfile Profile { get; }
    public IReadOnlyDictionary<string, VpnConnection> Catalog { get; }
    public IReadOnlyDictionary<string, string> Tags { get; }
    public string EnginePath { get; }
    public SingBoxRuntimeMode Mode { get; }
    public int Port { get; }
    public int ConfiguredPort { get; }
    public string ListenAddress { get; }
    public string ProxyType { get; }
    public string? TunInterface { get; }
    public string RedactedPreview { get; }

    public RunningConfiguration(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog,
        string enginePath, SingBoxRuntimeMode mode, int port, int configuredPort, JsonObject config)
    {
        Profile = profile;
        Catalog = new System.Collections.ObjectModel.ReadOnlyDictionary<string, VpnConnection>(
            catalog.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
        Tags = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
            SingBoxConnections.MapTags(profile, Catalog).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
        EnginePath = enginePath;
        Mode = mode;
        Port = port;
        ConfiguredPort = configuredPort;
        _config = (JsonObject)config.DeepClone();
        var inbounds = _config["inbounds"]!.AsArray().OfType<JsonObject>();
        var proxy = inbounds.First(i => i["type"]?.ToString() != "tun");
        ListenAddress = proxy["listen"]!.GetValue<string>();
        ProxyType = proxy["type"]!.GetValue<string>();
        TunInterface = inbounds.FirstOrDefault(i => i["type"]?.ToString() == "tun")?["interface_name"]?.ToString();
        RedactedPreview = SingBoxDiagnostics.Redact(_config)!.ToJsonString(TunnelTreeJson.Indented);
    }

    public string CreateRuntimeJson() => _config.ToJsonString(TunnelTreeJson.Compact);

    public bool Matches(string? enginePath, int configuredPort, JsonObject config) =>
        string.Equals(EnginePath, enginePath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
        ConfiguredPort == configuredPort && JsonNode.DeepEquals(_config, config);
}
