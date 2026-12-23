using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TunnelTree.App.Controls;
using TunnelTree.App.Models;
using TunnelTree.App.Services;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

public partial class ConnectionEditorWindow : Window
{
    private readonly VpnConnection? _original;
    private readonly SchemaEditorModel? _model;
    private readonly SchemaPresentationCatalog? _catalog;
    private readonly Dictionary<string, IReadOnlyList<SchemaFieldDraft>> _drafts = new(StringComparer.Ordinal);
    private IReadOnlyList<SchemaFieldDraft> _current = Array.Empty<SchemaFieldDraft>();
    private SchemaVariant? _variant;
    private bool _changing;
    private string _language = "ru-RU";
    private WireGuardEditor? _wireGuard;

    private TextBlock SourceLabel => this.FindControl<TextBlock>("SourceText")!;
    private TextBox ConnectionName => this.FindControl<TextBox>("NameBox")!;
    private ComboBox SectionPicker => this.FindControl<ComboBox>("SectionBox")!;
    private ComboBox ProtocolPicker => this.FindControl<ComboBox>("ProtocolBox")!;
    private TextBox FilterEditor => this.FindControl<TextBox>("FilterBox")!;
    private SchemaPropertyGrid EditorGrid => this.FindControl<SchemaPropertyGrid>("PropertyGrid")!;
    private ScrollViewer PropertyScrollView => this.FindControl<ScrollViewer>("PropertyScroll")!;
    private ContentControl WireGuardContainer => this.FindControl<ContentControl>("WireGuardHost")!;
    private TextBlock ErrorLabel => this.FindControl<TextBlock>("ErrorText")!;
    private Button AcceptButton => this.FindControl<Button>("OkButton")!;

    public ConnectionEditorWindow() => InitializeComponent();

    public ConnectionEditorWindow(VpnConnection? original, SchemaEditorModel model, string language, string source) : this()
    {
        _original = original;
        _language = language;
        _model = model;
        _catalog = SchemaPresentationCatalog.LoadBundled(language == "en-US" ? "en-US" : "ru-RU");
        SourceLabel.Text = source;
        ConnectionName.Text = original?.Name ?? "";
        SectionPicker.ItemsSource = new[] { "endpoints", "outbounds" };
        SectionPicker.SelectedItem = NormalizeSection(original?.Section);
        RefreshProtocols(initial: true);
        SectionPicker.SelectionChanged += (_, _) => { if (!_changing) RefreshProtocols(false); };
        ProtocolPicker.SelectionChanged += (_, _) => { if (!_changing) LoadSelected(); };
        FilterEditor.TextChanged += (_, _) => EditorGrid.SetFilter(FilterEditor.Text);
    }

    private static string NormalizeSection(string? section) => section is "outbound" or "outbounds" ? "outbounds" : "endpoints";

    private void RefreshProtocols(bool initial)
    {
        if (_model is null || _catalog is null || SectionPicker.SelectedItem is not string section) return;
        var choices = _model.GetVariants(section).Select(v => new VariantChoice(v, _catalog.ResolveProtocolTitle(v.Section, v.Protocol))).ToArray();
        _changing = true;
        try
        {
            ProtocolPicker.ItemsSource = choices;
            var settings = _original?.Settings;
            string? type = settings?["type"]?.ToString();
            string? version = settings?["version"]?.ToJsonString();
            ProtocolPicker.SelectedItem = initial && _original is not null
                ? choices.FirstOrDefault(c => c.Variant.Protocol == type && (c.Variant.Version is null || c.Variant.Version == version))
                : choices.FirstOrDefault();
        }
        finally { _changing = false; }
        LoadSelected();
    }

