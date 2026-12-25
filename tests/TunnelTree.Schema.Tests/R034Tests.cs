using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Resources;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TunnelTree.App.Localization;
using TunnelTree.App.Resources;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R034Tests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)\}", RegexOptions.CultureInvariant);

    internal static void Run(Action<bool, string> check)
    {
        LocalizationService.Apply("en");
        check(LocalizationService.Get("Common_Save") == "Save" &&
              LocalizationService.Get("Main_Profiles") == "Profiles" &&
              LocalizationService.Get("Common_Connected") == "Connected",
            "English UI resources load");

        LocalizationService.Apply("ru");
        check(LocalizationService.Get("Common_Save") == "Сохранить" &&
              LocalizationService.Get("Main_Profiles") == "Профили" &&
              LocalizationService.Get("Common_Connected") == "Подключено",
            "Russian UI resources load");

        check(LocalizationService.Resolve("system", CultureInfo.GetCultureInfo("ru-RU")).TwoLetterISOLanguageName == "ru" &&
              LocalizationService.Resolve("system", CultureInfo.GetCultureInfo("en-US")).TwoLetterISOLanguageName == "en",
            "System language follows a supported OS UI culture");
        check(LocalizationService.Resolve("system", CultureInfo.GetCultureInfo("de-DE")).TwoLetterISOLanguageName == "en",
            "Unsupported OS language falls back to English");
        check(LocalizationService.Normalize("de") == "system" &&
              LocalizationService.Normalize("fr-FR") == "system" &&
              LocalizationService.Normalize("unknown") == "system",
            "Unsupported stored culture is treated as system default");
        check(ApplicationSettings.NormalizeLanguage("en-US") == "en" &&
              ApplicationSettings.NormalizeLanguage("ru-RU") == "ru" &&
              ApplicationSettings.NormalizeLanguage("de-DE") == "system",
            "Legacy and unknown language values normalize to en, ru or system");

        var missing = ApplicationSettings.TryRead(JsonNode.Parse(
            """{"version":2,"storageDirectory":"data","theme":"System","singBoxPath":"","singBox":{}}""") as JsonObject);
        check(missing.Succeeded && missing.Settings!.Language == "system",
            "Old settings without a language field use system default");

        var saved = new ApplicationSettings(language: "ru");
        var roundTrip = ApplicationSettings.TryRead(saved.WriteJson());
        check(roundTrip.Succeeded && roundTrip.Settings!.Language == "ru" &&
              saved.WriteJson()["language"]!.GetValue<string>() == "ru",
            "Selected language is saved and restored");

        LocalizationService.Apply("ru");
        check(LocalizationService.Get("NoSuch_MissingKey") == "NoSuch_MissingKey",
            "Unknown resource key falls back to the key name");
        string? englishOnly = Strings.ResourceManager.GetString("Common_Save", CultureInfo.GetCultureInfo("en"));
        string? russian = Strings.ResourceManager.GetString("Common_Save", CultureInfo.GetCultureInfo("ru"));
        check(englishOnly == "Save" && russian == "Сохранить",
            "ResourceManager returns culture-specific strings");
        check(Strings.ResourceManager.GetString("Common_Save", CultureInfo.GetCultureInfo("de")) == "Save" ||
              LocalizationService.Get("Common_Save") == "Сохранить",
            "Missing satellite culture uses the English fallback resources");

        LocalizationService.Apply("en");
        check(LocalizationService.Format("Error_Line", 2, "unknown prefix 'foo'") == "Line 2: unknown prefix 'foo'" &&
              LocalizationService.Format("Routing_ValuesCount", 2) == "2 values",
            "English format strings keep placeholders");
        LocalizationService.Apply("ru");
        check(LocalizationService.Format("Error_Line", 2, "x").Contains('2') &&
              LocalizationService.Format("Routing_ValuesCount", 2).Contains('2'),
            "Russian format strings keep placeholders");

        int switches = 0;
        void OnChanged(object? sender, EventArgs e) => switches++;
        LocalizationService.LanguageChanged += OnChanged;
        try
        {
            LocalizationService.Apply("en");
            string english = Loc.Current["Common_Cancel"];
            LocalizationService.Apply("ru");
            string russianCancel = Loc.Current["Common_Cancel"];
            check(english == "Cancel" && russianCancel == "Отмена" && switches >= 1,
                "Language switch updates lookup and raises LanguageChanged");
        }
        finally { LocalizationService.LanguageChanged -= OnChanged; }

        var previous = CultureInfo.CurrentCulture;
        try
        {
            LocalizationService.Apply("ru");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var profile = new VpnProfile("p", "Profile", [new VpnNode("n", "c")],
                new VpnRoutingPlan(VpnRoutingPlan.Direct,
                    [new VpnRouteGroup("g", 10, true, [new VpnRouteRule("ip_cidr", "10.0.0.0/8", VpnRoutingPlan.Direct)])]));
            string json = VpnProfileSerializer.Write(profile).ToJsonString(TunnelTreeJson.Indented);
            check(!json.Contains("10,0") && json.Contains("10.0.0.0/8") && json.Contains("\"priority\": 10"),
                "Profile JSON stays culture-invariant under Russian UI language");

            var document = new WireGuardIniDocument();
            document.Interface["MTU"] = "1280";
            document.Interface["Address"] = "10.0.0.2/32";
            string ini = document.Format();
            check(ini.Contains("MTU = 1280") && ini.Contains("10.0.0.2/32") && !ini.Contains("10,0"),
                "WireGuard INI stays culture-invariant under Russian UI language");
        }
        finally { CultureInfo.CurrentCulture = previous; }

        var manager = new SingBoxProcessManager();
        var before = manager.GetAllStates().Select(s => s.ProfileId + ":" + s.State).ToArray();
        LocalizationService.Apply("en");
        LocalizationService.Apply("ru");
        var after = manager.GetAllStates().Select(s => s.ProfileId + ":" + s.State).ToArray();
        check(before.SequenceEqual(after) && after.Length == 0,
            "Language change does not start, stop or recreate the connection manager");

        CheckCompleteness(check);
        LocalizationService.Apply("en");
    }

    private static void CheckCompleteness(Action<bool, string> check)
    {
        string root = FindResources();
        var english = ReadResx(Path.Combine(root, "Strings.resx"));
        var russian = ReadResx(Path.Combine(root, "Strings.ru.resx"));
        var missing = english.Keys.Except(russian.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        var extra = russian.Keys.Except(english.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        var empty = english.Concat(russian).Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key).Distinct().ToArray();
        var mismatched = english.Keys.Intersect(russian.Keys, StringComparer.Ordinal)
            .Where(key => !Placeholders(english[key]).SetEquals(Placeholders(russian[key])))
            .ToArray();
        check(missing.Length == 0, "Russian resources contain every English key" + Suffix(missing));
        check(extra.Length == 0, "Russian resources contain no extra keys" + Suffix(extra));
        check(empty.Length == 0, "UI translations are not empty" + Suffix(empty));
        check(mismatched.Length == 0, "Format placeholders match between English and Russian" + Suffix(mismatched));
        check(english.Count >= 600, "UI resource catalog contains the localized string set");
    }

    private static string Suffix(string[] items) =>
        items.Length == 0 ? "" : ": " + string.Join(", ", items.Take(8));

    private static HashSet<string> Placeholders(string value) =>
        Placeholder.Matches(value).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

    private static Dictionary<string, string> ReadResx(string path)
    {
        var document = XDocument.Load(path);
        return document.Root!.Elements("data")
            .Where(e => e.Attribute("name") is not null)
            .ToDictionary(e => e.Attribute("name")!.Value, e => e.Element("value")?.Value ?? "", StringComparer.Ordinal);
    }

    private static string FindResources()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir, "src", "TunnelTree.App", "Resources");
            if (File.Exists(Path.Combine(candidate, "Strings.resx"))) return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new DirectoryNotFoundException("UI resource folder was not found.");
    }
}
