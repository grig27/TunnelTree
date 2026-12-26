using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Editable wg-quick document. Unsupported options are retained in the draft, never executed.</summary>
public sealed class WireGuardIniDocument
{
    public Dictionary<string, string> Interface { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Dictionary<string, string>> Peers { get; } = new();

    public Dictionary<string, string> AddPeer()
    {
        var peer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Peers.Add(peer);
        return peer;
    }

    public string Format()
    {
        var text = new StringBuilder();
        WriteSection("Interface", Interface, WireGuardIni.InterfaceFields);
        foreach (var peer in Peers)
        {
            text.AppendLine();
            WriteSection("Peer", peer, WireGuardIni.PeerFields);
        }
        return text.ToString();

        void WriteSection(string name, Dictionary<string, string> fields, IReadOnlyList<string> standard)
        {
            text.AppendLine("[" + name + "]");
            foreach (string key in standard)
                if (fields.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
                    text.AppendLine(key + " = " + value);
            foreach (var (key, value) in fields)
                if (!standard.Contains(key, StringComparer.OrdinalIgnoreCase))
                    text.AppendLine(key + " = " + value);
        }
    }
}

public sealed record WireGuardIniResult(JsonObject? Settings, IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool Succeeded => Settings is not null && Errors.Count == 0;
}

/// <summary>Maps standard WireGuard INI to the sing-box WireGuard endpoint, without a network or GUI dependency.</summary>
public static class WireGuardIni
{
    public static IReadOnlyList<string> InterfaceFields { get; } =
        Array.AsReadOnly(new[] { "PrivateKey", "Address", "DNS", "MTU", "ListenPort" });
    public static IReadOnlyList<string> PeerFields { get; } =
        Array.AsReadOnly(new[] { "PublicKey", "PresharedKey", "AllowedIPs", "Endpoint", "PersistentKeepalive" });

    // Catalog-only metadata: wg-quick client DNS is not a sing-box endpoint option.
    public const string DnsMetadataField = "_tt_wireguard_dns";
    private static readonly string[] Managed = { "type", "private_key", "address", "mtu", "listen_port", "peers", DnsMetadataField };
    private static readonly string[] ManagedPeer = { "public_key", "pre_shared_key", "allowed_ips", "address", "port", "persistent_keepalive_interval" };

    public static bool IsManagedField(string name) => Managed.Contains(name, StringComparer.Ordinal);

    public static bool TryParse(string? text, out WireGuardIniDocument document, out IReadOnlyList<string> errors)
    {
        document = new WireGuardIniDocument();
        var issues = new List<string>();
        errors = issues;
        Dictionary<string, string>? section = null;
        bool seenInterface = false;
        int lineNumber = 0;
        foreach (string raw in (text ?? "").TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNumber++;
            string line = raw.Split(new[] { '#', ';' }, 2)[0].Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                if (line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase) && !seenInterface)
                {
                    seenInterface = true;
                    section = document.Interface;
                }
                else if (line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase) && seenInterface)
                    section = document.AddPeer();
                else
                {
                    issues.Add($"Line {lineNumber}: expected one [Interface] followed by [Peer] sections.");
                    section = null;
                }
                continue;
            }
            int equals = line.IndexOf('=');
            if (section is null || equals <= 0)
            {
                issues.Add($"Line {lineNumber}: expected a parameter inside [Interface] or [Peer].");
                continue;
            }
            string key = line[..equals].Trim();
            string value = line[(equals + 1)..].Trim();
            if (key.Length == 0 || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            {
                issues.Add($"Line {lineNumber}: invalid parameter name.");
                continue;
            }
            if (section.TryGetValue(key, out string? previous))
            {
                // wg-quick accepts multiple Address/DNS lines; wg supports repeated AllowedIPs.
                bool isInterface = ReferenceEquals(section, document.Interface);
                var supported = isInterface ? InterfaceFields : PeerFields;
                if (key.Equals("Address", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("DNS", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("AllowedIPs", StringComparison.OrdinalIgnoreCase) ||
                    !supported.Contains(key, StringComparer.OrdinalIgnoreCase))
                    section[key] = previous + ", " + value;
                else
                    issues.Add($"Line {lineNumber}: duplicate parameter.");
            }
            else section.Add(key, value);
        }
        if (!seenInterface) issues.Add("Missing [Interface] section.");
        return issues.Count == 0;
    }

    public static WireGuardIniDocument FromSettings(JsonObject? settings)
    {
        var document = new WireGuardIniDocument();
        if (settings is null)
        {
            document.AddPeer();
            return document;
        }

        Copy("PrivateKey", settings["private_key"], document.Interface);
        Copy("Address", settings["address"], document.Interface);
        Copy("DNS", settings[DnsMetadataField], document.Interface);
        Copy("MTU", settings["mtu"], document.Interface);
        Copy("ListenPort", settings["listen_port"], document.Interface);
        if (settings["peers"] is JsonArray peers)
            foreach (var node in peers.OfType<JsonObject>())
            {
                var peer = document.AddPeer();
                Copy("PublicKey", node["public_key"], peer);
                Copy("PresharedKey", node["pre_shared_key"], peer);
                Copy("AllowedIPs", node["allowed_ips"], peer);
                Copy("PersistentKeepalive", node["persistent_keepalive_interval"], peer);
                string host = node["address"]?.ToString() ?? "";
                string port = node["port"]?.ToString() ?? "";
                if (host.Length > 0 || port.Length > 0)
                    peer["Endpoint"] = (host.Contains(':') ? "[" + host + "]" : host) + ":" + port;
            }
        if (document.Peers.Count == 0) document.AddPeer();
        return document;

        static void Copy(string name, JsonNode? node, Dictionary<string, string> fields)
        {
            if (node is JsonArray array) fields[name] = string.Join(", ", array.Select(x => x?.ToString() ?? ""));
            else if (node is not null) fields[name] = node.ToString();
        }
    }

    public static WireGuardIniResult Build(WireGuardIniDocument document, JsonObject? original = null, bool requireComplete = true)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var values = (JsonObject?)original?.DeepClone() ?? new JsonObject();
        foreach (string key in Managed) values.Remove(key);
        values.Remove("tag");
        values.Remove("detour");
        values["type"] = "wireguard";
        var iface = document.Interface;
        WarnUnsupported(iface, InterfaceFields, "[Interface]");
        if (Get(iface, "DNS").Length != 0)
        {
            var dns = new List<string>();
            foreach (string entry in Get(iface, "DNS").Split(',', StringSplitOptions.TrimEntries))
            {
                if (SingBoxRuntimePolicy.IsDnsAddress(entry))
                {
                    string address = IPAddress.Parse(entry).ToString();
                    if (!dns.Contains(address, StringComparer.Ordinal)) dns.Add(address);
                }
                else if (Uri.CheckHostName(entry) == UriHostNameType.Dns && entry.Any(char.IsAsciiLetter))
                    warnings.Add("[Interface] DNS search suffix is not supported; only DNS server IP addresses are imported.");
                else errors.Add("[Interface] DNS must contain valid unicast IPv4/IPv6 addresses (not loopback).");
            }
            if (dns.Count > 0) values[DnsMetadataField] = new JsonArray(dns.Select(ip => (JsonNode?)JsonValue.Create(ip)).ToArray());
            if (dns.Count > 1) warnings.Add("[Interface] Multiple DNS server addresses are saved; the first is used as the primary DNS. Automatic fallback is not configured.");
        }

        PutKey(values, "private_key", Get(iface, "PrivateKey"), "[Interface] PrivateKey", required: true);
        if (requireComplete || Get(iface, "Address").Length > 0) values["address"] = Prefixes(Get(iface, "Address"), "[Interface] Address");
        PutNumber(values, "mtu", Get(iface, "MTU"), uint.MaxValue, "[Interface] MTU");
        PutNumber(values, "listen_port", Get(iface, "ListenPort"), ushort.MaxValue, "[Interface] ListenPort");

        var oldPeers = (original?["peers"] as JsonArray)?.OfType<JsonObject>().ToArray() ?? Array.Empty<JsonObject>();
        var peers = new JsonArray();
        var publicKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < document.Peers.Count; i++)
        {
            var fields = document.Peers[i];
            string context = $"[Peer {i + 1}]";
            WarnUnsupported(fields, PeerFields, context);
            string publicKey = Get(fields, "PublicKey");
            if (publicKey.Length != 0 && !publicKeys.Add(publicKey))
                errors.Add(context + " PublicKey duplicates another peer.");

            // Preserve sing-box-only per-peer properties by stable public key, not list index.
            JsonObject? old = publicKey.Length == 0 ? null : oldPeers.FirstOrDefault(p => p["public_key"]?.ToString() == publicKey);
            var peer = (JsonObject?)old?.DeepClone() ?? new JsonObject();
            foreach (string key in ManagedPeer) peer.Remove(key);
            PutKey(peer, "public_key", publicKey, context + " PublicKey", required: true);
            PutKey(peer, "pre_shared_key", Get(fields, "PresharedKey"), context + " PresharedKey", required: false);
            if (requireComplete || Get(fields, "AllowedIPs").Length > 0) peer["allowed_ips"] = Prefixes(Get(fields, "AllowedIPs"), context + " AllowedIPs");
            string endpoint = Get(fields, "Endpoint");
            if (endpoint.Length > 0)
            {
                if (!TryEndpoint(endpoint, out string host, out ushort port))
                    errors.Add(context + " Endpoint must be host:port or [IPv6]:port (port 1–65535).");
                else
                {
                    peer["address"] = host;
                    peer["port"] = (int)port;
                }
            }
            string keepalive = Get(fields, "PersistentKeepalive");
            if (keepalive.Equals("off", StringComparison.OrdinalIgnoreCase)) keepalive = "0";
            PutNumber(peer, "persistent_keepalive_interval", keepalive, ushort.MaxValue, context + " PersistentKeepalive");
            peers.Add(peer);
        }
        if (requireComplete && peers.Count == 0) errors.Add("At least one [Peer] section is required.");
        if (oldPeers.Any(p => !publicKeys.Contains(p["public_key"]?.ToString() ?? "") &&
                              p.Any(kv => !ManagedPeer.Contains(kv.Key, StringComparer.Ordinal))))
            warnings.Add("A removed or re-keyed peer has sing-box-only properties. Those properties will not be transferred to another peer.");
        values["peers"] = peers;
        return new WireGuardIniResult(errors.Count == 0 ? values : null, errors.ToArray(), warnings.ToArray());

        void WarnUnsupported(Dictionary<string, string> fields, IReadOnlyList<string> supported, string context)
        {
            // Diagnostics must not include imported values (including malformed secret values).
            var unsupported = fields.Keys.Where(key => !supported.Contains(key, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (unsupported.Length == 0) return;
            string[] known = { "PreUp", "PostUp", "PreDown", "PostDown", "Table", "FwMark", "SaveConfig" };
            string names = string.Join(", ", known.Where(key => unsupported.Contains(key, StringComparer.OrdinalIgnoreCase)));
            if (names.Length > 0) names = " (" + names + ")";
            warnings.Add($"{context}: {unsupported.Length} unsupported INI parameter(s){names} will not be imported (scripts and extension options are never executed).");
        }

        void PutKey(JsonObject target, string name, string value, string caption, bool required)
        {
            if (value.Length == 0 && (!required || !requireComplete)) return;
            Span<byte> decoded = stackalloc byte[32];
            if (value.Length != 44 || !Convert.TryFromBase64String(value, decoded, out int size) || size != 32 ||
                !Convert.ToBase64String(decoded).Equals(value, StringComparison.Ordinal))
                errors.Add(caption + " must be a base64-encoded 32-byte WireGuard key.");
            else target[name] = value;
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(decoded);
        }

        void PutNumber(JsonObject target, string name, string value, uint max, string caption)
        {
            if (value.Length == 0) return;
            if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) || number > max)
                errors.Add(caption + $" must be an integer from 0 to {max}.");
            else target[name] = number;
        }

        JsonArray Prefixes(string input, string caption)
        {
            var result = new JsonArray();
            foreach (var entry in input.Split(','))
            {
                string prefix = entry.Trim();
                if (!TryPrefix(prefix, out string normalized))
                    errors.Add(caption + " must contain a comma-separated list of valid IPv4/IPv6 addresses or CIDRs.");
                else result.Add((JsonNode?)JsonValue.Create(normalized));
            }
            return result;
        }
    }

