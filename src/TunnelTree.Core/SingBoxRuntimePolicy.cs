using System;
using System.Net;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>First-stage runtime: loopback proxy only, no privileged or system network changes.</summary>
public static class SingBoxRuntimePolicy
{
    public static SingBoxBaseSettings CreateLoopbackOnlySettings(SingBoxBaseSettings? source = null, int? port = null)
    {
        var requested = source?.LocalProxy;
        var listenAddress = IsLoopbackListenAddress(requested?.ListenAddress) ? requested!.ListenAddress : "127.0.0.1";
        var listenPort = port ?? requested?.ListenPort ?? 2080;
        if (listenPort is < 1 or > 65535) throw new InvalidOperationException("Invalid local proxy port.");
        var logging = source?.Logging ?? new LoggingSettings(true, "info", true);
        // Keep logs on stdout/stderr for diagnosis; never use arbitrary raw config or log output paths.
        return new SingBoxBaseSettings(
            logging: new LoggingSettings(logging.Enabled, logging.Level ?? "info", logging.Timestamp),
            localProxy: new LocalProxySettings(true, requested?.Type ?? LocalProxyType.Mixed, listenAddress, listenPort),
            systemProxy: new SystemProxySettings(false), tun: new TunSettings(false));
    }

    public static bool IsLoopbackListenAddress(string? listenAddress) =>
        IPAddress.TryParse(listenAddress, out var address) && IPAddress.IsLoopback(address);

    public static void ValidateRuntimeConfig(JsonObject config)
    {
        foreach (var pair in config)
            if (pair.Key is not ("log" or "inbounds" or "outbounds" or "endpoints" or "route"))
                throw new InvalidOperationException("Unsupported runtime section: " + pair.Key);
        if (config["inbounds"] is not JsonArray inbounds || inbounds.Count == 0)
            throw new InvalidOperationException("At least one loopback inbound is required.");
        foreach (var item in inbounds)
        {
            if (item is not JsonObject inbound ||
                inbound["type"]?.GetValue<string>() is not ("mixed" or "http" or "socks") ||
                !IsLoopbackListenAddress(inbound["listen"]?.GetValue<string>()) ||
                inbound["set_system_proxy"]?.GetValue<bool>() == true ||
                inbound["listen_port"]?.GetValue<int>() is not (>= 1 and <= 65535))
                throw new InvalidOperationException("Only local loopback proxy inbounds are permitted.");
        }
        foreach (string section in new[] { "endpoints", "outbounds" })
            if (config[section] is JsonArray nodes)
                foreach (var item in nodes)
                {
                    if (item is not JsonObject node) throw new InvalidOperationException("Invalid connection object.");
                    if (node["system"]?.GetValue<bool>() == true ||
                        node["type"]?.GetValue<string>()?.EndsWith("-server", StringComparison.Ordinal) == true)
                        throw new InvalidOperationException("System-mode and server VPN endpoints are not permitted in loopback mode.");
                }
        if (config["route"] is JsonObject route)
            foreach (var pair in route)
                if (pair.Key != "final") throw new InvalidOperationException("Only an explicit final route is allowed in loopback mode.");
        if (config["log"] is JsonObject log && log["output"] is not null)
            throw new InvalidOperationException("Runtime logging must use stdout/stderr.");
    }
}
