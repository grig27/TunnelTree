using System;
using System.Net;

namespace TunnelTree.Core;

/// <summary>
/// First-stage runtime policy: local proxy on loopback only.
/// TUN, system proxy, DNS hijacking and route changes stay disabled.
/// </summary>
public static class SingBoxRuntimePolicy
{
    public static SingBoxBaseSettings CreateLoopbackOnlySettings(SingBoxBaseSettings? source = null)
    {
        var requested = source?.LocalProxy;
        var listenAddress = requested?.ListenAddress;
        if (string.IsNullOrWhiteSpace(listenAddress) ||
            !IPAddress.TryParse(listenAddress, out var address) ||
            !IPAddress.IsLoopback(address))
        {
            listenAddress = "127.0.0.1";
        }

        var port = requested?.ListenPort ?? 2080;
        if (port < 1 || port > 65535)
            port = 2080;

        var type = requested?.Type ?? LocalProxyType.Mixed;
        var logging = source?.Logging ?? new LoggingSettings(enabled: true, level: "info", timestamp: true);

        return new SingBoxBaseSettings(
            logging: logging.Enabled ? logging : new LoggingSettings(enabled: true, level: logging.Level ?? "info", timestamp: true),
            localProxy: new LocalProxySettings(enabled: true, type: type, listenAddress: listenAddress, listenPort: port),
            systemProxy: new SystemProxySettings(enabled: false),
            tun: new TunSettings(enabled: false));
    }

    public static bool IsLoopbackListenAddress(string? listenAddress)
    {
        return !string.IsNullOrWhiteSpace(listenAddress) &&
               IPAddress.TryParse(listenAddress, out var address) &&
               IPAddress.IsLoopback(address);
    }
}
