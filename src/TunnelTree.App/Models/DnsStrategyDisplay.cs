using System;
using TunnelTree.Core;

namespace TunnelTree.App.Models;

/// <summary>Profile editor labels for <see cref="DnsQueryStrategy"/>. Default is stored as absence.</summary>
internal static class DnsStrategyDisplay
{
    public const string Default = "Default";
    public const string PreferIpv4 = "Prefer IPv4 (prefer_ipv4)";
    public const string PreferIpv6 = "Prefer IPv6 (prefer_ipv6)";
    public const string Ipv4Only = "IPv4 only (ipv4_only)";
    public const string Ipv6Only = "IPv6 only (ipv6_only)";

    public static string FromStored(string? strategy) => strategy switch
    {
        DnsQueryStrategy.PreferIpv4 => PreferIpv4,
        DnsQueryStrategy.PreferIpv6 => PreferIpv6,
        DnsQueryStrategy.Ipv4Only => Ipv4Only,
        DnsQueryStrategy.Ipv6Only => Ipv6Only,
        _ => Default
    };

    public static bool TryToStored(string? display, out string? strategy)
    {
        strategy = display switch
        {
            Default => null,
            PreferIpv4 => DnsQueryStrategy.PreferIpv4,
            PreferIpv6 => DnsQueryStrategy.PreferIpv6,
            Ipv4Only => DnsQueryStrategy.Ipv4Only,
            Ipv6Only => DnsQueryStrategy.Ipv6Only,
            _ => null
        };
        return display is Default or PreferIpv4 or PreferIpv6 or Ipv4Only or Ipv6Only;
    }
}
