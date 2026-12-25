using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

/// <summary>Edits a detached draft. Drag only changes routing order, never VPN parent/child links.</summary>
public sealed class RoutingEditorWindow : Window
{
    private sealed class Group
    {
        public string Name = "New group";
        public int Priority;
        public bool Enabled = true;
        public List<Rule> Rules = new();
    }
    private sealed class Rule
    {
        public string Kind = "ip_cidr", Values = "", Target = VpnRoutingPlan.Direct;
        public int Priority;
        public bool Enabled = true;
    }
    private sealed record Choice(string Key, string Label) { public override string ToString() => Label; }
    private sealed record KindChoice(string Key, string Label) { public override string ToString() => Label; }
    private static readonly KindChoice[] Kinds =
    [
        new("ip_cidr", "IP / CIDR"), new("domain", "Domain (exact)"), new("domain_suffix", "Domain suffix"),
        new("process_name", "Process name"), new("process_path", "Executable path")
    ];
    private readonly VpnProfile _profile;
    private readonly List<Choice> _targets = new();
    private readonly List<Group> _groups = new();
    private readonly StackPanel _groupPanel = new() { Spacing = 10 };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _custom = new() { Content = "Explicit routing (multiple branches / rules)" };
    private readonly ComboBox _final;
    private readonly string? _selectedTarget;
    private object? _dragged;
    public bool Accepted { get; private set; }