    private void LoadSelected()
    {
        if (_model is null || _catalog is null) return;
        if (ProtocolPicker.SelectedItem is not VariantChoice selected)
        {
            _variant = null;
            PropertyScrollView.IsVisible = false;
            WireGuardContainer.IsVisible = false;
            FilterEditor.IsVisible = false;
            AcceptButton.IsEnabled = false;
            ErrorLabel.Text = "Select a supported protocol. Existing settings have not been changed.";
            return;
        }
        _variant = selected.Variant;
        bool isWireGuard = _variant.Section == "endpoints" && _variant.Protocol == "wireguard";
        PropertyScrollView.IsVisible = !isWireGuard;
        WireGuardContainer.IsVisible = isWireGuard;
        FilterEditor.IsVisible = !isWireGuard;
        AcceptButton.IsEnabled = true;
        ErrorLabel.Text = "";
        if (!_drafts.TryGetValue(_variant.Id, out var drafts))
        {
            var fields = _model.GetFields(_variant.Schema)
                .Where(f => f.Name is not ("tag" or "detour") && (!isWireGuard || !WireGuardIni.IsManagedField(f.Name))).ToArray();
            drafts = fields.Select(f => new SchemaFieldDraft(f)).ToArray();
            if (MatchesOriginal(_variant) && _original?.Settings is { } original)
                foreach (var draft in drafts)
                    if (original.TryGetPropertyValue(draft.Field.Name, out var value)) draft.LoadValue(value);
            _drafts.Add(_variant.Id, drafts);
        }
        _current = drafts;
        if (isWireGuard)
        {
            if (_wireGuard is null)
            {
                _wireGuard = new WireGuardEditor(MatchesOriginal(_variant) ? _original?.Settings : null, _language);
                WireGuardContainer.Content = _wireGuard;
            }
            _wireGuard.AdvancedGrid.Load(_model, _variant, drafts, _catalog);
        }
        else EditorGrid.Load(_model, _variant, drafts, _catalog);
    }

    private bool MatchesOriginal(SchemaVariant variant) =>
        _original?.Settings is { } settings &&
        NormalizeSection(_original.Section) == variant.Section &&
        settings["type"]?.ToString() == variant.Protocol &&
        (variant.Version is null || settings["version"]?.ToJsonString() == variant.Version);

    private async void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (_model is null || _variant is null) return;
        if (string.IsNullOrWhiteSpace(ConnectionName.Text)) { ErrorLabel.Text = "Connection name is required."; return; }
        bool isWireGuard = _variant.Section == "endpoints" && _variant.Protocol == "wireguard" && _wireGuard is not null;
        WireGuardIniResult? wireGuardResult = null;
        var values = new JsonObject();
        if (isWireGuard)
        {
            wireGuardResult = _wireGuard!.Validate();
            _wireGuard.ShowDiagnostics(wireGuardResult);
            if (!wireGuardResult.Succeeded)
            {
                ErrorLabel.Text = "WireGuard configuration is invalid.";
                return;
            }
            values = wireGuardResult.Settings!;
        }
        foreach (var draft in _current)
        {
            if (!draft.Included) { if (draft.Field.Required) { ErrorLabel.Text = "Required field: " + draft.Field.Name; return; } values.Remove(draft.Field.Name); continue; }
            if (!_model.TryParse(draft.Field, draft.Text, out var value, out string? error))
            { ErrorLabel.Text = draft.Field.Name + ": " + error; return; }
            values[draft.Field.Name] = value?.DeepClone();
        }
        // Unknown fields belong to their original protocol, not a newly selected one.
        if (!isWireGuard && MatchesOriginal(_variant) && _original?.Settings is { } original)
            foreach (var (key, value) in original)
                if (key is not ("tag" or "detour") && !_current.Any(d => d.Field.Name == key))
                    values[key] = value?.DeepClone();
        values["type"] = _variant.Protocol;
        if (wireGuardResult is { Warnings.Count: > 0 })
        {
            ErrorLabel.Text = "";
            var confirm = new ConfirmWindow("WireGuard", _language == "en-US"
                ? "Some INI options cannot be imported. See the warnings below the editor. Save supported options only?"
                : "Некоторые параметры INI не будут перенесены. См. предупреждения под редактором. Сохранить только поддерживаемые параметры?");
            confirm.Height = 200;
            if (await confirm.ShowDialogAndGetResult(this) != true) return;
        }
        Close(new VpnConnection(_original?.Id ?? "conn-" + Guid.NewGuid().ToString("N"), ConnectionName.Text.Trim(), _variant.Section, values));
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private sealed record VariantChoice(SchemaVariant Variant, string Caption)
    {
        public override string ToString() => Variant.Version is null ? Caption : $"{Caption} v{Variant.Version}";
    }
}
