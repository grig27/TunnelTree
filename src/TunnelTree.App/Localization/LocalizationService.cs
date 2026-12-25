using System;
using System.Globalization;
using System.Resources;
using System.Threading;
using TunnelTree.App.Resources;

namespace TunnelTree.App.Localization;

/// <summary>Selects the UI language, applies culture and notifies listeners. Does not own VPN state.</summary>
public static class LocalizationService
{
    public const string System = "system";
    public const string English = "en";
    public const string Russian = "ru";

    private static readonly CultureInfo StartupUiCulture = CultureInfo.CurrentUICulture;
    private static readonly CultureInfo StartupCulture = CultureInfo.CurrentCulture;

    public static event EventHandler? LanguageChanged;

    public static string StoredLanguage { get; private set; } = System;
    public static CultureInfo UiCulture { get; private set; } = CultureInfo.GetCultureInfo(English);
    public static string SchemaLanguage =>
        string.Equals(UiCulture.TwoLetterISOLanguageName, Russian, StringComparison.OrdinalIgnoreCase) ? "ru-RU" : "en-US";

    public static string[] SupportedStoredValues { get; } = [System, English, Russian];

    public static string Normalize(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return System;
        string value = stored.Trim();
        if (value.Equals(System, StringComparison.OrdinalIgnoreCase)) return System;
        if (value.Equals(English, StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("en-", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("en-US", StringComparison.OrdinalIgnoreCase))
            return English;
        if (value.Equals(Russian, StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("ru-", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("ru-RU", StringComparison.OrdinalIgnoreCase))
            return Russian;
        return System;
    }

    public static CultureInfo Resolve(string? stored, CultureInfo? systemUiCulture = null)
    {
        string normalized = Normalize(stored);
        if (normalized == English) return CultureInfo.GetCultureInfo(English);
        if (normalized == Russian) return CultureInfo.GetCultureInfo(Russian);
        CultureInfo system = systemUiCulture ?? StartupUiCulture;
        return IsSupportedUiCulture(system) ? CultureInfo.GetCultureInfo(system.TwoLetterISOLanguageName) : CultureInfo.GetCultureInfo(English);
    }

    public static bool IsSupportedUiCulture(CultureInfo culture) =>
        culture.TwoLetterISOLanguageName is English or Russian;

    public static void Apply(string? stored)
    {
        string normalized = Normalize(stored);
        CultureInfo culture = Resolve(normalized);
        bool changed = !string.Equals(StoredLanguage, normalized, StringComparison.Ordinal) ||
                       !Equals(UiCulture, culture);
        StoredLanguage = normalized;
        UiCulture = culture;
        Strings.Culture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Loc.Current.Refresh();
        if (changed) LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string Get(string key)
    {
        string? value = Strings.ResourceManager.GetString(key, UiCulture);
        if (!string.IsNullOrEmpty(value)) return value;
        value = Strings.ResourceManager.GetString(key, CultureInfo.GetCultureInfo(English));
        return string.IsNullOrEmpty(value) ? key : value;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    public static ResourceManager Resources => Strings.ResourceManager;

    internal static CultureInfo OriginalUiCulture => StartupUiCulture;
    internal static CultureInfo OriginalCulture => StartupCulture;
}
