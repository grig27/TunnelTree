using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.App.Services;

namespace TunnelTree.App.Controls;

/// <summary>Reusable schema-driven property editor. Does not launch sing-box or persist data.</summary>
public sealed class SchemaPropertyGrid : UserControl
{
    private readonly StackPanel _panel = new() { Spacing = 6 };
    private readonly List<GroupRows> _groups = new();
    private SchemaEditorModel? _model;
    private SchemaVariant? _variant;
    private SchemaPresentationCatalog? _catalog;
    private IReadOnlyList<SchemaFieldDraft> _drafts = Array.Empty<SchemaFieldDraft>();
    private bool _building;
    private string _filter = "";

    public event EventHandler? ValueChanged;

    public SchemaPropertyGrid() => Content = _panel;

    public void Load(SchemaEditorModel model, SchemaVariant variant,
        IReadOnlyList<SchemaFieldDraft> drafts, SchemaPresentationCatalog catalog)
    {
        _model = model;
        _variant = variant;
        _drafts = drafts;
        _catalog = catalog;
        Rebuild();
    }

    private SchemaFieldPresentation Presentation(string name, string? path = null) =>
        _catalog!.ResolveField(name, _variant!.Section, _variant.Protocol, path);

    private void Rebuild()
    {
        _building = true;
        try
        {
            _groups.Clear();
            _panel.Children.Clear();
            var groups = _drafts.Select(draft => (Draft: draft, Presentation: Presentation(draft.Field.Name)))
                .GroupBy(item => item.Presentation.Group ?? "advanced")
                .OrderBy(group => _catalog!.ResolveGroupOrder(group.Key) ?? int.MaxValue)
                .ThenBy(group => group.Key, StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var rows = new StackPanel { Spacing = 6, Margin = new Thickness(4) };
                var expander = new Expander
                {
                    Header = _catalog!.ResolveGroupTitle(group.Key),
                    Content = rows,
                    IsExpanded = group.Key != "advanced",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                var data = new GroupRows(expander);
                foreach (var item in group.OrderBy(item => item.Presentation.Order ?? int.MaxValue)
                             .ThenByDescending(item => item.Draft.Field.Required)
                             .ThenBy(item => item.Draft.Field.Name, StringComparer.Ordinal))
                {
                    Control row = MakeRow(item.Draft, item.Presentation);
                    rows.Children.Add(row);
                    data.Rows.Add((row, item.Draft.Field.Name + " " + item.Presentation.Title));
                }
                _groups.Add(data);
                _panel.Children.Add(expander);
            }
            SetFilter(_filter);
        }
        finally { _building = false; }
        Changed();
    }

    public void SetFilter(string? filter)
    {
        _filter = filter?.Trim() ?? "";
        foreach (var group in _groups)
        {
            bool visible = false;
            foreach (var row in group.Rows)
            {
                row.Control.IsVisible = _filter.Length == 0 || row.Search.Contains(_filter, StringComparison.OrdinalIgnoreCase);
                visible |= row.Control.IsVisible;
            }
            group.Expander.IsVisible = visible;
            if (visible && _filter.Length > 0) group.Expander.IsExpanded = true;
        }
    }

    public void Reset()
    {
        foreach (var draft in _drafts) draft.Reset();
        Rebuild();
    }

    private Control MakeRow(SchemaFieldDraft draft, SchemaFieldPresentation presentation)
    {
        SchemaField field = draft.Field;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("34,2*,3*"), Margin = new Thickness(0, 1) };
        var include = new CheckBox
        {
            IsChecked = draft.Included,
            IsEnabled = !field.Required,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        ToolTip.SetTip(include, LocalizationService.Get(field.Required ? "Schema_Required" : "Schema_Include"));
        row.Children.Add(include);

        var name = new StackPanel { Spacing = 1, Margin = new Thickness(0, 4, 10, 0) };
        name.Children.Add(new TextBlock
        {
            Text = presentation.Title + (field.Required ? " *" : ""),
            TextWrapping = TextWrapping.Wrap
        });
        name.Children.Add(new TextBlock { Text = field.Name, FontSize = 11, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        if (presentation.Description is not null) ToolTip.SetTip(name, presentation.Description);
        Grid.SetColumn(name, 1);
        row.Children.Add(name);

        Control editor = MakeEditor(draft, presentation);
        editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        editor.IsEnabled = draft.Included;
        Grid.SetColumn(editor, 2);
        row.Children.Add(editor);
        include.IsCheckedChanged += (_, _) =>
        {
            draft.Included = field.Required || include.IsChecked == true;
            editor.IsEnabled = draft.Included;
            Changed();
        };
        return row;
    }

    private Control MakeEditor(SchemaFieldDraft draft, SchemaFieldPresentation presentation)
    {
        switch (draft.Field.Kind)
        {
            case SchemaEditorKind.Constant:
                return new TextBlock { Text = draft.Text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            case SchemaEditorKind.Boolean:
                var check = new CheckBox { IsChecked = draft.Text == "true", VerticalAlignment = VerticalAlignment.Center };
                check.IsCheckedChanged += (_, _) => { draft.Text = check.IsChecked == true ? "true" : "false"; Changed(); };
                return check;
            case SchemaEditorKind.Enumeration:
                var entries = SchemaEditorModel.GetChoices(draft.Field).Select(value => new Choice(value)).ToArray();
                var combo = new ComboBox { ItemsSource = entries, SelectedItem = entries.FirstOrDefault(e => e.Raw == draft.Text) };
                combo.SelectionChanged += (_, _) =>
                {
                    if (combo.SelectedItem is Choice choice) { draft.Text = choice.Raw; Changed(); }
                };
                return combo;
            default:
                bool raw = draft.Field.Kind == SchemaEditorKind.Json;
                var box = new TextBox
                {
                    Text = draft.Text,
                    AcceptsReturn = raw,
                    MinHeight = raw ? 64 : 0,
                    TextWrapping = raw ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalContentAlignment = raw ? VerticalAlignment.Top : VerticalAlignment.Center
                };
                if (raw)
                {
                    box.FontFamily = new FontFamily("Consolas");
                    ToolTip.SetTip(box, LocalizationService.Get("Schema_JsonTip"));
                }
                else if (draft.Field.Kind == SchemaEditorKind.String && presentation.Sensitive)
                    box.PasswordChar = '●';
                else if (draft.Field.Kind == SchemaEditorKind.Number)
                    ToolTip.SetTip(box, LocalizationService.Get("Schema_NumberTip"));
                box.TextChanged += (_, _) => { draft.Text = box.Text ?? ""; Changed(); };
                return box;
        }
    }

    public (JsonObject Preview, IReadOnlyList<string> Errors) BuildPreview()
    {
        var result = new JsonObject();
        var errors = new List<string>();
        if (_model is null) return (result, errors);
        foreach (var draft in _drafts)
        {
            if (!draft.Included)
            {
                if (draft.Field.Required) errors.Add(LocalizationService.Format("Schema_RequiredMissing", draft.Field.Name));
                continue;
            }
            if (!_model.TryParse(draft.Field, draft.Text, out var value, out string? error))
            {
                errors.Add(draft.Field.Name + ": " + error);
                continue;
            }
            // Preview is intentionally not an export: known secrets are redacted.
            result[draft.Field.Name] = Redact(value, draft.Field.Name, Presentation(draft.Field.Name).Sensitive);
        }
        return (result, errors);
    }

    private JsonNode? Redact(JsonNode? value, string path, bool sensitive)
    {
        if (value is JsonObject obj)
        {
            var copy = new JsonObject();
            foreach (var item in obj)
            {
                string nested = path + "." + item.Key;
                copy[item.Key] = Redact(item.Value, nested, sensitive || Presentation(item.Key, nested).Sensitive);
            }
            return copy;
        }
        if (value is JsonArray array)
        {
            var copy = new JsonArray();
            foreach (var item in array) copy.Add(Redact(item, path + "[]", sensitive));
            return copy;
        }
        // Treat values under marked containers as sensitive as well.
        return sensitive && value is not null ? JsonValue.Create("••••••") : value?.DeepClone();
    }

    private void Changed()
    {
        if (!_building) ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class GroupRows(Expander expander)
    {
        public Expander Expander { get; } = expander;
        public List<(Control Control, string Search)> Rows { get; } = new();
    }

    private sealed class Choice(JsonElement value)
    {
        public string Raw { get; } = value.GetRawText();
        public override string ToString() => value.ValueKind == JsonValueKind.String ? value.GetString()! : Raw;
    }
}
