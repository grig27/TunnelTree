using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TunnelTree.Core;
using TunnelTree.App.Models;
using TunnelTree.App.Services;

// Standalone assertions without a test framework/NuGet dependencies or network access.
int passed = 0;
TunnelTree.App.Localization.LocalizationService.Apply("en");
Check(!JsonSerializer.IsReflectionEnabledByDefault, "Runtime JSON reflection disabled (NativeAOT regression guard)");
Check(TunnelTree.App.Diagnostics.NativeAotCheck.CheckSettingsRoundTrip(), "NativeAOT self-check: settings JSON round-trip");
if (args.Contains("--r042-download", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R042Tests.Download(Check);
    return;
}
if (args.Contains("--r031", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R031Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R031 assertions");
    return;
}
if (args.Contains("--r029", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R029Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R029 assertions");
    return;
}
if (args.Contains("--r027", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R027Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R027 assertions");
    return;
}
if (args.Contains("--r026", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R026Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R026 assertions");
    return;
}
if (args.Contains("--r025", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R025Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R025 assertions");
    return;
}
if (args.Contains("--r023", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R023Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R023 assertions");
    return;
}
if (args.Contains("--r022", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R022Tests.Run(Check);
    Console.WriteLine($"PASS: {passed} R022 assertions");
    return;
}
if (args.Contains("--wireguard-ini", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.WireGuardIniTests.Run(Check);
    Console.WriteLine($"PASS: {passed} WireGuard INI assertions");
    return;
}

using var stream = typeof(SchemaEditorModel).Assembly.GetManifestResourceStream("TunnelTree.SingBox.Schema.json")!;
using var document = JsonDocument.Parse(stream);
var model = new SchemaEditorModel(document.RootElement);
if (args.Contains("--r021", StringComparer.Ordinal))
{
    TunnelTree.Schema.Tests.R021Tests.Run(Check, model);
    Console.WriteLine($"PASS: {passed} R021 assertions");
    return;
}
var endpoints = model.GetVariants("endpoints");
var inbounds = model.GetVariants("inbounds");
var outbounds = model.GetVariants("outbounds");
Check(endpoints.Count == 11 && inbounds.Count == 21 && outbounds.Count == 22, "Variants in pinned baseline, including Snell versions");
Check(inbounds.Count(v => v.Protocol == "snell") == 2 && outbounds.Count(v => v.Protocol == "snell") == 2, "Snell variants remain separate");
foreach (string protocol in new[] { "ikev2-client", "ikev2-server", "masque-client", "masque-server", "sstp-client", "sstp-server" })
    Check(endpoints.Any(v => v.Protocol == protocol), $"New endpoint: {protocol}");
Check(inbounds.Any(v => v.Protocol == "tailcat") && outbounds.Any(v => v.Protocol == "tailcat"), "Tailcat inbound/outbound");
var wg = model.GetFields(endpoints.Single(v => v.Protocol == "wireguard").Schema);
var oc = model.GetFields(endpoints.Single(v => v.Protocol == "openconnect").Schema);
Check(wg.Count == 36 && oc.Count == 66, "WireGuard/OpenConnect properties");
var type = wg.Single(f => f.Name == "type");
Check(type.Required && type.Kind == SchemaEditorKind.Constant, "Required constant type");
Check(model.TryParse(type, "\"wireguard\"", out _, out _) && !model.TryParse(type, "\"openconnect\"", out _, out _), "Fixed discriminator");
var mtu = wg.Single(f => f.Name == "mtu");
Check(mtu.Kind == SchemaEditorKind.Number, "Number editor");
Check(model.TryParse(mtu, "1420", out var number, out _) && number!.ToJsonString() == "1420", "Integer serialized as number");
Check(!model.TryParse(mtu, "-1", out _, out _) && !model.TryParse(mtu, "1.5", out _, out _) && !model.TryParse(mtu, "4294967296", out _, out _), "Integer and range checks");
var enabled = wg.Single(f => f.Name == "system");
Check(enabled.Kind == SchemaEditorKind.Boolean && model.TryParse(enabled, "false", out var boolean, out _) && boolean!.ToJsonString() == "false", "Boolean false preserved");
var draft = new SchemaFieldDraft(enabled);
Check(!draft.Included && draft.Text == "false", "Optional boolean initially absent");
draft.Included = true; draft.Text = "true"; draft.Reset();
Check(!draft.Included && draft.Text == "false", "Reset restores absence");
var address = wg.Single(f => f.Name == "address");
Check(address.Kind == SchemaEditorKind.Json && model.TryParse(address, "\"10.0.0.2/32\"", out _, out _) && model.TryParse(address, "[\"10.0.0.2/32\"]", out _, out _), "String-or-array union");
Check(!model.TryParse(address, "{}", out _, out _) && !model.TryParse(address, "[", out _, out _), "Union kind and JSON syntax");
var peers = wg.Single(f => f.Name == "peers");
Check(peers.Kind == SchemaEditorKind.Json && model.TryParse(peers, "[]", out _, out _) && !model.TryParse(peers, "{}", out _, out _), "Array fallback");
var flavor = oc.Single(f => f.Name == "flavor");
Check(flavor.Kind == SchemaEditorKind.Enumeration && SchemaEditorModel.GetChoices(flavor).Count == 6, "OpenConnect flavors");
Check(model.TryParse(flavor, "\"anyconnect\"", out _, out _) && !model.TryParse(flavor, "\"unknown\"", out _, out _), "Enum validation");
var tls = oc.Single(f => f.Name == "tls");
Check(tls.Kind == SchemaEditorKind.Json && model.TryParse(tls, "{}", out _, out _) && !model.TryParse(tls, "[]", out _, out _), "Local reference resolved to object");
var ru = SchemaPresentationCatalog.LoadBundled("ru-RU");
var en = SchemaPresentationCatalog.LoadBundled("en-US");
Check(ru.ResolveField("address", "endpoints", "wireguard").Title == "Локальные IP-адреса туннеля", "Context localization");
Check(ru.ResolveField("address").Title == "Адрес" && en.ResolveField("address").Title == "Address", "Common localization");
Check(ru.ResolveField("address", "endpoints", "wireguard", "peers[].address").Title == "Адрес сервера пира", "Nested localization path");
Check(ru.ResolveField("private_key", "endpoints", "wireguard").Sensitive && ru.ResolveField("password").Sensitive, "Sensitive metadata");
Check(ru.ResolveProtocolTitle("endpoints", "ikev2-client") == "IKEv2/IPsec (клиент)" &&
    en.ResolveProtocolTitle("endpoints", "sstp-server") == "SSTP (server)", "New endpoint localization");
Check(ru.ResolveField("on_demand").Title == "По требованию", "On-demand localization");
Check(ru.ResolveField("future_field").Title == "future_field", "Unknown field fallback");
passed += TunnelTree.Schema.Tests.VpnModelTests.Run(Check);
passed += TunnelTree.Schema.Tests.R012Tests.Run(Check);
passed += TunnelTree.Schema.Tests.SingBoxConfigBuilderTests.Run(Check);
passed += TunnelTree.Schema.Tests.SingBoxProcessManagerTests.Run(Check);
TunnelTree.Schema.Tests.RegressionTests.Run(Check, model);
TunnelTree.Schema.Tests.WireGuardIniTests.Run(Check);
TunnelTree.Schema.Tests.R021Tests.Run(Check, model);
TunnelTree.Schema.Tests.R022Tests.Run(Check);
TunnelTree.Schema.Tests.R023Tests.Run(Check);
TunnelTree.Schema.Tests.R025Tests.Run(Check);
TunnelTree.Schema.Tests.R026Tests.Run(Check);
TunnelTree.Schema.Tests.R027Tests.Run(Check);
TunnelTree.Schema.Tests.R029Tests.Run(Check);
TunnelTree.Schema.Tests.R030Tests.Run(Check);
TunnelTree.Schema.Tests.R031Tests.Run(Check);
TunnelTree.Schema.Tests.R032Tests.Run(Check);
TunnelTree.Schema.Tests.R033Tests.Run(Check);
TunnelTree.Schema.Tests.R034Tests.Run(Check);
TunnelTree.Schema.Tests.R042Tests.Run(Check);
TunnelTree.Schema.Tests.R045Tests.Run(Check);
Console.WriteLine($"PASS: {passed} schema and presentation assertions");

void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException($"FAIL: {name}");
    passed++;
    Console.WriteLine($"PASS: {name}");
}
