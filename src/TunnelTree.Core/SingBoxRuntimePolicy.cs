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
    internal const string DirectDnsTag = "tt-dns-direct";
    internal const string BootstrapDnsTag = "tt-dns-bootstrap";
    private const string WireGuardDnsPrefix = "tt-dns-wg-";
    private const string ResolverDnsPrefix = "tt-dns-resolver-";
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

    public static TunSettings AutomaticTunSettings => new(false, "TunnelTree", DefaultTunSettings.Address, 1500, true, true,
        dnsMode: PrimaryDnsMode.System, bootstrapDnsAutomatic: true);

    /// <summary>Resolve automatic DNS from a caller-supplied pre-TUN snapshot. Never fall back to a public resolver.</summary>
    public static SingBoxBaseSettings ResolveSystemDns(SingBoxBaseSettings source, SystemDnsSnapshot snapshot)
    {
        var tun = source.Tun ?? DefaultTunSettings;
        if (tun.DnsMode != PrimaryDnsMode.System && !tun.BootstrapDnsAutomatic) return source;
        var address = snapshot.Primary;
        if (!IsDnsAddress(address))
            throw new InvalidOperationException("No usable system DNS on the active underlay. Connect to a network or configure DNS manually.");
        return source.WithTun(new TunSettings(tun.Enabled, tun.InterfaceName, tun.Address, tun.Mtu, tun.AutoRoute, tun.StrictRoute,
            tun.DnsMode == PrimaryDnsMode.System ? address : tun.DnsServer,
            tun.BootstrapDnsAutomatic ? address : tun.BootstrapDnsServer,
            tun.DnsMode == PrimaryDnsMode.System ? PrimaryDnsMode.Direct : tun.DnsMode, false, tun.MonitorSystemDns));
    }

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
        if ((tun.DnsMode != PrimaryDnsMode.System && !IsDnsAddress(tun.DnsServer)) ||
            (!tun.BootstrapDnsAutomatic && !IsDnsAddress(tun.BootstrapDnsServer)))
            throw new InvalidOperationException("TUN DNS and bootstrap DNS must be non-loopback unicast IP addresses.");
        return new SingBoxBaseSettings(loopback.Logging, loopback.LocalProxy, loopback.SystemProxy,
            new TunSettings(true, name, addresses, tun.Mtu ?? 1500, true, tun.Address.Count == 0 ? true : tun.StrictRoute, tun.DnsServer, tun.BootstrapDnsServer, tun.DnsMode, tun.BootstrapDnsAutomatic, tun.MonitorSystemDns));
    }

    public static JsonObject BuildRuntime(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog,
        SingBoxBaseSettings source, int port, SingBoxRuntimeMode mode, SystemDnsSnapshot? systemDns = null)
    {
        if (mode == SingBoxRuntimeMode.Tun && source.Tun is { } configured && (configured.DnsMode == PrimaryDnsMode.System || configured.BootstrapDnsAutomatic))
            source = ResolveSystemDns(source, systemDns ?? SystemDnsSnapshot.Capture([configured.InterfaceName ?? "TunnelTree"]));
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
            string applicationTag = settings.Tun!.DnsMode == PrimaryDnsMode.Direct ? DirectDnsTag : RemoteDnsTag;
            var servers = new JsonArray(
                CreateDnsServer(BootstrapDnsTag, settings.Tun!.BootstrapDnsServer),
                applicationTag == DirectDnsTag ? CreateDnsServer(applicationTag, settings.Tun.DnsServer) : CreateFinalDnsServer(config, final, settings.Tun.DnsServer));
            var dns = new JsonObject { ["servers"] = servers, ["final"] = applicationTag };
            var wgDns = GetWireGuardDns(profile, catalog);
            if (profile.DnsSource == VpnProfile.SplitDns)
            {
                var dnsRules = new JsonArray();
                var used = new HashSet<string>(StringComparer.Ordinal);
                foreach (var rule in userRules.OfType<JsonObject>())
                {
                    string? kind = rule.ContainsKey("domain") ? "domain" : rule.ContainsKey("domain_suffix") ? "domain_suffix" : null;
                    if (kind is null) continue;
                    string target = rule["outbound"]!.GetValue<string>();
                    string dnsTag = applicationTag;
                    if (wgDns.TryGetValue(target, out var address))
                    {
                        dnsTag = WireGuardDnsPrefix + target;
                        if (used.Add(target)) servers.Add(CreateWireGuardDnsServer(config, dnsTag, target, address));
                    }
                    // Preserve domain-rule priority, including earlier direct/non-WG rules.
                    dnsRules.Add(new JsonObject { [kind] = rule[kind]!.DeepClone(), ["action"] = "route", ["server"] = dnsTag });
                }
                if (dnsRules.Count > 0) dns["rules"] = dnsRules;
            }
            else if (profile.DnsSource is { } sourceTarget)
            {
                string nodeId = sourceTarget[VpnRoutingPlan.NodePrefix.Length..];
                var node = FindNode(profile, nodeId);
                string target = SingBoxConfigBuilder.GetNodeTag(node.Id, node.ConnectionId!);
                if (!wgDns.TryGetValue(target, out string? address))
                    throw new InvalidOperationException("Selected DNS source has no WireGuard DNS IP. Edit its WireGuard INI DNS or select application DNS.");
                string dnsTag = WireGuardDnsPrefix + target;
                servers.Add(CreateWireGuardDnsServer(config, dnsTag, target, address));
                dns["final"] = dnsTag;
            }
            config["dns"] = dns;
            if (profile.DnsStrategy is string strategy)
                config["dns"]!["strategy"] = strategy;
            if (domainRules) config["dns"]!["reverse_mapping"] = true;
        }
        // Explicit dialer resolvers are underlay DNS, never the WireGuard client DNS.
        // IPs entered in the editor are translated into actual DNS server tags.
        string bootstrap = source.Tun?.BootstrapDnsServer ?? DefaultTunSettings.BootstrapDnsServer;
        if (mode == SingBoxRuntimeMode.Proxy && source.Tun is { BootstrapDnsAutomatic: true } proxyTun &&
            RuntimeNodes(config).Any(n => ReadResolver(n) is not null))
        {
            bootstrap = (systemDns ?? SystemDnsSnapshot.Capture([proxyTun.InterfaceName ?? "TunnelTree"])).Primary ??
                throw new InvalidOperationException("No usable system DNS on the active underlay. Connect to a network or configure DNS manually.");
        }
        ConfigureDialerResolvers(config, bootstrap);
        ValidateRuntimeConfig(config, mode);
        return config;
    }

    public static bool IsLoopbackListenAddress(string? listenAddress) =>
        IPAddress.TryParse(listenAddress, out var address) && IPAddress.IsLoopback(address);

    internal static bool IsDnsAddress(string? value) =>
        value is not null && !value.Contains('%') && IPAddress.TryParse(value, out var ip) && !IPAddress.IsLoopback(ip) &&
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
                pair.Key != "dns")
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
            if (!tunMode && route.Any(pair => pair.Key is not ("final" or "rules" or "default_domain_resolver")))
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
                ValidateDns(config, route, true);
            }
            else if (config.ContainsKey("dns") || route.ContainsKey("default_domain_resolver")) ValidateDns(config, route, false);
            else if (RuntimeNodes(config).Any(n => ReadResolver(n) is not null))
                throw new InvalidOperationException("Explicit domain_resolver requires managed DNS.");
        }
        else if (tunMode || config.ContainsKey("dns")) throw new InvalidOperationException("Managed DNS requires explicit route configuration.");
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

    private static JsonObject CreateFinalDnsServer(JsonObject config, string final, string address) =>
        CreateDnsServerForExit(config, RemoteDnsTag, final, address);

    private static JsonObject CreateWireGuardDnsServer(JsonObject config, string tag, string target, string address)
    {
        var node = RuntimeNodes(config).First(n => n["tag"]?.ToString() == target);
        // The resolver must be reachable inside at least one peer's AllowedIPs.
        if (node["peers"] is not JsonArray peers || !peers.OfType<JsonObject>().Any(peer =>
                peer["allowed_ips"] is JsonArray prefixes && prefixes.Any(prefix => PrefixContains(prefix?.ToString(), address))))
            throw new InvalidOperationException("WireGuard DNS IP is not covered by the selected node's peer AllowedIPs.");
        return CreateDnsServerForExit(config, tag, target, address);
    }

    private static bool PrefixContains(string? prefix, string address)
    {
        if (prefix is null) return false;
        string[] parts = prefix.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var network) ||
            !IPAddress.TryParse(address, out var ip) || network.AddressFamily != ip.AddressFamily ||
            !int.TryParse(parts[1], out int length)) return false;
        byte[] left = network.GetAddressBytes(), right = ip.GetAddressBytes();
        if (length < 0 || length > left.Length * 8) return false;
        for (int i = 0; i < length; i++)
            if (((left[i / 8] ^ right[i / 8]) & (1 << (7 - i % 8))) != 0) return false;
        return true;
    }

    private static JsonObject CreateDnsServerForExit(JsonObject config, string tag, string final, string address)
    {
        var server = CreateDnsServer(tag, address);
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

    private static IEnumerable<JsonObject> RuntimeNodes(JsonObject config) =>
        new[] { "endpoints", "outbounds" }.SelectMany(section => (config[section] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>());

    private static IEnumerable<VpnNode> ProfileNodes(VpnProfile profile)
    {
        var stack = new Stack<VpnNode>(profile.RootNodes);
        while (stack.TryPop(out var node))
        {
            yield return node;
            foreach (var child in node.Children) stack.Push(child);
        }
    }

    private static VpnNode FindNode(VpnProfile profile, string id) =>
        ProfileNodes(profile).FirstOrDefault(n => n.Id == id) ?? throw new InvalidOperationException("DNS source node is missing.");

    private static Dictionary<string, string> GetWireGuardDns(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var node in ProfileNodes(profile))
        {
            if (node.ConnectionId is not string connectionId || !catalog.TryGetValue(connectionId, out var connection) ||
                connection.Protocol != "wireguard" || connection.Settings is not { } settings) continue;
            var addresses = WireGuardIni.ReadDnsServers(settings);
            if (addresses.Count > 0) result.Add(SingBoxConfigBuilder.GetNodeTag(node.Id, connectionId), addresses[0]);
        }
        return result;
    }

    private static string? ReadResolver(JsonObject node)
    {
        if (node["domain_resolver"] is null) return null;
        var resolver = node["domain_resolver"] is JsonObject obj ? obj["server"] : node["domain_resolver"];
        if (resolver is JsonValue scalar && scalar.TryGetValue<string>(out string? value) && !string.IsNullOrWhiteSpace(value)) return value;
        throw new InvalidOperationException("domain_resolver must specify a DNS server tag or IP address.");
    }

    private static void ConfigureDialerResolvers(JsonObject config, string bootstrap)
    {
        foreach (var node in RuntimeNodes(config))
        {
            if (ReadResolver(node) is not string reference) continue;
            if (config["dns"] is not JsonObject dns)
            {
                if (!IsDnsAddress(bootstrap)) throw new InvalidOperationException("Bootstrap DNS must be a unicast IP address.");
                dns = new JsonObject
                {
                    ["servers"] = new JsonArray(CreateDnsServer(BootstrapDnsTag, bootstrap)),
                    ["final"] = BootstrapDnsTag
                };
                config["dns"] = dns;
                config["route"]!["default_domain_resolver"] = BootstrapDnsTag;
            }
            if (!IPAddress.TryParse(reference, out _)) continue;
            if (!IsDnsAddress(reference)) throw new InvalidOperationException("domain_resolver IP must be a non-loopback unicast IP address.");
            string tag = ResolverDnsPrefix + node["tag"]!.GetValue<string>();
            string? parent = node["detour"]?.ToString();
            var server = parent is null ? CreateDnsServer(tag, reference) : CreateDnsServerForExit(config, tag, parent, reference);
            dns["servers"]!.AsArray().Add(server);
            if (node["domain_resolver"] is JsonObject obj) obj["server"] = tag;
            else node["domain_resolver"] = tag;
        }
    }

    private static void ValidateDns(JsonObject config, JsonObject route, bool tun)
    {
        const string message = "Invalid managed DNS configuration or resolver reference.";
        if (route["default_domain_resolver"]?.ToString() != BootstrapDnsTag ||
            config["dns"] is not JsonObject dns ||
            dns.Any(p => p.Key is not ("servers" or "final") && (!tun || p.Key is not ("reverse_mapping" or "strategy" or "rules"))) ||
            (dns.ContainsKey("strategy") && !DnsQueryStrategy.IsSupported(dns["strategy"]?.ToString())) ||
            (dns.ContainsKey("reverse_mapping") && dns["reverse_mapping"]?.GetValue<bool>() != true) ||
            dns["servers"] is not JsonArray servers || servers.Count < (tun ? 2 : 1) ||
            !ValidDns(servers[0], address => CreateDnsServer(BootstrapDnsTag, address)))
            throw new InvalidOperationException(message);

        var nodes = RuntimeNodes(config).ToDictionary(n => n["tag"]!.GetValue<string>(), StringComparer.Ordinal);
        if (!tun && !nodes.Values.Any(node => ReadResolver(node) is not null)) throw new InvalidOperationException(message);
        var serverTags = new HashSet<string>(StringComparer.Ordinal) { BootstrapDnsTag };
        string applicationTag = RemoteDnsTag;
        if (tun)
        {
            string final = route["final"]?.GetValue<string>() ?? throw new InvalidOperationException(message);
            if (servers[1]?["tag"]?.ToString() == DirectDnsTag) applicationTag = DirectDnsTag;
            if (!nodes.ContainsKey(final) || !ValidDns(servers[1], address => applicationTag == DirectDnsTag
                    ? CreateDnsServer(DirectDnsTag, address) : CreateFinalDnsServer(config, final, address)))
                throw new InvalidOperationException(message);
            serverTags.Add(applicationTag);
        }

        for (int i = tun ? 2 : 1; i < servers.Count; i++)
        {
            if (servers[i] is not JsonObject server || server["tag"]?.ToString() is not string tag || !serverTags.Add(tag))
                throw new InvalidOperationException(message);
            if (tun && tag.StartsWith(WireGuardDnsPrefix, StringComparison.Ordinal))
            {
                string target = tag[WireGuardDnsPrefix.Length..];
                if (!nodes.TryGetValue(target, out var node) || node["type"]?.ToString() != "wireguard" ||
                    !ValidDns(server, address => CreateWireGuardDnsServer(config, tag, target, address)))
                    throw new InvalidOperationException(message);
            }
            else if (tag.StartsWith(ResolverDnsPrefix, StringComparison.Ordinal))
            {
                string target = tag[ResolverDnsPrefix.Length..];
                if (!nodes.TryGetValue(target, out var node) || ReadResolver(node) != tag)
                    throw new InvalidOperationException(message);
                string? parent = node["detour"]?.ToString();
                if (parent is not null && !nodes.ContainsKey(parent)) throw new InvalidOperationException(message);
                if (!ValidDns(server, address => parent is null ? CreateDnsServer(tag, address) : CreateDnsServerForExit(config, tag, parent, address)))
                    throw new InvalidOperationException(message);
            }
            else throw new InvalidOperationException(message);
        }
        string? dnsFinal = dns["final"]?.ToString();
        if (dnsFinal is null || !serverTags.Contains(dnsFinal) ||
            (tun ? dnsFinal != applicationTag && !dnsFinal.StartsWith(WireGuardDnsPrefix, StringComparison.Ordinal) : dnsFinal != BootstrapDnsTag))
            throw new InvalidOperationException(message);
        // Only direct bootstrap and the resolver for this node's parent are valid dialer resolvers.
        // A resolver using the node itself or a descendant would require the node to be connected first.
        foreach (var (tag, node) in nodes)
            if (ReadResolver(node) is string resolver &&
                (!serverTags.Contains(resolver) || (resolver != BootstrapDnsTag && resolver != ResolverDnsPrefix + tag)))
                throw new InvalidOperationException("domain_resolver must reference direct bootstrap DNS or an explicit underlay DNS IP; not DNS inside the VPN.");

        if (dns.ContainsKey("rules"))
        {
            if (dnsFinal != applicationTag || dns["rules"] is not JsonArray rules) throw new InvalidOperationException(message);
            var expected = new JsonArray();
            foreach (var rule in (route["rules"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            {
                string? kind = rule.ContainsKey("domain") ? "domain" : rule.ContainsKey("domain_suffix") ? "domain_suffix" : null;
                if (kind is null) continue;
                string tag = WireGuardDnsPrefix + rule["outbound"]!.GetValue<string>();
                expected.Add(new JsonObject { [kind] = rule[kind]!.DeepClone(), ["action"] = "route", ["server"] = serverTags.Contains(tag) ? tag : applicationTag });
            }
            if (!JsonNode.DeepEquals(rules, expected)) throw new InvalidOperationException(message);
        }
    }

    private static bool ValidDns(JsonNode? value, Func<string, JsonObject> expected)
    {
        if (value is not JsonObject obj || obj["server"] is not JsonValue server ||
            !server.TryGetValue<string>(out string? address) || !IsDnsAddress(address))
            return false;
        return JsonNode.DeepEquals(obj, expected(address!));
    }
}
