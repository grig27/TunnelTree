using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Controls.ApplicationLifetimes;
using TunnelTree.App.Controls;
using TunnelTree.App.Models;
using TunnelTree.App.Services;
using TunnelTree.App.ViewModels;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

public partial class ConnectionEditorWindow : Window
{
    private readonly SchemaPropertyGrid _grid;
    private readonly ConnectionEditorViewModel _vm;
    private SchemaEditorModel? _model;
    private SchemaPresentationCatalog? _catalog;
    private SchemaVariant? _variant;
    private List<SchemaFieldDraft> _drafts = new();
    private VpnConnection? _original;
    private bool _applied;

    public ConnectionEditorWindow()
        : this(null, new TunnelTreeConfiguration(TunnelTreeConfiguration.FormatVersion))
    {
    }

    public ConnectionEditorWindow(VpnConnection? original, TunnelTreeConfiguration configuration)
    {
        _original = original;
        InitializeComponent();
        _grid = this.FindControl<SchemaPropertyGrid>("PropertyGrid")!;
        _vm = new ConnectionEditorViewModel(original, configuration);
        DataContext = _vm;

        try
        {
            using var stream = typeof(SchemaEditorModel).Assembly.GetManifestResourceStream("TunnelTree.SingBox.Schema.json")!;
            using var document = JsonDocument.Parse(stream);
            _model = new SchemaEditorModel(document.RootElement);
            _catalog = SchemaPresentationCatalog.LoadBundled("ru-RU");

            _vm.Sections = new[] { "endpoints", "outbounds" };
            _vm.SelectedSection = _original?.Section ?? "endpoints";
            RefreshProtocols();

            _vm.PropertyChanged += (_, _) => { if (_vm.SelectedSectionChanged || _vm.SelectedProtocolChanged) RefreshProtocols(); };
            _grid.ValueChanged += (_, _) => { };
        }
        catch (Exception)
        {
            // Keep window functional; grid stays empty.
        }
    }

    private void RefreshProtocols()
    {
        if (_model is null || _catalog is null) return;
        var section = _vm.SelectedSection ?? "endpoints";
        var protocols = _model.GetVariants(section).Select(v => v.Protocol).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToArray();
        _vm.Protocols = protocols;
        _vm.SelectedProtocol = protocols.FirstOrDefault(p => p == (_original?.Settings?["type"]?.GetValue<string>())) ?? protocols.FirstOrDefault() ?? "";
        LoadDrafts();
    }

    private void LoadDrafts()
    {
        if (_model is null || _catalog is null || _vm.SelectedProtocol is null) return;
        var section = _vm.SelectedSection ?? "endpoints";
        var variant = _model.GetVariants(section).FirstOrDefault(v => v.Protocol == _vm.SelectedProtocol);
        if (variant is null) return;
        _variant = variant;
        var fields = _model.GetFields(variant.Schema).Where(f => f.Name != "tag" && f.Name != "detour").ToArray();
        _drafts = fields.Select(f => new SchemaFieldDraft(f)).ToList();

        if (_original?.Settings is not null)
        {
            foreach (var draft in _drafts)
            {
                if (_original.Settings.TryGetPropertyValue(draft.Field.Name, out var node))
                {
                    draft.Included = true;
                    draft.Text = node?.ToJsonString() ?? "";
                }
            }
        }

        _grid.Load(_model, variant, _drafts, _catalog);
    }

    private async void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _model is null || _variant is null) return;
        var (preview, errors) = _grid.BuildPreview();
        if (errors.Count > 0)
        {
            await new Window { Title = "Validation", Content = string.Join(Environment.NewLine, errors) }.ShowDialog(this);
            return;
        }

        var settings = new JsonObject();
        foreach (var draft in _drafts)
        {
            if (!draft.Included) continue;
            if (_model.TryParse(draft.Field, draft.Text, out var value, out _))
                settings[draft.Field.Name] = value?.DeepClone();
        }

        // Preserve unknown properties from the original connection.
        if (_original?.Settings is not null)
        {
            foreach (var key in _original.Settings.Where(k => !_drafts.Any(d => d.Field.Name == k.Key)).Select(k => k.Key))
                settings[key] = _original.Settings[key]?.DeepClone();
        }

        var id = _original?.Id ?? "conn-" + Guid.NewGuid().ToString("N")[..8];
        var name = string.IsNullOrWhiteSpace(_vm.Name) ? id : _vm.Name!;
        var section = string.IsNullOrWhiteSpace(_vm.SelectedSection) ? "endpoints" : _vm.SelectedSection!;
        _vm.Result = new VpnConnection(id, name, section, settings);
        _applied = true;
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        _applied = false;
        Close();
    }

    public async Task<VpnConnection?> ShowDialogAndGetResult()
    {
        var owner = Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
        if (owner is null)
            return null;

        await ShowDialog(owner);
        return _applied ? _vm.Result : null;
    }
}
