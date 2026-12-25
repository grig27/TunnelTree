using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

public enum SingBoxRuntimeMode { Proxy, Tun }

/// <summary>Explicit runtime modes. TUN owns system routes; proxy mode never does.</summary>
public static class SingBoxRuntimePolicy
{
    internal const string TunTag = "tt-tun";
    internal const string RemoteDnsTag = "tt-dns-tunnel";
    internal const string BootstrapDnsTag = "tt-dns-bootstrap";
    // A UDP DNS server and a direct outbound share these socket dialer options in 1.15.
    // Domain resolution options are unnecessary here: the DNS destination must be an IP.
    private static readonly string[] DirectDnsDialerFields =
    [
        "bind_interface", "inet4_bind_address", "inet6_bind_address", "bind_address_no_port",
        "protect_path", "routing_mark", "reuse_addr", "netns", "connect_timeout", "tcp_fast_open",
        "tcp_multi_path", "disable_tcp_keep_alive", "tcp_keep_alive", "tcp_keep_alive_interval",
        "udp_fragment", "network_strategy", "network_type", "fallback_network_type", "fallback_delay"
    ];

    public static TunSettings DefaultTunSettings => new(false, "TunnelTree", new[] { "172.19.0.1/30", "fdfe:dcba:9876::1/126" }, 1500, true, true);

    public static SingBoxBaseSettings CreateLoopbackOnlySettings(SingBoxBaseSettings? source = null, int? port = null)
    {
        var requested = source?.LocalProxy;
        var listenAddress = IsLoopbackListenAddress(requested?.ListenAddress) ? requested!.ListenAddress : "127.0.0.1";
        var listenPort = port ?? requested?.ListenPort ?? 2080;
        if (listenPort is < 1 or > 65535) throw new InvalidOperationException("Invalid local proxy port.");
        var logging = source?.Logging ?? new LoggingSettings(true, "info", true);
        return new SingBoxBaseSettings(
            logging: new LoggingSettings(logging.Enabled, logging.Level ?? "info", logging.Timestamp),
            localProxy: new LocalProxySettings(true, requested?.Type ?? LocalProxyType.Mixed, listenAddress, listenPort),
            systemProxy: new SystemProxySettings(false), tun: new TunSettings(false));
    }

    /// <summary>Preview without a profile (no final tag or remote DNS detour yet).</summary>
    public static SingBoxBaseSettings CreateTunSettings(SingBoxBaseSettings? source = null, int? port = null)
    {
        var loopback = CreateLoopbackOnlySettings(source, port);
        var tun = source?.Tun ?? DefaultTunSettings;
        var name = string.IsNullOrWhiteSpace(tun.InterfaceName) ? DefaultTunSettings.InterfaceName : tun.InterfaceName;
        var addresses = tun.Address.Count == 0 ? DefaultTunSettings.Address : tun.Address;
        if (!IsDnsAddress(tun.DnsServer) || !IsDnsAddress(tun.BootstrapDnsServer))
            throw new InvalidOperationException("TUN DNS and bootstrap DNS must be non-loopback unicast IP addresses.");
        return new SingBoxBaseSettings(loopback.Logging, loopback.LocalProxy, loopback.SystemProxy,
            new TunSettings(true, name, addresses, tun.Mtu ?? 1500, true, tun.Address.Count == 0 ? true : tun.StrictRoute, tun.DnsServer, tun.BootstrapDnsServer));
    }

