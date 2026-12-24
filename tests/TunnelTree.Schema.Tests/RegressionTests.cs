using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.App.Models;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class RegressionTests
{
    public static void Run(Action<bool, string> check, SchemaEditorModel schema)
    {
        var connection = new VpnConnection("random-id", "Test", "endpoint", new JsonObject { ["type"] = "wireguard" });
        var profile = new VpnProfile("profile", "Test", new[] { new VpnNode("node", connection.Id) });
        check(profile.Validate(new HashSet<string>()).Any(e => e.Code == "MissingConnectionReference"), "Empty catalog never accepts demo ID");
        check(new VpnProfile("x", "x", new[] { new VpnNode("node", "conn-wg") }).Validate(new HashSet<string>()).Count > 0, "Demo ID has no special treatment");
        check(VpnProfileSerializer.TryRead(VpnProfileSerializer.Write(profile)).Succeeded, "Standalone read does not invent a catalog");
        connection.Settings!["type"] = "direct";
        check(connection.Settings!["type"]!.GetValue<string>() == "wireguard", "Returned settings cannot mutate stored connection");
        var field = schema.GetFields(schema.GetVariants("endpoints").First(v => v.Protocol == "openconnect").Schema).First(f => f.Name == "server");
        var draft = new SchemaFieldDraft(field);
        draft.LoadValue(JsonValue.Create("https://example.invalid"));
        check(draft.Text == "https://example.invalid" && schema.TryParse(field, draft.Text, out var value, out _) &&
            value!.GetValue<string>() == "https://example.invalid", "String editor round-trip does not add quotes");

        var baseSettings = new SingBoxBaseSettings(new LoggingSettings(true, "debug", true), new LocalProxySettings(true, LocalProxyType.Socks, "127.0.0.1", 1081),
            new SystemProxySettings(false), new TunSettings(true, "tun1", new[] { "fd00::1/64" }, 1400, true, true));
        var settings = new ApplicationSettings("data-test", "en-US", "Dark", "engine/sing-box.exe", baseSettings);
        var read = ApplicationSettings.TryRead(settings.WriteJson());
        check(read.Succeeded && read.Settings!.BaseSettings.LocalProxy!.ListenPort == 1081 && read.Settings.BaseSettings.Logging!.Level == "debug" &&
            read.Settings.BaseSettings.Tun!.Mtu == 1400 && read.Settings.BaseSettings.Tun.Address.SequenceEqual(new[] { "fd00::1/64" }) && read.Settings.Theme == "Dark" && read.Settings.Language == "en-US" &&
            read.Settings.SingBoxPath == "engine/sing-box.exe", "Typed application settings round-trip");
        check(!settings.WriteJson().ContainsKey("connections"), "Settings do not duplicate catalog");
        var directory = Path.Combine(Path.GetTempPath(), "TunnelTree-regression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            ApplicationSettingsStorage.Save(settings, path);
            var savedSettings = ApplicationSettingsStorage.Load(path);
            check(savedSettings.Succeeded && savedSettings.Settings!.SingBoxPath == settings.SingBoxPath &&
                savedSettings.Settings.BaseSettings.Tun!.Address.SequenceEqual(new[] { "fd00::1/64" }),
                "Settings save/load retains engine path and TUN addresses without JSON reflection");
            ApplicationSettingsStorage.Save(new ApplicationSettings("second"), path);
            check(ApplicationSettingsStorage.Load(path).Settings!.StorageDirectory == "second", "Latest settings are saved");
            File.WriteAllText(path, "{broken");
            check(ApplicationSettingsStorage.Load(path).Settings!.StorageDirectory == "data-test", "Backup contains previous complete revision");
            ApplicationSettingsStorage.Save(settings, path);
            check(ApplicationSettingsStorage.Load(path + ".bak").Settings!.StorageDirectory == "data-test", "Recovery does not overwrite good backup with corrupt primary");
        }
        finally { Directory.Delete(directory, true); }

        var dict = new Dictionary<string, VpnConnection> { [connection.Id] = connection };
        check(Throws(() => SingBoxConfigBuilder.Build(new VpnProfile("empty", "Empty"), dict, baseSettings), "EmptyProfile"), "Empty profile cannot generate implicit direct route");
        var duplicate = new VpnProfile("dup", "Duplicate", new[] { new VpnNode("same", connection.Id, new[] { new VpnNode("same", connection.Id) }) });
        check(Throws(() => SingBoxConfigBuilder.Build(duplicate, dict, baseSettings), "DuplicateNodeId"), "Builder rejects duplicate node ID before walking");
        var badSystem = new VpnConnection("sys", "System", "endpoints", new JsonObject { ["type"] = "wireguard", ["system"] = true });
        var systemProfile = new VpnProfile("s", "s", new[] { new VpnNode("s", "sys") });
        var runtime = SingBoxConfigBuilder.Build(systemProfile, new Dictionary<string, VpnConnection> { ["sys"] = badSystem }, SingBoxRuntimePolicy.CreateLoopbackOnlySettings(baseSettings));
        check(Throws(() => SingBoxRuntimePolicy.ValidateRuntimeConfig(runtime), "System-mode"), "Actual generated runtime rejects system endpoint");
        var secret = new JsonObject { ["password"] = "secret-123", ["nested"] = new JsonObject { ["preshared_key"] = "private-456" } };
        check(!SingBoxDiagnostics.Redact(secret)!.ToJsonString().Contains("secret-123") &&
            !SingBoxDiagnostics.CreateLogRedactor(secret)("failed private-456").Contains("private-456"), "Preview and log redact known credentials");
    }

    private static bool Throws(Action action, string code)
    {
        try { action(); return false; }
        catch (InvalidOperationException e) { return e.Message.Contains(code, StringComparison.Ordinal); }
    }
}
