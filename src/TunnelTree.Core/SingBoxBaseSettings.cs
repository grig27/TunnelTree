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

public sealed class TunSettings
{
    public bool Enabled { get; }
    public string? InterfaceName { get; }
    public IReadOnlyList<string> Address { get; }
    public int? Mtu { get; }
    public bool AutoRoute { get; }
    public bool StrictRoute { get; }

    public TunSettings(bool enabled = false, string? interfaceName = null, IReadOnlyList<string>? address = null, int? mtu = null, bool autoRoute = false, bool strictRoute = false)
    {
        Enabled = enabled;
        InterfaceName = interfaceName;
        Address = address ?? Array.Empty<string>();
        Mtu = mtu;
        AutoRoute = autoRoute;
        StrictRoute = strictRoute;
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

    public JsonObject WriteJson()
    {
        var json = new JsonObject();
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

        var settings = new SingBoxBaseSettings(
            logging: null,
            localProxy: null,
            systemProxy: null,
            tun: null,
            log: log,
            dns: dns,
            inbounds: inbounds,
            outbounds: outbounds,
            route: route,
            experimental: experimental);
        return new SingBoxBaseSettingsReadResult(settings, errors.ToImmutableArray(), true);
    }
}

public sealed record SingBoxBaseSettingsReadResult(
    SingBoxBaseSettings? Settings,
    IReadOnlyList<VpnProfileValidationError> Errors,
    bool Succeeded);
