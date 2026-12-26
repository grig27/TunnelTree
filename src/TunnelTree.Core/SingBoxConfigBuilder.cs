using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

public static class SingBoxConfigBuilder
{
    private static readonly HashSet<string> EndpointSections = new(StringComparer.Ordinal) { "endpoint", "endpoints" };
    private static readonly HashSet<string> OutboundSections = new(StringComparer.Ordinal) { "outbound", "outbounds" };

    // Types whose schema detour references an outbound/endpoint tag (sing-box 1.15.0-beta.4).
    // Server endpoints use detour → inbound and cannot cascade through a parent node.
    private static readonly HashSet<string> OutboundDetourTypes = new(StringComparer.Ordinal)
    {
        "ikev2-client", "masque-client", "openconnect", "openvpn-client", "sstp-client", "tailscale", "wireguard",
        "anytls", "direct", "http", "hysteria", "hysteria2", "naive", "shadowsocks", "shadowtls", "snell",
        "socks", "ssh", "tailcat", "tor", "trojan", "tuic", "vless", "vmess"
    };

    public static JsonObject Build(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> connections, SingBoxBaseSettings baseSettings)
    {
        if (profile is null) throw new ArgumentNullException(nameof(profile));
        if (connections is null) throw new ArgumentNullException(nameof(connections));

        var errors = new List<VpnProfileValidationError>(profile.Validate(new HashSet<string>(connections.Keys, StringComparer.Ordinal)));
        if (profile.RootNodes.Count == 0) errors.Add(new("EmptyProfile", "Profile has no VPN nodes.", "profile"));
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));
        var json = BuildBase(baseSettings);

        var endpoints = new JsonArray();
        var outbounds = new JsonArray();
        var tagByNodeId = new Dictionary<string, string>(StringComparer.Ordinal);

        var stack = new Stack<(VpnNode Node, string? ParentTag)>();
        foreach (var root in profile.RootNodes)
            if (root is not null)
                stack.Push((root, null));

        while (stack.Count > 0)
        {
            var (node, parentTag) = stack.Pop();
            if (string.IsNullOrWhiteSpace(node.ConnectionId))
            {
                errors.Add(new VpnProfileValidationError("MissingConnectionReference", $"Node '{node.Id}' has no connection reference.", $"nodes/{node.Id}"));
                continue;
            }

            if (!connections.TryGetValue(node.ConnectionId, out var connection))
            {
                errors.Add(new VpnProfileValidationError("MissingConnectionReference", $"Node '{node.Id}' references unknown connection '{node.ConnectionId}'.", $"nodes/{node.Id}"));
                continue;
            }

            if (!tagByNodeId.TryGetValue(node.Id, out var tag))
            {
                tag = GetNodeTag(node.Id, connection.Id);
                tagByNodeId[node.Id] = tag;
            }

            var section = NormalizeSection(connection.Section);
            if (section is null)
            {
                errors.Add(new VpnProfileValidationError("UnsupportedConnectionSection", $"Connection '{connection.Id}' uses unsupported section '{connection.Section}'.", $"nodes/{node.Id}"));
                continue;
            }

            var clone = connection.Settings?.DeepClone() as JsonObject;
            if (clone is null)
            {
                errors.Add(new VpnProfileValidationError("InvalidConnectionSettings", $"Connection '{connection.Id}' has no settings object.", $"nodes/{node.Id}"));
                continue;
            }

            // The wg-quick DNS list belongs to TunnelTree's catalog, not to the engine endpoint.
            if (clone.ContainsKey(WireGuardIni.DnsMetadataField))
            {
                _ = WireGuardIni.ReadDnsServers(clone);
                clone.Remove(WireGuardIni.DnsMetadataField);
            }
            clone["tag"] = tag;
            clone.Remove("detour");

            if (parentTag is not null)
            {
                if (!SupportsOutboundDetour(clone))
                {
                    errors.Add(new VpnProfileValidationError("DetourNotSupported", $"Connection '{connection.Id}' ({section}) does not support outbound detour for child node '{node.Id}'.", $"nodes/{node.Id}"));
                }
                else
                {
                    clone["detour"] = parentTag;
                }
            }

            if (section == "endpoint")
                endpoints.Add(clone);
            else
                outbounds.Add(clone);

            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                var child = node.Children[i];
                if (child is not null)
                    stack.Push((child, tag));
            }
        }

        if (endpoints.Count > 0)
            json["endpoints"] = endpoints;
        if (outbounds.Count > 0)
        {
            if (json["outbounds"] is JsonArray existingOutbounds)
            {
                foreach (var outbound in outbounds)
                    existingOutbounds.Add(outbound?.DeepClone());
            }
            else
            {
                json["outbounds"] = outbounds;
            }
        }

        var leaves = new List<VpnNode>();
        var leafStack = new Stack<VpnNode>();
        foreach (var root in profile.RootNodes)
            if (root is not null)
                leafStack.Push(root);
        while (leafStack.Count > 0)
        {
            var node = leafStack.Pop();
            if (node.Children.Count == 0)
            {
                leaves.Add(node);
                continue;
            }
            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                var child = node.Children[i];
                if (child is not null)
                    leafStack.Push(child);
            }
        }

        if (profile.Routing is { } routing)
        {
            ApplyRouting(json, routing, tagByNodeId);
        }
        else if (leaves.Count == 1 && tagByNodeId.TryGetValue(leaves[0].Id, out var finalTag))
        {
            var route = json["route"] as JsonObject ?? new JsonObject();
            route["final"] = finalTag;
            if (json["route"] is null) json["route"] = route;
        }
        else if (leaves.Count > 1)
        {
            errors.Add(new VpnProfileValidationError("AmbiguousFinal", "Profile has multiple leaf nodes; route.final is not set automatically.", "profile"));
        }

        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));

        return json;
    }

    private static void ApplyRouting(JsonObject json, VpnRoutingPlan plan, IReadOnlyDictionary<string, string> tags)
    {
        string Resolve(string target) => target == VpnRoutingPlan.Direct ? VpnRoutingPlan.DirectTag : tags[target[VpnRoutingPlan.NodePrefix.Length..]];
        var rules = plan.OrderedRules().ToArray();
        if (plan.FinalTarget == VpnRoutingPlan.Direct || rules.Any(r => r.Target == VpnRoutingPlan.Direct))
        {
            if (json["outbounds"] is not JsonArray outbounds) json["outbounds"] = outbounds = new JsonArray();
            if (outbounds.OfType<JsonObject>().Any(o => o["tag"]?.ToString() == VpnRoutingPlan.DirectTag))
                throw new InvalidOperationException("Reserved direct route tag already exists.");
            outbounds.Add(new JsonObject { ["type"] = "direct", ["tag"] = VpnRoutingPlan.DirectTag });
        }
        var route = json["route"] as JsonObject ?? new JsonObject();
        route["final"] = Resolve(plan.FinalTarget);
        route["rules"] = new JsonArray(rules.Select(r => (JsonNode)new JsonObject
        {
            [r.Kind] = new JsonArray(VpnRoutingPlan.ValuesOf(r.Values).Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
            ["action"] = "route", ["outbound"] = Resolve(r.Target)
        }).ToArray());
        if (json["route"] is null) json["route"] = route;
    }

    private static string? NormalizeSection(string? section)
    {
        if (section is null) return null;
        var lower = section.Trim().ToLowerInvariant();
        if (EndpointSections.Contains(lower)) return "endpoint";
        if (OutboundSections.Contains(lower)) return "outbound";
        return null;
    }

    private static bool SupportsOutboundDetour(JsonObject settings)
    {
        if (settings["type"] is JsonValue typeValue && typeValue.TryGetValue<string>(out var type) && !string.IsNullOrWhiteSpace(type))
            return OutboundDetourTypes.Contains(type);
        return false;
    }

    public static string GetNodeTag(string nodeId, string connectionId)
    {
        var input = $"{nodeId}\u0000{connectionId}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        var hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"node-{hex[..16]}";
    }

    public static JsonObject BuildBase(SingBoxBaseSettings baseSettings)
    {
        if (baseSettings is null) throw new ArgumentNullException(nameof(baseSettings));

        var errors = new List<VpnProfileValidationError>();
        var json = new JsonObject();

        // log section
        if (baseSettings.Logging is not null)
        {
            var log = new JsonObject { ["disabled"] = !baseSettings.Logging.Enabled };
            if (!string.IsNullOrWhiteSpace(baseSettings.Logging.Level))
                log["level"] = baseSettings.Logging.Level;
            log["timestamp"] = baseSettings.Logging.Timestamp;
            if (!string.IsNullOrWhiteSpace(baseSettings.Logging.Output))
                log["output"] = baseSettings.Logging.Output;
            json["log"] = log;
        }

        // inbounds
        var inbounds = new JsonArray();

        if (baseSettings.LocalProxy is not null && baseSettings.LocalProxy.Enabled)
        {
            ValidateListenAddress(baseSettings.LocalProxy.ListenAddress, errors, "localProxy.listenAddress");
            ValidatePort(baseSettings.LocalProxy.ListenPort, "localProxy.listenPort", errors);

            var inbound = new JsonObject
            {
                ["type"] = baseSettings.LocalProxy.Type.ToString().ToLowerInvariant(),
                ["listen"] = baseSettings.LocalProxy.ListenAddress,
                ["listen_port"] = baseSettings.LocalProxy.ListenPort
            };
            if (baseSettings.SystemProxy?.Enabled == true && baseSettings.LocalProxy.Type is LocalProxyType.Http or LocalProxyType.Mixed)
                inbound["set_system_proxy"] = true;
            inbounds.Add(inbound);
        }

        if (baseSettings.Tun is not null && baseSettings.Tun.Enabled)
        {
            if (string.IsNullOrWhiteSpace(baseSettings.Tun.InterfaceName))
                errors.Add(new VpnProfileValidationError("TunInterfaceNameRequired", "TUN interface name is required when TUN is enabled.", "tun.interfaceName"));

            if (baseSettings.Tun.Address.Count == 0) errors.Add(new("TunAddressRequired", "TUN requires at least one address.", "tun.address"));
            foreach (var cidr in baseSettings.Tun.Address)
                ValidateCidr(cidr, "tun.address", errors);

            if (baseSettings.Tun.Mtu is int mtu && (mtu < 1280 || mtu > 1500))
                errors.Add(new VpnProfileValidationError("TunMtuOutOfRange", $"TUN MTU {mtu} is out of range 1280-1500.", "tun.mtu"));

            var tunInbound = new JsonObject
            {
                ["type"] = "tun",
                ["interface_name"] = baseSettings.Tun.InterfaceName ?? "tun0",
                ["address"] = new JsonArray(baseSettings.Tun.Address.Select(a => (JsonNode)JsonValue.Create(a)).ToArray()),
                ["auto_route"] = baseSettings.Tun.AutoRoute,
                ["strict_route"] = baseSettings.Tun.StrictRoute
            };
            if (baseSettings.Tun.Mtu is int configuredMtu) tunInbound["mtu"] = configuredMtu;
            inbounds.Add(tunInbound);
        }

        if (baseSettings.SystemProxy is not null && baseSettings.SystemProxy.Enabled)
        {
            // Compatibility: only allow system proxy when a local proxy inbound exists.
            bool hasLocalProxy = baseSettings.LocalProxy is not null && baseSettings.LocalProxy.Enabled;
            if (!hasLocalProxy || baseSettings.LocalProxy!.Type == LocalProxyType.Socks)
                errors.Add(new VpnProfileValidationError("SystemProxyRequiresLocalProxy", "System proxy requires an enabled HTTP or mixed proxy inbound.", "systemProxy.enabled"));
        }

        if (errors.Count > 0)
            throw new InvalidOperationException(string.Join("; ", errors.Select(e => $"{e.Code}: {e.Message}")));

        if (inbounds.Count > 0)
            json["inbounds"] = inbounds;

        // Preserve any pre-existing sections from baseSettings.
        if (baseSettings.Log is not null && baseSettings.Logging is null) json["log"] = baseSettings.Log.DeepClone();
        if (baseSettings.Dns is not null) json["dns"] = baseSettings.Dns.DeepClone();
        if (baseSettings.Inbounds is not null && baseSettings.LocalProxy is null && baseSettings.Tun is null) json["inbounds"] = baseSettings.Inbounds.DeepClone();
        if (baseSettings.Outbounds is not null) json["outbounds"] = baseSettings.Outbounds.DeepClone();
        if (baseSettings.Route is not null) json["route"] = baseSettings.Route.DeepClone();
        if (baseSettings.Experimental is not null) json["experimental"] = baseSettings.Experimental.DeepClone();

        return json;
    }

    private static void ValidatePort(int port, string path, List<VpnProfileValidationError> errors)
    {
        if (port < 1 || port > 65535)
            errors.Add(new VpnProfileValidationError("InvalidPort", $"Port {port} is out of range 1-65535.", path));
    }

    private static void ValidateListenAddress(string address, List<VpnProfileValidationError> errors, string path)
    {
        if (!IPAddress.TryParse(address, out _))
            errors.Add(new VpnProfileValidationError("InvalidListenAddress", $"Listen address '{address}' is not a valid IP address.", path));
    }

    private static void ValidateCidr(string cidr, string path, List<VpnProfileValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(cidr))
        {
            errors.Add(new VpnProfileValidationError("InvalidCidr", "CIDR is empty.", path));
            return;
        }
        var parts = cidr.Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var address))
        {
            errors.Add(new VpnProfileValidationError("InvalidCidr", $"CIDR '{cidr}' is not valid.", path));
            return;
        }
        if (!int.TryParse(parts[1], out int prefix) || prefix < 0 || prefix > (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? 128 : 32))
            errors.Add(new VpnProfileValidationError("InvalidCidrPrefix", $"CIDR prefix '{parts[1]}' is out of range for the address family.", path));
    }
}
