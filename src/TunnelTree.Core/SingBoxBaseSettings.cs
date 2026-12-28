using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

public enum LocalProxyType
{
    Socks,
    Http,
    Mixed
}

public sealed class LoggingSettings
{
    public bool Enabled { get; }
    public string? Level { get; }
    public bool Timestamp { get; }
    public string? Output { get; }

    public LoggingSettings(bool enabled = false, string? level = null, bool timestamp = false, string? output = null)
    {
        Enabled = enabled;
        Level = level;
        Timestamp = timestamp;
        Output = output;
    }
}

public sealed class LocalProxySettings
{
    public bool Enabled { get; }
    public LocalProxyType Type { get; }
    public string ListenAddress { get; }
    public int ListenPort { get; }

    public LocalProxySettings(bool enabled = false, LocalProxyType type = LocalProxyType.Mixed, string? listenAddress = null, int? listenPort = null)
    {
        Enabled = enabled;
        Type = type;
        ListenAddress = string.IsNullOrWhiteSpace(listenAddress) ? "127.0.0.1" : listenAddress!;
        ListenPort = listenPort ?? 2080;
    }
}

public sealed class SystemProxySettings
{
    public bool Enabled { get; }

    public SystemProxySettings(bool enabled = false)
    {
        Enabled = enabled;
    }
}

public enum PrimaryDnsMode { DefaultExit, Direct, System }

public sealed class TunSettings
{
    public bool Enabled { get; }
    public string? InterfaceName { get; }
    public IReadOnlyList<string> Address { get; }
    public int? Mtu { get; }
    public bool AutoRoute { get; }
    public bool StrictRoute { get; }
    public string DnsServer { get; }
    public string BootstrapDnsServer { get; }
    public PrimaryDnsMode DnsMode { get; }
    public bool BootstrapDnsAutomatic { get; }
    public bool MonitorSystemDns { get; }

    public TunSettings(bool enabled = false, string? interfaceName = null, IReadOnlyList<string>? address = null, int? mtu = null, bool autoRoute = false, bool strictRoute = false, string? dnsServer = null, string? bootstrapDnsServer = null, PrimaryDnsMode dnsMode = PrimaryDnsMode.DefaultExit,
        bool bootstrapDnsAutomatic = false, bool monitorSystemDns = true)
    {
        Enabled = enabled;
        InterfaceName = interfaceName;
        Address = address is null ? Array.Empty<string>() : System.Linq.Enumerable.ToArray(address);
        Mtu = mtu;
        AutoRoute = autoRoute;
        StrictRoute = strictRoute;
        DnsServer = dnsServer ?? "1.1.1.1";
        BootstrapDnsServer = bootstrapDnsServer ?? "1.1.1.1";
        if (!Enum.IsDefined(dnsMode)) throw new ArgumentException("Unknown DNS mode.");
        DnsMode = dnsMode;
        BootstrapDnsAutomatic = bootstrapDnsAutomatic;
        MonitorSystemDns = monitorSystemDns;
    }
}

/// <summary>
/// Base sing-box configuration fields that are not part of any single VPN connection:
/// log, dns, inbounds, outbounds, route and experimental sections.
/// These are stored verbatim as JsonObject and merged by <see cref="SingBoxConfigBuilder"/>.
/// </summary>
public sealed class SingBoxBaseSettings
{
    public LoggingSettings? Logging { get; }
    public LocalProxySettings? LocalProxy { get; }
    public SystemProxySettings? SystemProxy { get; }
    public TunSettings? Tun { get; }

    public JsonObject? Log { get; }
    public JsonObject? Dns { get; }
    public JsonArray? Inbounds { get; }
    public JsonArray? Outbounds { get; }
    public JsonObject? Route { get; }
    public JsonObject? Experimental { get; }

