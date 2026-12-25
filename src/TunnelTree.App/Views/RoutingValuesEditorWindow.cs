using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

/// <summary>Edits one rule as text: plain values or prefixed lines, with automatic or manual type.</summary>
public sealed class RoutingValuesEditorWindow : Window
{
    public sealed record ResultData(string Kind, string Values);

    private sealed record KindChoice(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private static KindChoice[] Kinds =>
    [
        new("ip_cidr", LocalizationService.Get("Routing_KindIp")), new("domain", LocalizationService.Get("Routing_KindDomain")), new("domain_suffix", LocalizationService.Get("Routing_KindSuffix")),
        new("process_name", LocalizationService.Get("Routing_KindProcess")), new("process_path", LocalizationService.Get("Routing_KindPath"))
    ];

    private readonly IReadOnlySet<string> _nodeIds;
    private readonly ComboBox _kind;
    private readonly TextBox _text;
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _help;
    private readonly TextBlock _kindLabel;
    private readonly Button _copy;
    private readonly Button _paste;
    private readonly Button _ok;
    private readonly Button _cancel;
    private bool _syncingKind;
    public ResultData? Result { get; private set; }

    public RoutingValuesEditorWindow(string kind, string? values, IReadOnlySet<string> nodeIds)
    {
        _nodeIds = nodeIds;
        Title = LocalizationService.Get("Routing_RuleTextTitle");
        Width = 600; Height = 500; MinWidth = 440; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _kind = new ComboBox
        {
            ItemsSource = Kinds,
            SelectedItem = Kinds.FirstOrDefault(k => k.Key == kind) ?? Kinds[0],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(_kind, LocalizationService.Get("Hint_Routing_KindSelect"));
        _kind.SelectionChanged += (_, _) =>
        {
            if (_syncingKind) return;
            RefreshError();
        };
        _text = new TextBox
        {
            Text = RoutingValueText.Lines(values),
            AcceptsReturn = true,
            AcceptsTab = false,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = FontFamily.Default,
            PlaceholderText = "google.com\nor\ndomain:google.com\nprocessName:Cursor.exe"
        };
        ToolTip.SetTip(_text, LocalizationService.Get("Hint_Routing_RuleText"));
        _text.TextChanged += (_, _) => RefreshError();

        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        _help = new TextBlock { Text = LocalizationService.Get("Routing_RuleTextHelp"), TextWrapping = TextWrapping.Wrap };
        header.Children.Add(_help);
        var kindRow = new DockPanel { LastChildFill = true };
        _kindLabel = new TextBlock { Text = LocalizationService.Get("Routing_TypeArrow"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(_kindLabel, Dock.Left); kindRow.Children.Add(_kindLabel); kindRow.Children.Add(_kind);
        header.Children.Add(kindRow);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        _copy = ActionButton(LocalizationService.Get("Common_Copy"), CopyAsync, LocalizationService.Get("Hint_Routing_ValuesCopy"));
        _paste = ActionButton(LocalizationService.Get("Common_Paste"), PasteAsync, LocalizationService.Get("Hint_Routing_ValuesPaste"));
        tools.Children.Add(_copy);
        tools.Children.Add(_paste);
        header.Children.Add(tools);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        _ok = ActionButton(LocalizationService.Get("Common_Ok"), () => { Apply(); return Task.CompletedTask; }, LocalizationService.Get("Hint_Routing_ValuesOk"));
        _cancel = ActionButton(LocalizationService.Get("Common_Cancel"), () => { Close(null); return Task.CompletedTask; }, LocalizationService.Get("Hint_Routing_ValuesCancel"));
        buttons.Children.Add(_ok);
        buttons.Children.Add(_cancel);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(_text);
        Content = root;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;
        RefreshError();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = LocalizationService.Get("Routing_RuleTextTitle");
        _help.Text = LocalizationService.Get("Routing_RuleTextHelp");
        _kindLabel.Text = LocalizationService.Get("Routing_TypeArrow");
        ToolTip.SetTip(_kind, LocalizationService.Get("Hint_Routing_KindSelect"));
        ToolTip.SetTip(_text, LocalizationService.Get("Hint_Routing_RuleText"));
        string selected = SelectedKind;
        _syncingKind = true;
        _kind.ItemsSource = Kinds;
        _kind.SelectedItem = Kinds.FirstOrDefault(k => k.Key == selected) ?? Kinds[0];
        _syncingKind = false;
        _copy.Content = LocalizationService.Get("Common_Copy");
        _paste.Content = LocalizationService.Get("Common_Paste");
        _ok.Content = LocalizationService.Get("Common_Ok");
        _cancel.Content = LocalizationService.Get("Common_Cancel");
        ToolTip.SetTip(_copy, LocalizationService.Get("Hint_Routing_ValuesCopy"));
        ToolTip.SetTip(_paste, LocalizationService.Get("Hint_Routing_ValuesPaste"));
        ToolTip.SetTip(_ok, LocalizationService.Get("Hint_Routing_ValuesOk"));
        ToolTip.SetTip(_cancel, LocalizationService.Get("Hint_Routing_ValuesCancel"));
        RefreshError();
    }

    public Task<ResultData?> ShowDialogAndGetResult(Window owner) => ShowDialog<ResultData?>(owner);

    private static Button ActionButton(string title, Func<Task> action, string tip)
    {
        var button = new Button { Content = title };
        ToolTip.SetTip(button, tip);
        button.Click += async (_, _) => await action();
        return button;
    }

    private string SelectedKind => (_kind.SelectedItem as KindChoice)?.Key ?? "";

    private void RefreshError()
    {
        if (!RoutingValueText.TryParseRuleText(_text.Text, SelectedKind, _nodeIds, out var kind, out _, out var error))
        {
            _error.Text = string.IsNullOrWhiteSpace(_text.Text) ? "" : error;
            return;
        }
        _error.Text = "";
        if (!kind.Equals(SelectedKind, StringComparison.Ordinal))
        {
            _syncingKind = true;
            _kind.SelectedItem = Kinds.FirstOrDefault(k => k.Key == kind) ?? _kind.SelectedItem;
            _syncingKind = false;
        }
    }

    private async Task CopyAsync()
    {
        if (Clipboard is null) return;
        await Clipboard.SetTextAsync(RoutingValueText.Lines(_text.Text));
    }

    private async Task PasteAsync()
    {
        if (Clipboard is null) return;
        string? pasted = await Clipboard.TryGetTextAsync();
        if (string.IsNullOrWhiteSpace(pasted))
        {
            _error.Text = LocalizationService.Get("Error_ClipboardEmpty");
            return;
        }
        string current = RoutingValueText.Lines(_text.Text);
        string incoming = pasted.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        _text.Text = current.Length == 0 ? incoming : current + "\n" + incoming;
        RefreshError();
    }

    private void Apply()
    {
        if (!RoutingValueText.TryParseRuleText(_text.Text, SelectedKind, _nodeIds, out var kind, out var values, out var error))
        {
            _error.Text = error;
            return;
        }
        Result = new ResultData(kind, values);
        Close(Result);
    }
}
