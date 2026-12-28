using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace TunnelTree.Core;

/// <summary>DNS addresses of the current underlay, not the DNS installed by our TUN.</summary>
public sealed record SystemDnsSnapshot(string InterfaceName, IReadOnlyList<string> Servers)
{
    public string? Primary => Servers.FirstOrDefault();
    public static SystemDnsSnapshot Empty { get; } = new("", Array.Empty<string>());

    public static SystemDnsSnapshot Capture(IEnumerable<string> excludedInterfaces, string? previousInterface = null)
    {
        var excluded = new HashSet<string>(excludedInterfaces, StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(string Name, int Index, bool Gateway, string[] Servers)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel ||
                    excluded.Contains(nic.Name) || excluded.Contains(nic.Id)) continue;
                try
                {
                    var properties = nic.GetIPProperties();
                    var servers = properties.DnsAddresses.Where(ip => SingBoxRuntimePolicy.IsDnsAddress(ip.ToString()))
                        .Select(ip => ip.ToString()).Distinct(StringComparer.Ordinal).ToArray();
                    if (servers.Length == 0) continue;
                    int index = nic.Supports(NetworkInterfaceComponent.IPv4)
                        ? properties.GetIPv4Properties()?.Index ?? int.MaxValue : int.MaxValue;
                    bool gateway = properties.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any));
                    candidates.Add((nic.Name, index, gateway, servers));
                }
                catch (NetworkInformationException) { }
                catch (NotSupportedException) { }
                catch (System.Net.Sockets.SocketException) { }
            }
        }
        catch (NetworkInformationException) { return Empty; }
        catch (NotSupportedException) { return Empty; }

        int best = -1;
        // GetBestInterface only looks up the route; it sends no traffic.
        if (OperatingSystem.IsWindows() && GetBestInterface(0x01010101, out uint indexResult) == 0)
            best = (int)indexResult;
        // Once TUN is active, Windows' best interface can be TUN itself.
        // Prefer a gateway-bearing underlay, retaining the previous one if still available.
        var chosen = candidates.Where(c => c.Index == best || c.Gateway)
            .OrderByDescending(c => c.Index == best)
            .ThenByDescending(c => c.Name == previousInterface)
            .ThenBy(c => c.Index).ThenBy(c => c.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        return chosen.Servers is null ? Empty : new(chosen.Name, Array.AsReadOnly(chosen.Servers));
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetBestInterface(uint destination, out uint bestInterfaceIndex);
}