    public SingBoxBaseSettings(
        LoggingSettings? logging = null,
        LocalProxySettings? localProxy = null,
        SystemProxySettings? systemProxy = null,
        TunSettings? tun = null,
        JsonObject? log = null,
        JsonObject? dns = null,
        JsonArray? inbounds = null,
        JsonArray? outbounds = null,
        JsonObject? route = null,
        JsonObject? experimental = null)
    {
        Logging = logging;
        LocalProxy = localProxy;
        SystemProxy = systemProxy;
        Tun = tun;
        Log = log?.DeepClone() as JsonObject;
        Dns = dns?.DeepClone() as JsonObject;
        Inbounds = inbounds?.DeepClone() as JsonArray;
        Outbounds = outbounds?.DeepClone() as JsonArray;
        Route = route?.DeepClone() as JsonObject;
        Experimental = experimental?.DeepClone() as JsonObject;
    }

    public SingBoxBaseSettings WithTun(TunSettings tun) => new(Logging, LocalProxy, SystemProxy, tun,
        Log, Dns, Inbounds, Outbounds, Route, Experimental);

    public JsonObject WriteJson()
    {
        var json = new JsonObject();
        if (Logging is { } log) json["logging"] = new JsonObject { ["enabled"] = log.Enabled, ["level"] = log.Level, ["timestamp"] = log.Timestamp, ["output"] = log.Output };
        if (LocalProxy is { } proxy) json["localProxy"] = new JsonObject { ["enabled"] = proxy.Enabled, ["type"] = proxy.Type.ToString(), ["listenAddress"] = proxy.ListenAddress, ["listenPort"] = proxy.ListenPort };
        if (SystemProxy is { } system) json["systemProxy"] = new JsonObject { ["enabled"] = system.Enabled };
        if (Tun is { } tun)
        {
            var addresses = new JsonArray();
            // Add(JsonNode) avoids the reflection-based generic Add<T> overload under NativeAOT.
            foreach (var address in tun.Address) addresses.Add((JsonNode?)JsonValue.Create(address));
            json["tun"] = new JsonObject { ["enabled"] = tun.Enabled, ["interfaceName"] = tun.InterfaceName, ["address"] = addresses,
                ["mtu"] = tun.Mtu is int mtu ? JsonValue.Create(mtu) : null, ["autoRoute"] = tun.AutoRoute, ["strictRoute"] = tun.StrictRoute, ["dnsServer"] = tun.DnsServer, ["bootstrapDnsServer"] = tun.BootstrapDnsServer,
                ["dnsMode"] = tun.DnsMode.ToString(), ["bootstrapDnsAutomatic"] = tun.BootstrapDnsAutomatic, ["monitorSystemDns"] = tun.MonitorSystemDns };
        }
        if (Log is not null) json["log"] = Log.DeepClone();
        if (Dns is not null) json["dns"] = Dns.DeepClone();
        if (Inbounds is not null) json["inbounds"] = Inbounds.DeepClone();
        if (Outbounds is not null) json["outbounds"] = Outbounds.DeepClone();
        if (Route is not null) json["route"] = Route.DeepClone();
        if (Experimental is not null) json["experimental"] = Experimental.DeepClone();
        return json;
    }

