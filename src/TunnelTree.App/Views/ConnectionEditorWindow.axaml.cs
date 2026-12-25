using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TunnelTree.App.Controls;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.App.Services;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

public partial class ConnectionEditorWindow : Window
{
    private readonly VpnConnection? _original;
    private readonly SchemaEditorModel? _model;
    private SchemaPresentationCatalog? _catalog;
    private readonly Dictionary<string, ConnectionEditDraft> _drafts = new(StringComparer.Ordinal);
    private IReadOnlyList<SchemaFieldDraft> _fields = Array.Empty<SchemaFieldDraft>();
    private ConnectionEditDraft? _draft;
    private VariantChoice? _choice;
    private TabItem? _activeTab;
    private bool _changing;
    private string _language = "ru-RU";
    private WireGuardEditor? _wireGuard;
    private static readonly JsonSerializerOptions Pretty = TunnelTree.Core.TunnelTreeJson.Indented;

    public ConnectionEditorWindow() => InitializeComponent();

    public ConnectionEditorWindow(VpnConnection? original, SchemaEditorModel model, string language, string source) : this()
    {
        _original = original;
        _language = language;
        _model = model;
        _catalog = SchemaPresentationCatalog.LoadBundled(language == "en-US" ? "en-US" : "ru-RU");
        SourceText.Text = source;
        NameBox.Text = original?.Name ?? "";
        SpecialTab.Header = "WireGuard";
        UniversalTab.Header = LocalizationService.Get("Editor_Universal");
        SectionBox.ItemsSource = new[] { "endpoints", "outbounds" };
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;
        _changing = true;
        SectionBox.SelectedItem = NormalizeSection(original?.Section);
        RefreshProtocols(initial: true);
        _changing = false;
        SectionBox.SelectionChanged += async (_, _) => await ChangeSectionAsync();
        ProtocolBox.SelectionChanged += async (_, _) => await ChangeProtocolAsync();
        ModeTabs.SelectionChanged += async (_, _) => await ChangeModeAsync();
        FilterBox.TextChanged += (_, _) => PropertyGrid.SetFilter(FilterBox.Text);
    }

    private static string NormalizeSection(string? section) => section is "outbound" or "outbounds" ? "outbounds" : "endpoints";
    private static bool IsWireGuard(SchemaVariant variant) => variant.Section == "endpoints" && variant.Protocol == "wireguard";

