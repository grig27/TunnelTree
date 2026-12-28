using System;
using System.Runtime.CompilerServices;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.App.Localization;
using TunnelTree.App.Services;
using TunnelTree.Core;

namespace TunnelTree.App.Diagnostics;

// Non-interactive check for the published executable. No user files or network access.
internal static class NativeAotCheck
{
    internal static int Run()
    {
        if (RuntimeFeature.IsDynamicCodeSupported) return 10;
        try
        {
            var target = VpnRoutingPlan.NodeTarget("node");
            var routing = new VpnRoutingPlan(target,
                [new VpnRouteGroup("test", 10, true,
                    [new VpnRouteRule("domain", "example.com", target)])]);
            var profile = new VpnProfile("profile", "Test", [new VpnNode("node", "connection")], routing, DnsQueryStrategy.Ipv4Only);
            string json = VpnProfileSerializer.Write(profile).ToJsonString(TunnelTreeJson.Indented);
            var result = VpnProfileSerializer.TryRead(JsonNode.Parse(json) as JsonObject);
            if (!result.Succeeded || result.Profile?.Routing?.FinalTarget != target ||
                result.Profile.Routing.Groups[0].Rules[0].Values != "example.com" ||
                result.Profile.DnsStrategy != DnsQueryStrategy.Ipv4Only)
                return 11;
            var legacy = VpnProfileSerializer.TryRead(JsonNode.Parse("""{"id":"legacy","name":"Legacy","nodes":[]}""") as JsonObject);
            if (!legacy.Succeeded || legacy.Profile?.DnsStrategy is not null)
                return 11;

            if (!CheckSettingsRoundTrip()) return 14;
            if (!CheckApplicationIdentity()) return 15;
            if (!CheckLocalization()) return 16;
            if (!EngineInstaller.IsPinnedVersion("sing-box version " + EnginePackage.Pinned.Version)) return 17;

            using var schema = SingBoxSchemaProvider.LoadBundled();
            if (!schema.RootElement.TryGetProperty("$defs", out _)) return 12;
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 13;
        }
    }

    internal static bool CheckApplicationIdentity()
    {
        // This runs inside the published native executable, not just managed tests.
        var identity = ApplicationJournal.BuildIdentity();
        return identity.StartsWith("TunnelTree ", StringComparison.Ordinal) &&
            !identity.StartsWith("TunnelTree unknown;", StringComparison.Ordinal) &&
            identity.Contains($"dynamic code={RuntimeFeature.IsDynamicCodeSupported}", StringComparison.Ordinal);
    }

    internal static bool CheckSettingsRoundTrip()
    {
        string[] addresses = ["172.19.0.1/30", "fd00::1/64"];
        var settings = new ApplicationSettings(singBoxPath: "engine/sing-box.exe",
            baseSettings: new SingBoxBaseSettings(tun: new TunSettings(address: addresses, dnsMode: PrimaryDnsMode.System, bootstrapDnsAutomatic: true)),
            tray: new TraySettings(false, true, true, false));
        string json = settings.WriteJson().ToJsonString(TunnelTreeJson.Indented);
        var read = ApplicationSettings.TryRead(JsonNode.Parse(json) as JsonObject);
        var legacy = ApplicationSettings.TryRead(JsonNode.Parse("""{"version":2,"storageDirectory":"data","singBox":{}}""") as JsonObject);
        return read.Succeeded && read.Settings?.SingBoxPath == settings.SingBoxPath &&
            read.Settings.BaseSettings.Tun!.Address.SequenceEqual(addresses) &&
            read.Settings.BaseSettings.Tun.DnsMode == PrimaryDnsMode.System && read.Settings.BaseSettings.Tun.BootstrapDnsAutomatic &&
            read.Settings.Tray.MinimizeToTray == false && read.Settings.Tray.StartMinimized &&
            legacy.Succeeded && legacy.Settings?.Tray.MinimizeToTray == true && legacy.Settings.Tray.CloseToTray &&
            !legacy.Settings.Tray.StartMinimized && !legacy.Settings.Tray.StartWithWindows &&
            legacy.Settings.Language == "system";
    }

    internal static bool CheckLocalization()
    {
        string previous = LocalizationService.StoredLanguage;
        try
        {
            LocalizationService.Apply("en");
            if (LocalizationService.Get("Common_Save") != "Save") return false;
            LocalizationService.Apply("ru");
            if (LocalizationService.Get("Common_Save") != "Сохранить") return false;
            var saved = new ApplicationSettings(language: "ru-RU");
            var read = ApplicationSettings.TryRead(saved.WriteJson());
            return read.Succeeded && read.Settings?.Language == "ru" &&
                   LocalizationService.Resolve("system", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))
                       .TwoLetterISOLanguageName == "en";
        }
        finally { LocalizationService.Apply(previous); }
    }
}
