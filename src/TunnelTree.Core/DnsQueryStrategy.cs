using System;

namespace TunnelTree.Core;

/// <summary>
/// Optional profile DNS address-family strategy. Null means Default: omit <c>dns.strategy</c>
/// and keep the sing-box kernel default. Values match sing-box 1.15.0-beta.4 DomainStrategy.
/// </summary>
public static class DnsQueryStrategy
{
    public const string PreferIpv4 = "prefer_ipv4";
    public const string PreferIpv6 = "prefer_ipv6";
    public const string Ipv4Only = "ipv4_only";
    public const string Ipv6Only = "ipv6_only";

    public static bool IsSupported(string? value) =>
        value is PreferIpv4 or PreferIpv6 or Ipv4Only or Ipv6Only;

    /// <summary>Null, empty or "default" become null. Unsupported values throw.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Equals("default", StringComparison.OrdinalIgnoreCase))
            return null;
        if (IsSupported(value)) return value;
        throw new ArgumentException("Unsupported DNS strategy '" + value + "'.", nameof(value));
    }
}