    private void RefreshProtocols(bool initial)
    {
        if (_model is null || _catalog is null || SectionBox.SelectedItem is not string section) return;
        var choices = _model.GetVariants(section).Select(v => new VariantChoice(v, _catalog.ResolveProtocolTitle(v.Section, v.Protocol))).ToArray();
        ProtocolBox.ItemsSource = choices;
        var settings = _original?.Settings;
        string? type = settings?["type"]?.ToString();
        string? version = settings?["version"]?.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact);
        ProtocolBox.SelectedItem = initial && _original is not null
            ? choices.FirstOrDefault(c => c.Variant.Protocol == type && (c.Variant.Version is null || c.Variant.Version == version))
            : choices.FirstOrDefault();
        LoadSelected();
    }

    private async Task ChangeSectionAsync()
    {
        if (_changing || SectionBox.SelectedItem is not string section) return;
        _changing = true;
        try
        {
            if (!await CaptureAsync(false))
            {
                SectionBox.SelectedItem = _draft?.Variant.Section ?? NormalizeSection(_original?.Section);
                return;
            }
            RefreshProtocols(false);
        }
        finally { _changing = false; }
    }

    private async Task ChangeProtocolAsync()
    {
        if (_changing || Equals(ProtocolBox.SelectedItem, _choice)) return;
        _changing = true;
        try
        {
            if (!await CaptureAsync(false)) { ProtocolBox.SelectedItem = _choice; return; }
            LoadSelected();
        }
        finally { _changing = false; }
    }

    private async Task ChangeModeAsync()
    {
        if (_changing || ModeTabs.SelectedItem is not TabItem next || next == _activeTab) return;
        _changing = true;
        try
        {
            if (!await CaptureAsync(false)) { ModeTabs.SelectedItem = _activeTab; return; }
            LoadMode(next);
        }
        finally { _changing = false; }
    }

    private void LoadSelected()
    {
        _choice = ProtocolBox.SelectedItem as VariantChoice;
        _draft = null;
        if (_choice is null || _model is null || _catalog is null)
        {
            ModeTabs.IsVisible = false;
            FilterBox.IsVisible = false;
            OkButton.IsEnabled = false;
            ErrorText.Text = LocalizationService.Get("Error_SelectProtocol");
            return;
        }
        var variant = _choice.Variant;
        if (!_drafts.TryGetValue(variant.Id, out _draft))
        {
            var original = _original?.Settings;
            bool matches = original is not null && NormalizeSection(_original?.Section) == variant.Section &&
                original["type"]?.ToString() == variant.Protocol && (variant.Version is null || original["version"]?.ToJsonString(TunnelTree.Core.TunnelTreeJson.Compact) == variant.Version);
            _draft = new ConnectionEditDraft(_model, variant, matches ? original : null);
            _drafts.Add(variant.Id, _draft);
        }
        ModeTabs.IsVisible = true;
        OkButton.IsEnabled = true;
        SpecialTab.IsVisible = IsWireGuard(variant);
        LoadMode(SpecialTab.IsVisible ? SpecialTab : UniversalTab);
    }

    private void LoadMode(TabItem next)
    {
        if (_draft is null || _model is null || _catalog is null) return;
        _activeTab = next;
        ModeTabs.SelectedItem = next;
        FilterBox.IsVisible = next == UniversalTab;
        ErrorText.Text = "";
        if (next == SpecialTab)
        {
            _wireGuard = new WireGuardEditor(_draft.Values, _language);
            WireGuardHost.Content = _wireGuard;
        }
        else if (next == UniversalTab)
        {
            _fields = _draft.CreateFields();
            PropertyGrid.Load(_model, _draft.Variant, _fields, _catalog);
        }
        else if (next == JsonTab) JsonBox.Text = _draft.Values.ToJsonString(Pretty);
    }

    private async Task<bool> CaptureAsync(bool complete)
    {
        if (_draft is null) return true;
        string error;
        bool success;
        if (_activeTab == SpecialTab && _wireGuard is not null)
        {
            if (!_wireGuard.IsDirty && !complete) return true;
            var result = _wireGuard.Validate(complete);
            _wireGuard.ShowDiagnostics(result);
            if (!result.Succeeded)
            {
                ErrorText.Text = LocalizationService.Get("Error_WireGuardInvalid");
                return false;
            }
            if (result.Warnings.Count > 0)
            {
                // Commit only after explicit acceptance; options not representable in JSON are never silently dropped.
                ErrorText.Text = string.Join(Environment.NewLine, result.Warnings);
                var confirm = new ConfirmWindow("WireGuard", LocalizationService.Get("Dialog_WireGuardIniSkip"));
                confirm.Height = 200;
                if (await confirm.ShowDialogAndGetResult(this) != true) return false;
            }
            success = _draft.TryApplyValues(_wireGuard.IsDirty ? result.Settings! : _draft.Values, complete, out error);
        }
        else if (_activeTab == JsonTab) success = _draft.TryApplyJson(JsonBox.Text, complete, out error);
        else success = _draft.TryApplyFields(_fields, complete, out error);
        if (!success) { ErrorText.Text = error; return false; }
        if (complete && IsWireGuard(_draft.Variant))
        {
            var values = _draft.Values;
            if (values["peers"] is not JsonArray peers || peers.Any(p => p is not JsonObject) ||
                !WireGuardIni.Build(WireGuardIni.FromSettings(values), values).Succeeded)
            { ErrorText.Text = LocalizationService.Get("Error_WireGuardKeys"); return false; }
        }
        ErrorText.Text = "";
        return true;
    }

    private async void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (_changing || _draft is null) return;
        if (string.IsNullOrWhiteSpace(NameBox.Text)) { ErrorText.Text = LocalizationService.Get("Error_ConnectionNameRequired"); return; }
        _changing = true;
        try
        {
            if (!await CaptureAsync(true)) return;
            Close(new VpnConnection(_original?.Id ?? "conn-" + Guid.NewGuid().ToString("N"), NameBox.Text.Trim(), _draft.Variant.Section, _draft.Values));
        }
        finally { _changing = false; }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        TryCaptureCurrent();
        _language = LocalizationService.SchemaLanguage;
        _catalog = SchemaPresentationCatalog.LoadBundled(_language);
        UniversalTab.Header = LocalizationService.Get("Editor_Universal");
        string? selected = _choice?.Variant.Id;
        RefreshProtocols(false);
        if (selected is not null && ProtocolBox.ItemsSource is IEnumerable<VariantChoice> choices)
            ProtocolBox.SelectedItem = choices.FirstOrDefault(c => c.Variant.Id == selected) ?? ProtocolBox.SelectedItem;
        if (_activeTab is not null) LoadMode(_activeTab);
    }

    private void TryCaptureCurrent()
    {
        if (_draft is null) return;
        if (_activeTab == SpecialTab && _wireGuard is not null)
        {
            if (!_wireGuard.IsDirty) return;
            var result = _wireGuard.Validate(false);
            if (result.Succeeded && result.Settings is not null)
                _draft.TryApplyValues(result.Settings, false, out _);
            return;
        }
        if (_activeTab == JsonTab) _draft.TryApplyJson(JsonBox.Text, false, out _);
        else _draft.TryApplyFields(_fields, false, out _);
    }

    private sealed record VariantChoice(SchemaVariant Variant, string Caption)
    {
        public override string ToString() => Variant.Version is null ? Caption : $"{Caption} v{Variant.Version}";
    }
}
