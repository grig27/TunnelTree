using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using Avalonia.Controls;
using TunnelTree.App.Controls;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.App.Services;

namespace TunnelTree.App.Views;

public partial class SchemaInspectorWindow : Window
{
    private readonly Dictionary<string, IReadOnlyList<SchemaFieldDraft>> _drafts = new(StringComparer.Ordinal);
    private readonly ComboBox _sections;
    private readonly ComboBox _protocols;
    private readonly ComboBox _languages;
    private readonly TextBox _preview;
    private readonly TextBlock _status;
    private readonly SchemaPropertyGrid _grid;
    private SchemaEditorModel? _model;
    private SchemaPresentationCatalog? _catalog;
    private bool _changing;
    private static readonly JsonSerializerOptions PreviewOptions = TunnelTree.Core.TunnelTreeJson.Readable;

    public SchemaInspectorWindow()
    {
        InitializeComponent();
        _sections = this.FindControl<ComboBox>("SectionPicker")!;
        _protocols = this.FindControl<ComboBox>("ProtocolPicker")!;
        _languages = this.FindControl<ComboBox>("LanguagePicker")!;
        _preview = this.FindControl<TextBox>("PreviewBox")!;
        _status = this.FindControl<TextBlock>("StatusText")!;
        _grid = this.FindControl<SchemaPropertyGrid>("PropertyGrid")!;
        TextBox filter = this.FindControl<TextBox>("FilterBox")!;
        Button reset = this.FindControl<Button>("ResetButton")!;

        try
        {
            using JsonDocument document = SingBoxSchemaProvider.LoadBundled();
            _model = new SchemaEditorModel(document.RootElement);
            _catalog = SchemaPresentationCatalog.LoadBundled(LocalizationService.SchemaLanguage);
            _sections.ItemsSource = new[] { new SectionChoice("endpoints", LocalizationService.Get("Inspector_Endpoints")), new SectionChoice("inbounds", LocalizationService.Get("Inspector_Inbounds")), new SectionChoice("outbounds", LocalizationService.Get("Inspector_Outbounds")) };
            _languages.ItemsSource = new[] { "ru-RU", "en-US" };
            _changing = true;
            _sections.SelectedIndex = 0;
            _languages.SelectedItem = LocalizationService.SchemaLanguage;
            _changing = false;
            RefreshProtocols(preferredProtocol: "wireguard");
            _sections.SelectionChanged += (_, _) => { if (!_changing) RefreshProtocols(); };
            _protocols.SelectionChanged += (_, _) => { if (!_changing) LoadSelected(); };
            _languages.SelectionChanged += (_, _) => ChangeLanguage();
            filter.TextChanged += (_, _) => _grid.SetFilter(filter.Text);
            reset.Click += (_, _) => _grid.Reset();
            _grid.ValueChanged += (_, _) => UpdatePreview();
            UpdatePreview();
            LocalizationService.LanguageChanged += OnUiLanguageChanged;
            Closed += (_, _) => LocalizationService.LanguageChanged -= OnUiLanguageChanged;
        }
        catch (Exception ex)
        {
            _status.Text = LocalizationService.Format("Inspector_LoadFailed", UiText.Exception(ex));
            _sections.IsEnabled = _protocols.IsEnabled = _languages.IsEnabled = reset.IsEnabled = false;
        }
    }

    private void ChangeLanguage()
    {
        if (_changing || _languages.SelectedItem is not string language) return;
        string? selected = (_protocols.SelectedItem as VariantChoice)?.Variant.Id;
        _catalog = SchemaPresentationCatalog.LoadBundled(language);
        RefreshProtocols(preferredId: selected);
    }

    private void RefreshProtocols(string? preferredProtocol = null, string? preferredId = null)
    {
        if (_model is null || _catalog is null || _sections.SelectedItem is not SectionChoice section) return;
        var choices = _model.GetVariants(section.Key)
            .Select(variant => new VariantChoice(variant, _catalog.ResolveProtocolTitle(variant.Section, variant.Protocol)))
            .ToArray();
        _changing = true;
        try
        {
            _protocols.ItemsSource = choices;
            _protocols.SelectedItem = choices.FirstOrDefault(c => c.Variant.Id == preferredId)
                ?? choices.FirstOrDefault(c => c.Variant.Protocol == preferredProtocol) ?? choices.FirstOrDefault();
        }
        finally { _changing = false; }
        LoadSelected();
    }

    private void LoadSelected()
    {
        if (_model is null || _catalog is null || _protocols.SelectedItem is not VariantChoice selected) return;
        SchemaVariant variant = selected.Variant;
        if (!_drafts.TryGetValue(variant.Id, out var drafts))
        {
            drafts = _model.GetFields(variant.Schema).Select(field => new SchemaFieldDraft(field)).ToArray();
            _drafts.Add(variant.Id, drafts);
        }
        _grid.Load(_model, variant, drafts, _catalog);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var (preview, errors) = _grid.BuildPreview();
        _preview.Text = preview.ToJsonString(PreviewOptions);
        _status.Text = errors.Count == 0
            ? LocalizationService.Format("Inspector_PreviewOk", preview.Count)
            : LocalizationService.Format("Inspector_PreviewErrors", errors.Count, string.Join("  ", errors.Take(3)));
    }

    private void OnUiLanguageChanged(object? sender, EventArgs e)
    {
        string? section = (_sections.SelectedItem as SectionChoice)?.Key;
        string? protocol = (_protocols.SelectedItem as VariantChoice)?.Variant.Id;
        _sections.ItemsSource = new[] { new SectionChoice("endpoints", LocalizationService.Get("Inspector_Endpoints")), new SectionChoice("inbounds", LocalizationService.Get("Inspector_Inbounds")), new SectionChoice("outbounds", LocalizationService.Get("Inspector_Outbounds")) };
        _changing = true;
        _sections.SelectedItem = (_sections.ItemsSource as SectionChoice[])?.FirstOrDefault(s => s.Key == section) ?? (_sections.ItemsSource as SectionChoice[])?[0];
        _changing = false;
        RefreshProtocols(preferredId: protocol);
    }

    private sealed record SectionChoice(string Key, string Caption)
    {
        public override string ToString() => Caption;
    }
    private sealed record VariantChoice(SchemaVariant Variant, string Caption)
    {
        public override string ToString() => Variant.Version is null ? Caption : $"{Caption} v{Variant.Version}";
    }
}