    public static JsonObject BuildRuntime(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog,
        SingBoxBaseSettings source, int port, SingBoxRuntimeMode mode)
    {
        var settings = mode == SingBoxRuntimeMode.Tun ? CreateTunSettings(source, port) : CreateLoopbackOnlySettings(source, port);
        var config = SingBoxConfigBuilder.Build(profile, catalog, settings);
        if (mode == SingBoxRuntimeMode.Tun)
        {
            var tun = ((JsonArray)config["inbounds"]!).OfType<JsonObject>().Single(i => i["type"]?.ToString() == "tun");
            tun["tag"] = TunTag;
            // Pinned sing-box 1.15: native TUN DNS and interception; do not generate deprecated stack fields.
            tun["dns_mode"] = "hijack";
            var route = config["route"]!.AsObject();
            var final = route["final"]!.GetValue<string>();
            route["auto_detect_interface"] = true;
            route["default_domain_resolver"] = BootstrapDnsTag;
            var userRules = route["rules"] as JsonArray ?? new JsonArray();
            var rules = new JsonArray(new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" });
            bool domainRules = userRules.OfType<JsonObject>().Any(r => r.ContainsKey("domain") || r.ContainsKey("domain_suffix"));
            if (domainRules) rules.Add(new JsonObject { ["action"] = "sniff" });
            foreach (var rule in userRules) rules.Add(rule?.DeepClone());
            route["rules"] = rules;
            config["dns"] = new JsonObject
            {
                ["servers"] = new JsonArray(
                    CreateDnsServer(BootstrapDnsTag, settings.Tun!.BootstrapDnsServer),
                    CreateFinalDnsServer(config, final, settings.Tun.DnsServer)),
                ["final"] = RemoteDnsTag
            };
            if (profile.DnsStrategy is string strategy)
                config["dns"]!["strategy"] = strategy;
            if (domainRules) config["dns"]!["reverse_mapping"] = true;
        }
        ValidateRuntimeConfig(config, mode);
        return config;
    }

    public static bool IsLoopbackListenAddress(string? listenAddress) =>
        IPAddress.TryParse(listenAddress, out var address) && IPAddress.IsLoopback(address);

    private static bool IsDnsAddress(string? value) =>
        IPAddress.TryParse(value, out var ip) && !IPAddress.IsLoopback(ip) &&
        !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !ip.Equals(IPAddress.Broadcast) &&
        !ip.IsIPv6Multicast && !(ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.GetAddressBytes()[0] >= 224);

    public static bool HasTunPrivileges()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static void ValidateRuntimeConfig(JsonObject config, SingBoxRuntimeMode mode = SingBoxRuntimeMode.Proxy)
    {
        bool tunMode = mode == SingBoxRuntimeMode.Tun;
        foreach (var pair in config)
            if (pair.Key is not ("log" or "inbounds" or "outbounds" or "endpoints" or "route") &&
                !(tunMode && pair.Key == "dns"))
                throw new InvalidOperationException("Unsupported runtime section: " + pair.Key);
        if (config["inbounds"] is not JsonArray inbounds || inbounds.Count == 0)
            throw new InvalidOperationException("At least one loopback inbound is required.");
        int proxyCount = 0, tunCount = 0;
        foreach (var item in inbounds)
        {
            if (item is not JsonObject inbound) throw new InvalidOperationException("Invalid inbound.");
            if (tunMode && inbound["type"]?.ToString() == "tun")
            {
                tunCount++;
                if (inbound.Any(p => p.Key is not ("type" or "tag" or "interface_name" or "address" or "mtu" or "auto_route" or "strict_route" or "dns_mode")) ||
                    inbound["tag"]?.ToString() != TunTag || inbound["auto_route"]?.GetValue<bool>() != true ||
                    inbound["dns_mode"]?.ToString() != "hijack" || string.IsNullOrWhiteSpace(inbound["interface_name"]?.ToString()) ||
                    inbound["address"] is not JsonArray { Count: > 0 })
                    throw new InvalidOperationException("Only managed TUN inbound configuration is permitted.");
                continue;
            }
            if (inbound["type"]?.GetValue<string>() is not ("mixed" or "http" or "socks") ||
                !IsLoopbackListenAddress(inbound["listen"]?.GetValue<string>()) ||
                inbound["set_system_proxy"]?.GetValue<bool>() == true ||
                inbound["listen_port"]?.GetValue<int>() is not (>= 1 and <= 65535))
                throw new InvalidOperationException("Only local loopback proxy inbounds are permitted in proxy mode.");
            proxyCount++;
        }
        if (proxyCount == 0 || tunCount != (tunMode ? 1 : 0)) throw new InvalidOperationException("Invalid inbound count for selected mode.");
        foreach (string section in new[] { "endpoints", "outbounds" })
            if (config[section] is JsonArray nodes)
                foreach (var item in nodes)
                {
                    if (item is not JsonObject node) throw new InvalidOperationException("Invalid connection object.");
                    if (node["system"]?.GetValue<bool>() == true ||
                        node["type"]?.GetValue<string>()?.EndsWith("-server", StringComparison.Ordinal) == true)
                        throw new InvalidOperationException("System-mode and server VPN endpoints are not permitted.");
                }
        if (config["route"] is JsonObject route)
        {
            if (!tunMode && route.Any(pair => pair.Key is not ("final" or "rules")))
                throw new InvalidOperationException("Only managed routing is allowed in proxy mode.");
            var tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (string section in new[] { "endpoints", "outbounds" })
                if (config[section] is JsonArray entries)
                    foreach (var node in entries.OfType<JsonObject>())
                        if (node["tag"] is JsonValue value && value.TryGetValue<string>(out string? tag) && !string.IsNullOrEmpty(tag))
                            if (!tags.Add(tag)) throw new InvalidOperationException("Duplicate runtime tag.");
            if (route["final"] is JsonValue finalValue &&
                (!finalValue.TryGetValue<string>(out var finalTag) || !tags.Contains(finalTag)))
                throw new InvalidOperationException("Unknown final route tag.");
            ValidateManagedRules(route["rules"], tags, tunMode);
            if (tunMode)
            {
                if (route.Any(p => p.Key is not ("final" or "auto_detect_interface" or "default_domain_resolver" or "rules")) ||
                    route["auto_detect_interface"]?.GetValue<bool>() != true || route["default_domain_resolver"]?.ToString() != BootstrapDnsTag)
                    throw new InvalidOperationException("TUN requires managed routing and DNS interception.");
                string final = route["final"]?.GetValue<string>() ?? throw new InvalidOperationException("Missing final route.");
                if (string.IsNullOrWhiteSpace(final) ||
                    config["dns"] is not JsonObject dns || dns.Any(p => p.Key is not ("servers" or "final" or "reverse_mapping" or "strategy")) ||
                    (dns.ContainsKey("strategy") && !DnsQueryStrategy.IsSupported(dns["strategy"]?.ToString())) ||
                    (dns.ContainsKey("reverse_mapping") && dns["reverse_mapping"]?.GetValue<bool>() != true) || dns["final"]?.ToString() != RemoteDnsTag ||
                    dns["servers"] is not JsonArray { Count: 2 } servers ||
                    !ValidDns(servers[0], address => CreateDnsServer(BootstrapDnsTag, address)) ||
                    !ValidDns(servers[1], address => CreateFinalDnsServer(config, final, address)))
                    throw new InvalidOperationException("TUN requires managed DNS (DNS through the final exit and direct bootstrap).");
            }
        }
        else if (tunMode) throw new InvalidOperationException("TUN requires explicit route configuration.");
        if (config["log"] is JsonObject log && log["output"] is not null)
            throw new InvalidOperationException("Runtime logging must use stdout/stderr.");
    }

    private static void ValidateManagedRules(JsonNode? value, IReadOnlySet<string> tags, bool tun)
    {
        if (value is null && !tun) return;
        if (value is not JsonArray rules) throw new InvalidOperationException("Invalid route rules.");
        int index = 0;
        if (tun)
        {
            if (rules.Count == 0 || !JsonNode.DeepEquals(rules[0], new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" }))
                throw new InvalidOperationException("TUN DNS interception must be the first rule.");
            index++;
            if (rules.Count > index && JsonNode.DeepEquals(rules[index], new JsonObject { ["action"] = "sniff" })) index++;
        }
        for (; index < rules.Count; index++)
        {
            if (rules[index] is not JsonObject rule || rule.Count != 3 || rule["action"]?.ToString() != "route" ||
                rule["outbound"] is not JsonValue target || !target.TryGetValue<string>(out var tag) || !tags.Contains(tag))
                throw new InvalidOperationException("Only explicit managed route rules to known tags are permitted.");
            string kind = rule.First(p => p.Key is not ("action" or "outbound")).Key;
            if (rule[kind] is not JsonArray values ||
                values.Any(v => v is not JsonValue j || !j.TryGetValue<string>(out _)) ||
                !VpnRoutingPlan.ValidCondition(kind, values.Select(v => v!.GetValue<string>()).ToArray()))
                throw new InvalidOperationException("Invalid managed route condition.");
        }
    }

    private static JsonObject CreateDnsServer(string tag, string address) =>
        new() { ["type"] = "udp", ["tag"] = tag, ["server"] = address };

    private static JsonObject CreateFinalDnsServer(JsonObject config, string final, string address)
    {
        var server = CreateDnsServer(RemoteDnsTag, address);
        var direct = (config["outbounds"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(o => o["tag"]?.ToString() == final && o["type"]?.ToString() == "direct");
        if (direct is null)
        {
            // A VPN/other outbound must remain the DNS exit. Never silently fall back to direct.
            server["detour"] = final;
        }
        else
        {
            // An empty direct outbound cannot be a detour in sing-box 1.15 (including at DNS Start).
            // Dial directly instead, retaining the chosen direct exit's socket options.
            if (!string.IsNullOrEmpty(direct["detour"]?.ToString()))
                throw new InvalidOperationException("A direct outbound cannot have a parent detour.");
            foreach (string field in DirectDnsDialerFields)
                if (direct.TryGetPropertyValue(field, out var value)) server[field] = value?.DeepClone();
            // The direct outbound enables UDP fragmentation by default in sing-box 1.15.
            if (server["udp_fragment"] is null) server["udp_fragment"] = true;
        }
        return server;
    }

    private static bool ValidDns(JsonNode? value, Func<string, JsonObject> expected)
    {
        if (value is not JsonObject obj || obj["server"] is not JsonValue server ||
            !server.TryGetValue<string>(out string? address) || !IsDnsAddress(address))
            return false;
        return JsonNode.DeepEquals(obj, expected(address!));
    }
}
