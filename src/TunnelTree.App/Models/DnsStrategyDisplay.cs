using System;
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.Models;

/// <summary>Profile editor labels for <see cref="DnsQueryStrategy"/>. Default is stored as absence.</summary>
internal static class DnsStrategyDisplay
{
    public static string Default => LocalizationService.Get("Dns_Default");
    public static string PreferIpv4 => LocalizationService.Get("Dns_PreferIpv4");
    public static string PreferIpv6 => LocalizationService.Get("Dns_PreferIpv6");
    public static string Ipv4Only => LocalizationService.Get("Dns_Ipv4Only");
    public static string Ipv6Only => LocalizationService.Get("Dns_Ipv6Only");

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
        strategy = null;
        if (display is null) return false;
        if (display == Default || display == "Default") return true;
        if (display == PreferIpv4 || display.Contains("prefer_ipv4", StringComparison.Ordinal)) { strategy = DnsQueryStrategy.PreferIpv4; return true; }
        if (display == PreferIpv6 || display.Contains("prefer_ipv6", StringComparison.Ordinal)) { strategy = DnsQueryStrategy.PreferIpv6; return true; }
        if (display == Ipv4Only || display.Contains("ipv4_only", StringComparison.Ordinal)) { strategy = DnsQueryStrategy.Ipv4Only; return true; }
        if (display == Ipv6Only || display.Contains("ipv6_only", StringComparison.Ordinal)) { strategy = DnsQueryStrategy.Ipv6Only; return true; }
        return false;
    }
}