    public RoutingEditorWindow(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog, string? selectedNode)
    {
        _profile = profile;
        Title = "Routing — " + profile.Name;
        Width = 1020; Height = 680; MinWidth = 820; MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _targets.Add(new(VpnRoutingPlan.Direct, "Direct (no VPN)"));
        void Collect(IEnumerable<VpnNode> nodes, string prefix)
        {
            foreach (var node in nodes)
            {
                string name = node.ConnectionId is string id && catalog.TryGetValue(id, out var c) ? c.Name : "(missing connection)";
                string path = prefix + name;
                _targets.Add(new(VpnRoutingPlan.NodeTarget(node.Id), path + " [" + node.Id[..Math.Min(node.Id.Length, 12)] + "]"));
                Collect(node.Children, path + " → ");
            }
        }
        Collect(profile.RootNodes, "");
        _selectedTarget = selectedNode is null ? null : VpnRoutingPlan.NodeTarget(selectedNode);
        if (profile.Routing is {} plan)
            foreach (var g in plan.Groups.OrderBy(g => g.Priority))
                _groups.Add(new Group { Name = g.Name, Priority = g.Priority, Enabled = g.Enabled,
                    Rules = g.Rules.OrderBy(r => r.Priority).Select(r => new Rule
                    { Kind = r.Kind, Values = r.Values, Target = r.Target, Priority = r.Priority, Enabled = r.Enabled }).ToList() });
        ToolTip.SetTip(_custom, "Enable explicit routes and a default exit for multiple branches.");
        _custom.IsChecked = profile.Routing is not null || _targets.Count > 2;
        var leaves = Leaves(profile.RootNodes).ToArray();
        _final = TargetBox(profile.Routing?.FinalTarget ?? (leaves.Length == 1 ? VpnRoutingPlan.NodeTarget(leaves[0].Id) : null));
        ToolTip.SetTip(_final, "Default exit for traffic not matched by any enabled rule; also used by shared TUN DNS.");

        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0,0,0,8) };
        header.Children.Add(_custom);
        header.Children.Add(new TextBlock { Text = "Smaller priority first. Drag ↕ or use arrows to reorder; manual numbers are sorted on save. One rule matches any of its values. Shared TUN DNS follows the default exit.", TextWrapping = TextWrapping.Wrap });
        var finalRow = new DockPanel { LastChildFill = true };
        var finalLabel = new TextBlock { Text = "Everything else →", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,0) };
        DockPanel.SetDock(finalLabel, Dock.Left); finalRow.Children.Add(finalLabel); finalRow.Children.Add(_final); header.Children.Add(finalRow);
        var tools = Horizontal();
        tools.Children.Add(Button("+ Group", () => { _groups.Add(new Group { Priority = Next(_groups.Select(g => g.Priority)) }); Render(); }));
        tools.Children.Add(Button("Sort by priority", Render));
        if (_selectedTarget is not null)
            tools.Children.Add(Button("+ Rule for selected node", () =>
            {
                _groups.Add(new Group { Name = _targets.Single(c => c.Key == _selectedTarget).Label, Priority = Next(_groups.Select(g => g.Priority)),
                    Rules = new List<Rule> { new() { Target = _selectedTarget, Priority = 10 } } });
                Render();
            }));
        header.Children.Add(tools);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        var footer = new StackPanel { Spacing = 6, Margin = new Thickness(0,8,0,0) };
        footer.Children.Add(_error);
        var buttons = Horizontal(); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        buttons.Children.Add(Button("Save", Save));
        buttons.Children.Add(Button("Cancel", () => Close(null)));
        footer.Children.Add(buttons); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _groupPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        Content = root;
        _custom.IsCheckedChanged += (_, _) => { _groupPanel.IsEnabled = _final.IsEnabled = tools.IsEnabled = _custom.IsChecked == true; };
        _groupPanel.IsEnabled = _final.IsEnabled = tools.IsEnabled = _custom.IsChecked == true;
        Render();
    }

    private static IEnumerable<VpnNode> Leaves(IEnumerable<VpnNode> nodes)
    {
        foreach (var node in nodes)
            if (node.Children.Count == 0) yield return node;
            else foreach (var child in Leaves(node.Children)) yield return child;
    }

    private static int Next(IEnumerable<int> priorities) => (int)Math.Min(int.MaxValue,
        (long)priorities.DefaultIfEmpty(0).Max() + 10);
    private static StackPanel Horizontal() => new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private static Button Button(string title, Action action, bool enabled = true)
    {
        var b = new Button { Content = title, IsEnabled = enabled };
        ToolTip.SetShowOnDisabled(b, true);
        ToolTip.SetTip(b, title switch
        {
            "+ Group" => "Create a group of ordered routing rules.",
            "Sort by priority" => "Reorder groups and rules by their numeric priorities.",
            "+ Rule for selected node" => "Create a group and rule targeting the selected tree node.",
            "+ Rule" => "Add a rule to this group.",
            "↑" => enabled ? "Move up and renumber this list." : "Already first.",
            "↓" => enabled ? "Move down and renumber this list." : "Already last.",
            "Remove" => "Remove this group and all its rules from the draft.",
            "×" => "Remove this rule from the draft.",
            "Save" => "Validate and save the routing draft.",
            "Cancel" => "Discard the routing draft.",
            _ => title
        });
        b.Click += (_, _) => action(); return b;
    }
    private static TextBox Text(string value, Action<string> changed, double width = double.NaN)
    {
        var box = new TextBox { Text = value, Width = width };
        box.TextChanged += (_, _) => changed(box.Text ?? ""); return box;
    }
    private static NumericUpDown Priority(int value, Action<int> changed)
    {
        var box = new NumericUpDown { Minimum = 0, Maximum = int.MaxValue, Value = value, Increment = 1,
            FormatString = "0", Width = 105, ShowButtonSpinner = false };
        ToolTip.SetTip(box, "Priority: lower number first");
        box.ValueChanged += (_, _) => changed(box.Value is decimal n ? (int)n : -1);
        return box;
    }
    private static CheckBox Enabled(bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value };
        ToolTip.SetTip(box, "Enabled");
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true); return box;
    }
    private ComboBox TargetBox(string? value, Action<string>? changed = null)
    {
        var box = new ComboBox { ItemsSource = _targets, SelectedItem = _targets.FirstOrDefault(c => c.Key == value),
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 150 };
        ToolTip.SetTip(box, "Choose the outbound node or direct connection for this rule.");
        box.SelectionChanged += (_, _) => changed?.Invoke((box.SelectedItem as Choice)?.Key ?? "");
        return box;
    }
    private void Sort()
    {
        var ordered = _groups.OrderBy(g => g.Priority).ToArray();
        _groups.Clear(); _groups.AddRange(ordered);
        foreach (var group in _groups)
        {
            var rules = group.Rules.OrderBy(r => r.Priority).ToArray();
            group.Rules.Clear(); group.Rules.AddRange(rules);
        }
    }
    private void Render()
    {
        Sort();
        _groupPanel.Children.Clear();
        foreach (var group in _groups)
        {
            var section = new StackPanel { Spacing = 6 };
            var bar = Horizontal();
            bar.Children.Add(DragHandle(group));
            bar.Children.Add(Enabled(group.Enabled, v => group.Enabled = v));
            bar.Children.Add(Priority(group.Priority, v => group.Priority = v));
            bar.Children.Add(Text(group.Name, v => group.Name = v, 200));
            bar.Children.Add(Button("↑", () => Move(_groups, group, -1, (g,n) => g.Priority=n), _groups.IndexOf(group)>0));
            bar.Children.Add(Button("↓", () => Move(_groups, group, 1, (g,n) => g.Priority=n), _groups.IndexOf(group)<_groups.Count-1));
            bar.Children.Add(Button("+ Rule", () =>
            {
                group.Rules.Add(new Rule { Priority = Next(group.Rules.Select(r => r.Priority)), Target = _selectedTarget ?? "" }); Render();
            }));
            bar.Children.Add(Button("Remove", () => { _groups.Remove(group); Render(); }));
            MakeDropTarget(bar, group, moved => { if (moved is Group g) Reorder(_groups, g, group, (a,n) => a.Priority=n); }, o => o is Group);
            section.Children.Add(bar);
            foreach (var rule in group.Rules)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,105,145,*,*,Auto"), ColumnSpacing = 5,
                    Margin = new Thickness(18,0,0,0) };
                void Add(Control control, int column) { Grid.SetColumn(control,column); row.Children.Add(control); }
                Add(DragHandle(rule),0); Add(Enabled(rule.Enabled, v => rule.Enabled = v),1);
                Add(Priority(rule.Priority, v => rule.Priority = v),2);
                var kind = new ComboBox { ItemsSource = Kinds, SelectedItem = Kinds.FirstOrDefault(k => k.Key == rule.Kind) };
                ToolTip.SetTip(kind, "Match destination address, domain, process name or executable path.");
                kind.SelectionChanged += (_,_) => rule.Kind = (kind.SelectedItem as KindChoice)?.Key ?? "";
                Add(kind,3);
                var text = Text(rule.Values, v => rule.Values = v);
                text.AcceptsReturn = true; text.TextWrapping = TextWrapping.Wrap; text.MinHeight=36; text.MaxHeight=90;
                text.PlaceholderText = "Values (lines / commas)";
                ToolTip.SetTip(text, "Any matching value triggers the rule. Separate values with newlines or commas.");
                Add(text,4); Add(TargetBox(rule.Target, v => rule.Target = v),5);
                var actions = Horizontal();
                actions.Children.Add(Button("↑", () => Move(group.Rules, rule, -1,(r,n)=>r.Priority=n), group.Rules.IndexOf(rule)>0));
                actions.Children.Add(Button("↓", () => Move(group.Rules, rule, 1,(r,n)=>r.Priority=n), group.Rules.IndexOf(rule)<group.Rules.Count-1));
                actions.Children.Add(Button("×", () => { group.Rules.Remove(rule); Render(); }));
                Add(actions,6);
                MakeDropTarget(row, rule, moved =>
                { if (moved is Rule r && group.Rules.Contains(r)) Reorder(group.Rules,r,rule,(a,n)=>a.Priority=n); },
                    o => o is Rule r && group.Rules.Contains(r));
                section.Children.Add(row);
            }
            _groupPanel.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(8), Child = section });
        }
    }

    private Control DragHandle(object item)
    {
        var handle = new TextBlock { Text = "↕", FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.SizeNorthSouth) };
        ToolTip.SetTip(handle, "Drag to another row");
        handle.PointerPressed += async (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            _dragged = item;
            var data = new DataTransfer(); data.Add(DataTransferItem.CreateText("TunnelTree routing order"));
            try { await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move); }
            finally { _dragged = null; }
        };
        return handle;
    }
    private void MakeDropTarget(Control row, object item, Action<object> drop, Func<object,bool> canDrop)
    {
        DragDrop.SetAllowDrop(row,true);
        DragDrop.AddDragOverHandler(row, (_,e) =>
        {
            e.DragEffects = _dragged is {} d && !ReferenceEquals(d,item) && canDrop(d) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(row, (_,e) =>
        {
            if (_dragged is {} d && !ReferenceEquals(d,item) && canDrop(d))
            { e.DragEffects = DragDropEffects.Move; drop(d); }
            else e.DragEffects=DragDropEffects.None;
            e.Handled=true;
        });
    }
    private void Move<T>(List<T> list, T item, int delta, Action<T,int> setPriority)
    {
        // Arrow movement is relative to the visible order, then explicitly re-numbers it.
        int i=list.IndexOf(item), j=i+delta;
        if (j>=0 && j<list.Count) Reorder(list,item,list[j],setPriority);
    }
    private void Reorder<T>(List<T> list, T item, T target, Action<T,int> setPriority)
    {
        int i=list.IndexOf(item), j=list.IndexOf(target);
        if (i<0 || j<0 || i==j) return;
        list.RemoveAt(i); list.Insert(j,item);
        for (int k=0;k<list.Count;k++) setPriority(list[k],(k+1)*10);
        Render();
    }
    private void Save()
    {
        VpnRoutingPlan? result = null;
        if (_custom.IsChecked == true)
        {
            Sort();
            result = new VpnRoutingPlan((_final.SelectedItem as Choice)?.Key ?? "",
                _groups.Select(g => new VpnRouteGroup(g.Name,g.Priority,g.Enabled,
                    g.Rules.Select(r => new VpnRouteRule(r.Kind,r.Values,r.Target,r.Priority,r.Enabled)).ToArray())).ToArray());
        }
        else if (Leaves(_profile.RootNodes).Skip(1).Any())
        {
            _error.Text="Multiple leaves require explicit routing."; return;
        }
        var candidate = new VpnProfile(_profile.Id,_profile.Name,_profile.RootNodes,result);
        var errors = candidate.Validate();
        if (errors.Count>0) { _error.Text=errors[0].Message + " (" + errors[0].Path + ")"; return; }
        Accepted=true; Close(candidate);
    }
}
