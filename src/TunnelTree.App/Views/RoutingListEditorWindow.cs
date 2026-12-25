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
    public VpnRouteRule[]? Result { get; private set; }

    public RoutingListEditorWindow(IReadOnlyList<Choice> targets, string? selectedTarget, IReadOnlySet<string> nodeIds, int firstPriority)
    {
        _nodeIds = nodeIds;
        _firstPriority = firstPriority;
        Title = "Add list";
        Width = 640; Height = 500; MinWidth = 480; MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _target = new ComboBox
        {
            ItemsSource = targets,
            SelectedItem = targets.FirstOrDefault(c => c.Key == selectedTarget) ?? targets.FirstOrDefault(),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(_target, "Common outbound node or Direct for every rule created from this list.");
        _text = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            PlaceholderText = "domain: example.com\ndomainSuffix: example.org\nip: 192.168.1.0/24\nprocessName: chrome.exe\nprocessPath: C:\\Apps\\app.exe"
        };
        ToolTip.SetTip(_text, "One prefixed value per line, or the extended rule format with kind/priority/enabled/target. Throne aliases such as domainSuffix:, ipCidr:, processName: and processPath: are accepted. Existing rules in the group are not changed.");
        _text.TextChanged += (_, _) => RefreshError();
        _target.SelectionChanged += (_, _) => RefreshError();

        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        header.Children.Add(new TextBlock
        {
            Text = "Paste a mixed list, one entry per line. Compatible with Throne: domain:, suffix:/domainSuffix:, ip:/ipCidr:, process:/processName:, path:/processPath:. IPv4/IPv6 without a mask get /32 or /128. A simple list uses the selected exit. Extended blocks with kind, priority, enabled and target keep those fields. Existing rules stay as they are.",
            TextWrapping = TextWrapping.Wrap
        });
        var targetRow = new DockPanel { LastChildFill = true };
        var label = new TextBlock { Text = "Exit →", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(label, Dock.Left); targetRow.Children.Add(label); targetRow.Children.Add(_target);
        header.Children.Add(targetRow);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        tools.Children.Add(ActionButton("Copy", CopyAsync, "Copy the current list."));
        tools.Children.Add(ActionButton("Paste", PasteAsync, "Replace the editor with clipboard text."));
        header.Children.Add(tools);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);

        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ActionButton("OK", () => { Apply(); return Task.CompletedTask; }, "Validate the list and add the new rules."));
        buttons.Children.Add(ActionButton("Cancel", () => { Close(null); return Task.CompletedTask; }, "Do not add rules from this list."));
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(_text);
        Content = root;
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
            _error.Text = "Clipboard contains no text.";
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