    public static SingBoxBaseSettingsReadResult TryRead(JsonObject? json, string? sourcePath = null)
    {
        var errors = new List<VpnProfileValidationError>();
        if (json is null)
        {
            errors.Add(new VpnProfileValidationError("InvalidDocument", "SingBox base settings document is not a JSON object.", sourcePath ?? ""));
            return new SingBoxBaseSettingsReadResult(null, errors.ToImmutableArray(), false);
        }

        JsonObject? log = null, dns = null, route = null, experimental = null;
        JsonArray? inbounds = null, outbounds = null;

        if (json.TryGetPropertyValue("log", out var logValue) && logValue is JsonObject logObject)
            log = logObject.DeepClone() as JsonObject;
        if (json.TryGetPropertyValue("dns", out var dnsValue) && dnsValue is JsonObject dnsObject)
            dns = dnsObject.DeepClone() as JsonObject;
        if (json.TryGetPropertyValue("inbounds", out var inboundsValue) && inboundsValue is JsonArray inboundsArray)
            inbounds = inboundsArray.DeepClone() as JsonArray;
        if (json.TryGetPropertyValue("outbounds", out var outboundsValue) && outboundsValue is JsonArray outboundsArray)
            outbounds = outboundsArray.DeepClone() as JsonArray;
        if (json.TryGetPropertyValue("route", out var routeValue) && routeValue is JsonObject routeObject)
            route = routeObject.DeepClone() as JsonObject;
        if (json.TryGetPropertyValue("experimental", out var experimentalValue) && experimentalValue is JsonObject experimentalObject)
            experimental = experimentalObject.DeepClone() as JsonObject;

        try
        {
            LoggingSettings? logging = json["logging"] is JsonObject l
                ? new LoggingSettings(l["enabled"]?.GetValue<bool>() ?? false, l["level"]?.GetValue<string>(), l["timestamp"]?.GetValue<bool>() ?? false, l["output"]?.GetValue<string>()) : null;
            LocalProxySettings? proxy = null;
            if (json["localProxy"] is JsonObject p)
            {
                var type = Enum.Parse<LocalProxyType>(p["type"]?.GetValue<string>() ?? "Mixed", true);
                if (!Enum.IsDefined(type)) throw new ArgumentException("Unknown local proxy type.");
                proxy = new LocalProxySettings(p["enabled"]?.GetValue<bool>() ?? false, type, p["listenAddress"]?.GetValue<string>(), p["listenPort"]?.GetValue<int>());
            }
            SystemProxySettings? system = json["systemProxy"] is JsonObject sp ? new SystemProxySettings(sp["enabled"]?.GetValue<bool>() ?? false) : null;
            TunSettings? tun = null;
            if (json["tun"] is JsonObject t)
            {
                var addresses = new List<string>();
                if (t["address"] is JsonArray items)
                    foreach (var item in items) addresses.Add(item?.GetValue<string>() ?? throw new ArgumentException("Invalid TUN address."));
                tun = new TunSettings(t["enabled"]?.GetValue<bool>() ?? false, t["interfaceName"]?.GetValue<string>(), addresses,
                    t["mtu"]?.GetValue<int>(), t["autoRoute"]?.GetValue<bool>() ?? false, t["strictRoute"]?.GetValue<bool>() ?? false, t["dnsServer"]?.GetValue<string>(), t["bootstrapDnsServer"]?.GetValue<string>(),
                    Enum.Parse<PrimaryDnsMode>(t["dnsMode"]?.GetValue<string>() ?? (t["dnsServer"] is null ? "System" : "DefaultExit"), true),
                    t["bootstrapDnsAutomatic"]?.GetValue<bool>() ?? (t["bootstrapDnsServer"] is null),
                    t["monitorSystemDns"]?.GetValue<bool>() ?? true);
            }
            foreach (var key in new[] { "logging", "localProxy", "systemProxy", "tun", "log", "dns", "route", "experimental" })
                if (json[key] is not null and not JsonObject) throw new ArgumentException($"'{key}' must be an object.");
            foreach (var key in new[] { "inbounds", "outbounds" })
                if (json[key] is not null and not JsonArray) throw new ArgumentException($"'{key}' must be an array.");
            return new(new SingBoxBaseSettings(logging, proxy, system, tun, log, dns, inbounds, outbounds, route, experimental), errors, true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            errors.Add(new("InvalidBaseSettings", ex.Message, sourcePath ?? ""));
            return new(null, errors, false);
        }
    }
}

public sealed record SingBoxBaseSettingsReadResult(
    SingBoxBaseSettings? Settings,
    IReadOnlyList<VpnProfileValidationError> Errors,
    bool Succeeded);