    public static IReadOnlyList<string> ReadDnsServers(JsonObject settings)
    {
        if (!settings.TryGetPropertyValue(DnsMetadataField, out var metadata)) return Array.Empty<string>();
        if (settings["type"]?.ToString() != "wireguard" || metadata is not JsonArray array ||
            array.Any(item => item is not JsonValue scalar || !scalar.TryGetValue<string>(out string? ip) || !SingBoxRuntimePolicy.IsDnsAddress(ip)))
            throw new InvalidOperationException("Invalid WireGuard DNS metadata: expected an array of unicast DNS IP addresses.");
        return array.Select(item => IPAddress.Parse(item!.GetValue<string>()).ToString()).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static string Get(Dictionary<string, string> fields, string name) =>
        fields.TryGetValue(name, out string? value) ? value.Trim() : "";

    private static bool TryPrefix(string value, out string normalized)
    {
        normalized = "";
        string[] parts = value.Split('/');
        if (parts.Length > 2 || parts[0].Contains('%') || !IPAddress.TryParse(parts[0], out var address)) return false;
        if (address.AddressFamily == AddressFamily.InterNetwork && parts[0] != address.ToString()) return false;
        int max = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        int length = max;
        if (parts.Length == 2 && (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out length) || length < 0 || length > max))
            return false;
        // Don't mask host bits: interface Address is a host address with prefix.
        normalized = parts[0] + "/" + length.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryEndpoint(string value, out string host, out ushort port)
    {
        host = "";
        port = 0;
        int colon = value.LastIndexOf(':');
        if (colon < 1 || !ushort.TryParse(value[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port) || port == 0)
            return false;
        host = value[..colon];
        if (host.StartsWith("[", StringComparison.Ordinal) && host.EndsWith("]", StringComparison.Ordinal))
        {
            host = host[1..^1];
            return !host.Contains('%') && IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6;
        }
        return !host.Contains(':') && !host.Any(char.IsWhiteSpace) &&
               Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4;
    }
}
