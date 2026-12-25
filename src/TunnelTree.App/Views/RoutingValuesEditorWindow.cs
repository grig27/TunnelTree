using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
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

    private static readonly KindChoice[] Kinds =
    [
        new("ip_cidr", "IP / CIDR"), new("domain", "Domain (exact)"), new("domain_suffix", "Domain suffix"),
        new("process_name", "Process name"), new("process_path", "Executable path")
    ];

    private readonly IReadOnlySet<string> _nodeIds;
    private readonly ComboBox _kind;
    private readonly TextBox _text;
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private bool _syncingKind;
    public ResultData? Result { get; private set; }

    public RoutingValuesEditorWindow(string kind, string? values, IReadOnlySet<string> nodeIds)
    {
        _nodeIds = nodeIds;
        Title = "Rule text";
        Width = 600; Height = 500; MinWidth = 440; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _kind = new ComboBox
        {
            ItemsSource = Kinds,
            SelectedItem = Kinds.FirstOrDefault(k => k.Key == kind) ?? Kinds[0],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(_kind, "Rule type. A prefix such as domain: or processName: selects the type automatically.");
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
        ToolTip.SetTip(_text, "One value per line. Plain values use the selected type. Prefixed lines, including Throne aliases, detect the type automatically.");
        _text.TextChanged += (_, _) => RefreshError();

        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new TextBlock
        {
            Text = "Edit this rule as text. Use plain values of the selected type, or prefixes such as domain:, suffix:, ip:, process:/processName: and path:/processPath:. Mixed types belong in the group text editor. Priority, exit and Enabled stay on the rule row.",
            TextWrapping = TextWrapping.Wrap
        });
        var kindRow = new DockPanel { LastChildFill = true };
        var kindLabel = new TextBlock { Text = "Type →", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(kindLabel, Dock.Left); kindRow.Children.Add(kindLabel); kindRow.Children.Add(_kind);
        header.Children.Add(kindRow);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        tools.Children.Add(ActionButton("Copy", CopyAsync, "Copy the current values, one per line."));
        tools.Children.Add(ActionButton("Paste", PasteAsync, "Append clipboard text and split it into one value per line."));
        header.Children.Add(tools);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ActionButton("OK", () => { Apply(); return Task.CompletedTask; }, "Validate and keep this rule text."));
        buttons.Children.Add(ActionButton("Cancel", () => { Close(null); return Task.CompletedTask; }, "Discard changes to this rule text."));
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(_text);
        Content = root;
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
            _error.Text = "Clipboard contains no text.";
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
