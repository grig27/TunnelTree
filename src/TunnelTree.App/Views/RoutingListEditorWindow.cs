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

/// <summary>Creates new rules from a mixed prefixed list. Existing group rules are left unchanged.</summary>
public sealed class RoutingListEditorWindow : Window
{
    public sealed record Choice(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly IReadOnlySet<string> _nodeIds;
    private readonly int _firstPriority;
    private readonly ComboBox _target;
    private readonly TextBox _text;
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _help;
    private readonly TextBlock _exitLabel;
    private readonly Button _copy;
    private readonly Button _paste;
    private readonly Button _ok;
    private readonly Button _cancel;
    public VpnRouteRule[]? Result { get; private set; }

    public RoutingListEditorWindow(IReadOnlyList<Choice> targets, string? selectedTarget, IReadOnlySet<string> nodeIds, int firstPriority)
    {
        _nodeIds = nodeIds;
        _firstPriority = firstPriority;
        Title = LocalizationService.Get("Routing_ListTitle");
        Width = 640; Height = 500; MinWidth = 480; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _target = new ComboBox
        {
            ItemsSource = targets,
            SelectedItem = targets.FirstOrDefault(c => c.Key == selectedTarget) ?? targets.FirstOrDefault(),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(_target, LocalizationService.Get("Hint_Routing_ListTarget"));
        _text = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            PlaceholderText = "domain: example.com\ndomainSuffix: example.org\nip: 192.168.1.0/24\nprocessName: chrome.exe\nprocessPath: C:\\Apps\\app.exe"
        };
        ToolTip.SetTip(_text, LocalizationService.Get("Hint_Routing_ListText"));
        _text.TextChanged += (_, _) => RefreshError();
        _target.SelectionChanged += (_, _) => RefreshError();

        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        _help = new TextBlock { Text = LocalizationService.Get("Routing_ListHelp"), TextWrapping = TextWrapping.Wrap };
        header.Children.Add(_help);
        var targetRow = new DockPanel { LastChildFill = true };
        _exitLabel = new TextBlock { Text = LocalizationService.Get("Routing_ExitArrow"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(_exitLabel, Dock.Left); targetRow.Children.Add(_exitLabel); targetRow.Children.Add(_target);
        header.Children.Add(targetRow);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        _copy = ActionButton(LocalizationService.Get("Common_Copy"), CopyAsync, LocalizationService.Get("Hint_Routing_ListCopy"));
        _paste = ActionButton(LocalizationService.Get("Common_Paste"), PasteAsync, LocalizationService.Get("Hint_Routing_ListPaste"));
        tools.Children.Add(_copy);
        tools.Children.Add(_paste);
        header.Children.Add(tools);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        _ok = ActionButton(LocalizationService.Get("Common_Ok"), () => { Apply(); return Task.CompletedTask; }, LocalizationService.Get("Hint_Routing_ListOk"));
        _cancel = ActionButton(LocalizationService.Get("Common_Cancel"), () => { Close(null); return Task.CompletedTask; }, LocalizationService.Get("Hint_Routing_ListCancel"));
        buttons.Children.Add(_ok);
        buttons.Children.Add(_cancel);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(_text);
        Content = root;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = LocalizationService.Get("Routing_ListTitle");
        _help.Text = LocalizationService.Get("Routing_ListHelp");
        _exitLabel.Text = LocalizationService.Get("Routing_ExitArrow");
        ToolTip.SetTip(_target, LocalizationService.Get("Hint_Routing_ListTarget"));
        ToolTip.SetTip(_text, LocalizationService.Get("Hint_Routing_ListText"));
        _copy.Content = LocalizationService.Get("Common_Copy");
        _paste.Content = LocalizationService.Get("Common_Paste");
        _ok.Content = LocalizationService.Get("Common_Ok");
        _cancel.Content = LocalizationService.Get("Common_Cancel");
        ToolTip.SetTip(_copy, LocalizationService.Get("Hint_Routing_ListCopy"));
        ToolTip.SetTip(_paste, LocalizationService.Get("Hint_Routing_ListPaste"));
        ToolTip.SetTip(_ok, LocalizationService.Get("Hint_Routing_ListOk"));
        ToolTip.SetTip(_cancel, LocalizationService.Get("Hint_Routing_ListCancel"));
        RefreshError();
    }

    public Task<VpnRouteRule[]?> ShowDialogAndGetResult(Window owner) => ShowDialog<VpnRouteRule[]?>(owner);

    private static Button ActionButton(string title, Func<Task> action, string tip)
    {
        var button = new Button { Content = title };
        ToolTip.SetTip(button, tip);
        button.Click += async (_, _) => await action();
        return button;
    }

    private string SelectedTarget => (_target.SelectedItem as Choice)?.Key ?? "";

    private void RefreshError()
    {
        if (string.IsNullOrWhiteSpace(_text.Text)) { _error.Text = ""; return; }
        _error.Text = RoutingValueText.TryParseGroupText(_text.Text, SelectedTarget, _firstPriority, _nodeIds, out _, out var error)
            ? "" : error;
    }

    private async Task CopyAsync()
    {
        if (Clipboard is null) return;
        await Clipboard.SetTextAsync(_text.Text ?? "");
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
        _text.Text = pasted.Replace("\r\n", "\n").Replace('\r', '\n');
        RefreshError();
    }

    private void Apply()
    {
        if (!RoutingValueText.TryParseGroupText(_text.Text, SelectedTarget, _firstPriority, _nodeIds, out var rules, out var error))
        {
            _error.Text = error;
            return;
        }
        Result = rules;
        Close(Result);
    }
}
