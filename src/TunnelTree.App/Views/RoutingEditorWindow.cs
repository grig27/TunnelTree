using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

/// <summary>Edits a detached draft. Drag only changes routing order, never VPN parent/child links.</summary>
public sealed class RoutingEditorWindow : Window
{
    private sealed class Group
    {
        public string Name = LocalizationService.Get("Routing_NewGroup");
        public int Priority;
        public bool Enabled = true;
        public List<Rule> Rules = new();
        public bool TextMode;
        public string TextDraft = "";
        public string DefaultTarget = VpnRoutingPlan.Direct;
        public List<Rule>? TextSnapshot;
    }
    private sealed class Rule
    {
        public string Kind = "ip_cidr", Values = "", Target = VpnRoutingPlan.Direct;
        public int Priority;
        public bool Enabled = true;
    }
    private sealed record Choice(string Key, string Label) { public override string ToString() => Label; }
    private sealed record KindChoice(string Key, string Label) { public override string ToString() => Label; }
    private static KindChoice[] Kinds =>
    [
        new("ip_cidr", LocalizationService.Get("Routing_KindIp")), new("domain", LocalizationService.Get("Routing_KindDomain")), new("domain_suffix", LocalizationService.Get("Routing_KindSuffix")),
        new("process_name", LocalizationService.Get("Routing_KindProcess")), new("process_path", LocalizationService.Get("Routing_KindPath"))
    ];
    private readonly VpnProfile _profile;
    private readonly List<Choice> _targets = new();
    private readonly HashSet<string> _nodeIds = new(StringComparer.Ordinal);
    private readonly List<Group> _groups = new();
    private readonly StackPanel _groupPanel = new() { Spacing = 10 };
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _custom = new() { Content = LocalizationService.Get("Routing_Explicit") };
    private readonly ComboBox _final;
    private readonly string? _selectedTarget;
    private object? _dragged;
    public bool Accepted { get; private set; }

    public RoutingEditorWindow(VpnProfile profile, IReadOnlyDictionary<string, VpnConnection> catalog, string? selectedNode)
    {
        _profile = profile;
        Title = LocalizationService.Format("Routing_Title", profile.Name);
        Width = 1020; Height = 680; MinWidth = 820; MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _targets.Add(new(VpnRoutingPlan.Direct, LocalizationService.Get("Routing_DirectNoVpn")));
        void Collect(IEnumerable<VpnNode> nodes, string prefix)
        {
            foreach (var node in nodes)
            {
                string name = node.ConnectionId is string id && catalog.TryGetValue(id, out var c) ? c.Name : LocalizationService.Get("Routing_MissingConnection");
                string path = prefix + name;
                _nodeIds.Add(node.Id);
                _targets.Add(new(VpnRoutingPlan.NodeTarget(node.Id), path + " [" + node.Id[..Math.Min(node.Id.Length, 12)] + "]"));
                Collect(node.Children, path + " → ");
            }
        }
        Collect(profile.RootNodes, "");
        _selectedTarget = selectedNode is null ? null : VpnRoutingPlan.NodeTarget(selectedNode);
        if (profile.Routing is {} plan)
            foreach (var g in plan.Groups.OrderBy(g => g.Priority))
            {
                var rules = g.Rules.OrderBy(r => r.Priority).Select(r => new Rule
                    { Kind = r.Kind, Values = r.Values, Target = r.Target, Priority = r.Priority, Enabled = r.Enabled }).ToList();
                _groups.Add(new Group { Name = g.Name, Priority = g.Priority, Enabled = g.Enabled, Rules = rules,
                    DefaultTarget = rules.Select(r => r.Target).Distinct(StringComparer.Ordinal).Take(2).Count() == 1
                        ? rules[0].Target : (_selectedTarget ?? VpnRoutingPlan.Direct) });
            }
        ToolTip.SetTip(_custom, LocalizationService.Get("Hint_Routing_Explicit"));
        _custom.IsChecked = profile.Routing is not null || _targets.Count > 2;
        var leaves = Leaves(profile.RootNodes).ToArray();
        _final = TargetBox(profile.Routing?.FinalTarget ?? (leaves.Length == 1 ? VpnRoutingPlan.NodeTarget(leaves[0].Id) : null));
        ToolTip.SetTip(_final, LocalizationService.Get("Hint_Routing_Final"));

        var root = new DockPanel { Margin = new Thickness(12) };
        var header = new StackPanel { Spacing = 6, Margin = new Thickness(0,0,0,8) };
        header.Children.Add(_custom);
        header.Children.Add(new TextBlock { Text = LocalizationService.Get("Routing_Help"), TextWrapping = TextWrapping.Wrap });
        var finalRow = new DockPanel { LastChildFill = true };
        var finalLabel = new TextBlock { Text = LocalizationService.Get("Routing_EverythingElse"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,8,0) };
        DockPanel.SetDock(finalLabel, Dock.Left); finalRow.Children.Add(finalLabel); finalRow.Children.Add(_final); header.Children.Add(finalRow);
        var tools = Horizontal();
        tools.Children.Add(Button(LocalizationService.Get("Routing_AddGroup"), () => { _groups.Add(new Group { Priority = Next(_groups.Select(g => g.Priority)), DefaultTarget = _selectedTarget ?? VpnRoutingPlan.Direct }); Render(); }));
        tools.Children.Add(Button(LocalizationService.Get("Routing_AddGroupFromText"), () =>
        {
            var group = new Group
            {
                Priority = Next(_groups.Select(g => g.Priority)),
                DefaultTarget = _selectedTarget ?? VpnRoutingPlan.Direct
            };
            BeginTextMode(group);
            _groups.Add(group);
            Render();
        }));
        tools.Children.Add(Button(LocalizationService.Get("Routing_SortPriority"), Render));
        if (_selectedTarget is not null)
            tools.Children.Add(Button(LocalizationService.Get("Routing_AddRuleForNode"), () =>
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
        buttons.Children.Add(Button(LocalizationService.Get("Common_Save"), Save));
        buttons.Children.Add(Button(LocalizationService.Get("Common_Cancel"), () => Close(null)));
        footer.Children.Add(buttons); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = _groupPanel, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto });
        Content = root;
        _custom.IsCheckedChanged += (_, _) => { _groupPanel.IsEnabled = _final.IsEnabled = tools.IsEnabled = _custom.IsChecked == true; };
        _groupPanel.IsEnabled = _final.IsEnabled = tools.IsEnabled = _custom.IsChecked == true;
        _help = (TextBlock)header.Children[1];
        _finalLabel = finalLabel;
        _tools = tools;
        _save = (Button)buttons.Children[0];
        _cancel = (Button)buttons.Children[1];
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;
        Render();
    }

    private readonly TextBlock _help;
    private readonly TextBlock _finalLabel;
    private readonly StackPanel _tools;
    private readonly Button _save;
    private readonly Button _cancel;

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        Title = LocalizationService.Format("Routing_Title", _profile.Name);
        _custom.Content = LocalizationService.Get("Routing_Explicit");
        ToolTip.SetTip(_custom, LocalizationService.Get("Hint_Routing_Explicit"));
        ToolTip.SetTip(_final, LocalizationService.Get("Hint_Routing_Final"));
        _help.Text = LocalizationService.Get("Routing_Help");
        _finalLabel.Text = LocalizationService.Get("Routing_EverythingElse");
        _tools.Children[0] = Button(LocalizationService.Get("Routing_AddGroup"), () => { _groups.Add(new Group { Priority = Next(_groups.Select(g => g.Priority)), DefaultTarget = _selectedTarget ?? VpnRoutingPlan.Direct }); Render(); });
        _tools.Children[1] = Button(LocalizationService.Get("Routing_AddGroupFromText"), () =>
        {
            var group = new Group { Priority = Next(_groups.Select(g => g.Priority)), DefaultTarget = _selectedTarget ?? VpnRoutingPlan.Direct };
            BeginTextMode(group);
            _groups.Add(group);
            Render();
        });
        _tools.Children[2] = Button(LocalizationService.Get("Routing_SortPriority"), Render);
        if (_tools.Children.Count > 3)
            _tools.Children[3] = Button(LocalizationService.Get("Routing_AddRuleForNode"), () =>
            {
                _groups.Add(new Group { Name = _targets.Single(c => c.Key == _selectedTarget).Label, Priority = Next(_groups.Select(g => g.Priority)),
                    Rules = new List<Rule> { new() { Target = _selectedTarget!, Priority = 10 } } });
                Render();
            });
        _save.Content = LocalizationService.Get("Common_Save");
        _cancel.Content = LocalizationService.Get("Common_Cancel");
        ToolTip.SetTip(_save, LocalizationService.Get("Hint_Routing_Save"));
        ToolTip.SetTip(_cancel, LocalizationService.Get("Hint_Routing_Cancel"));
        if (_targets.Count > 0) _targets[0] = new(VpnRoutingPlan.Direct, LocalizationService.Get("Routing_DirectNoVpn"));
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
    private static string TipFor(string title, bool enabled)
    {
        if (title == LocalizationService.Get("Routing_AddGroup")) return LocalizationService.Get("Hint_Routing_AddGroup");
        if (title == LocalizationService.Get("Routing_AddGroupFromText")) return LocalizationService.Get("Hint_Routing_AddGroupFromText");
        if (title == LocalizationService.Get("Routing_SortPriority")) return LocalizationService.Get("Hint_Routing_Sort");
        if (title == LocalizationService.Get("Routing_AddRuleForNode")) return LocalizationService.Get("Hint_Routing_AddRuleForNode");
        if (title == LocalizationService.Get("Routing_AddRule")) return LocalizationService.Get("Hint_Routing_AddRule");
        if (title == LocalizationService.Get("Routing_AddList")) return LocalizationService.Get("Hint_Routing_AddList");
        if (title == LocalizationService.Get("Routing_Text")) return LocalizationService.Get("Hint_Routing_Text");
        if (title == LocalizationService.Get("Routing_Visual")) return LocalizationService.Get("Hint_Routing_Visual");
        if (title == LocalizationService.Get("Routing_ApplyText")) return LocalizationService.Get("Hint_Routing_ApplyText");
        if (title == LocalizationService.Get("Routing_CancelText")) return LocalizationService.Get("Hint_Routing_CancelText");
        if (title == LocalizationService.Get("Routing_EditValues")) return LocalizationService.Get("Hint_Routing_EditValues");
        if (title == "↑") return LocalizationService.Get(enabled ? "Hint_Routing_MoveUp" : "Hint_Routing_AlreadyFirst");
        if (title == "↓") return LocalizationService.Get(enabled ? "Hint_Routing_MoveDown" : "Hint_Routing_AlreadyLast");
        if (title == LocalizationService.Get("Common_Remove")) return LocalizationService.Get("Hint_Routing_RemoveGroup");
        if (title == LocalizationService.Get("Routing_RemoveRule")) return LocalizationService.Get("Hint_Routing_RemoveRule");
        if (title == LocalizationService.Get("Common_Save")) return LocalizationService.Get("Hint_Routing_Save");
        if (title == LocalizationService.Get("Common_Cancel")) return LocalizationService.Get("Hint_Routing_Cancel");
        if (title == LocalizationService.Get("Common_Copy")) return LocalizationService.Get("Hint_Routing_CopyGroup");
        if (title == LocalizationService.Get("Common_Paste")) return LocalizationService.Get("Hint_Routing_PasteGroup");
        return title;
    }
    private static Button Button(string title, Action action, bool enabled = true)
    {
        var b = new Button { Content = title, IsEnabled = enabled };
        ToolTip.SetShowOnDisabled(b, true);
        ToolTip.SetTip(b, TipFor(title, enabled));
        b.Click += (_, _) => action(); return b;
    }
    private Button AsyncButton(string title, Func<Task> action)
    {
        var b = new Button { Content = title };
        ToolTip.SetShowOnDisabled(b, true);
        ToolTip.SetTip(b, TipFor(title, true));
        b.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception ex) { _error.Text = ex.Message; }
        };
        return b;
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
        ToolTip.SetTip(box, LocalizationService.Get("Hint_Routing_Priority"));
        box.ValueChanged += (_, _) => changed(box.Value is decimal n ? (int)n : -1);
        return box;
    }
    private static CheckBox Enabled(bool value, Action<bool> changed)
    {
        var box = new CheckBox { IsChecked = value };
        ToolTip.SetTip(box, LocalizationService.Get("Common_Enabled"));
        box.IsCheckedChanged += (_, _) => changed(box.IsChecked == true); return box;
    }
    private ComboBox TargetBox(string? value, Action<string>? changed = null)
    {
        var box = new ComboBox { ItemsSource = _targets, SelectedItem = _targets.FirstOrDefault(c => c.Key == value),
            HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 150 };
        ToolTip.SetTip(box, LocalizationService.Get("Hint_Routing_Target"));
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
            bar.Children.Add(AsyncButton(LocalizationService.Get("Routing_AddRule"), () => AddRuleAsync(group)));
            bar.Children.Add(AsyncButton(LocalizationService.Get("Routing_AddList"), () => AddListAsync(group)));
            bar.Children.Add(Button(LocalizationService.Get(group.TextMode ? "Routing_Visual" : "Routing_Text"), () => ToggleTextMode(group)));
            bar.Children.Add(Button(LocalizationService.Get("Common_Remove"), () => { _groups.Remove(group); Render(); }));
            MakeDropTarget(bar, group, moved => { if (moved is Group g) Reorder(_groups, g, group, (a,n) => a.Priority=n); }, o => o is Group);
            section.Children.Add(bar);
            if (group.TextMode)
            {
                section.Children.Add(BuildTextEditor(group));
                _groupPanel.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(8), Child = section });
                continue;
            }
            foreach (var rule in group.Rules)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,105,145,*,Auto,*,Auto"), ColumnSpacing = 5,
                    Margin = new Thickness(18,0,0,0) };
                void Add(Control control, int column) { Grid.SetColumn(control,column); row.Children.Add(control); }
                Add(DragHandle(rule),0); Add(Enabled(rule.Enabled, v => rule.Enabled = v),1);
                Add(Priority(rule.Priority, v => rule.Priority = v),2);
                var kind = new ComboBox { ItemsSource = Kinds, SelectedItem = Kinds.FirstOrDefault(k => k.Key == rule.Kind) };
                ToolTip.SetTip(kind, LocalizationService.Get("Hint_Routing_Kind"));
                kind.SelectionChanged += (_,_) => rule.Kind = (kind.SelectedItem as KindChoice)?.Key ?? "";
                Add(kind,3);
                var summary = new TextBox
                {
                    Text = RoutingValueText.Summary(rule.Values),
                    IsReadOnly = true,
                    PlaceholderText = LocalizationService.Get("Routing_Values")
                };
                string lines = RoutingValueText.Lines(rule.Values);
                ToolTip.SetTip(summary, lines.Length == 0
                    ? LocalizationService.Get("Routing_NoValues")
                    : lines);
                summary.DoubleTapped += async (_, _) => await EditValuesAsync(rule);
                Add(summary,4);
                Add(AsyncButton(LocalizationService.Get("Routing_EditValues"), () => EditValuesAsync(rule)),5);
                Add(TargetBox(rule.Target, v => rule.Target = v),6);
                var actions = Horizontal();
                actions.Children.Add(Button("↑", () => Move(group.Rules, rule, -1,(r,n)=>r.Priority=n), group.Rules.IndexOf(rule)>0));
                actions.Children.Add(Button("↓", () => Move(group.Rules, rule, 1,(r,n)=>r.Priority=n), group.Rules.IndexOf(rule)<group.Rules.Count-1));
                actions.Children.Add(Button(LocalizationService.Get("Routing_RemoveRule"), () => { group.Rules.Remove(rule); Render(); }));
                Add(actions,7);
                MakeDropTarget(row, rule, moved =>
                { if (moved is Rule r && group.Rules.Contains(r)) Reorder(group.Rules,r,rule,(a,n)=>a.Priority=n); },
                    o => o is Rule r && group.Rules.Contains(r));
                section.Children.Add(row);
            }
            _groupPanel.Children.Add(new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(8), Child = section });
        }
    }

    private async Task EditValuesAsync(Rule rule)
    {
        var editor = new RoutingValuesEditorWindow(rule.Kind, rule.Values, _nodeIds);
        var result = await editor.ShowDialogAndGetResult(this);
        if (result is null) return;
        rule.Kind = result.Kind;
        rule.Values = result.Values;
        Render();
    }

    private async Task AddRuleAsync(Group group)
    {
        if (group.TextMode && !TryApplyText(group, leaveTextMode: false)) return;
        var editor = new RoutingValuesEditorWindow("ip_cidr", "", _nodeIds);
        var result = await editor.ShowDialogAndGetResult(this);
        if (result is null) return;
        group.Rules.Add(new Rule
        {
            Kind = result.Kind, Values = result.Values,
            Target = string.IsNullOrEmpty(group.DefaultTarget) ? (_selectedTarget ?? VpnRoutingPlan.Direct) : group.DefaultTarget,
            Priority = Next(group.Rules.Select(r => r.Priority)), Enabled = true
        });
        if (group.TextMode) group.TextDraft = RoutingValueText.FormatGroup(ToRouteRules(group));
        Render();
    }

    private async Task AddListAsync(Group group)
    {
        if (group.TextMode && !TryApplyText(group, leaveTextMode: false)) return;
        var choices = _targets.Select(c => new RoutingListEditorWindow.Choice(c.Key, c.Label)).ToArray();
        var editor = new RoutingListEditorWindow(choices, group.DefaultTarget ?? _selectedTarget ?? VpnRoutingPlan.Direct, _nodeIds,
            Next(group.Rules.Select(r => r.Priority)));
        var rules = await editor.ShowDialogAndGetResult(this);
        if (rules is null || rules.Length == 0) return;
        foreach (var created in rules)
            group.Rules.Add(new Rule
            {
                Kind = created.Kind, Values = created.Values, Target = created.Target,
                Priority = created.Priority, Enabled = created.Enabled
            });
        if (group.TextMode) group.TextDraft = RoutingValueText.FormatGroup(ToRouteRules(group));
        Render();
    }

    private Control BuildTextEditor(Group group)
    {
        var panel = new StackPanel { Spacing = 6, Margin = new Thickness(18, 0, 0, 0) };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get("Routing_TextHelp"),
            TextWrapping = TextWrapping.Wrap
        });
        var targetRow = new DockPanel { LastChildFill = true };
        var label = new TextBlock { Text = LocalizationService.Get("Routing_DefaultExit"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        DockPanel.SetDock(label, Dock.Left);
        targetRow.Children.Add(label);
        targetRow.Children.Add(TargetBox(group.DefaultTarget, v => group.DefaultTarget = v));
        panel.Children.Add(targetRow);
        var text = new TextBox
        {
            Text = group.TextDraft,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            MinHeight = 160,
            PlaceholderText = "domain:google.com\nsuffix:openai.com\nip:192.168.2.0/24\nprocessName:Cursor.exe"
        };
        ToolTip.SetTip(text, LocalizationService.Get("Hint_Routing_GroupText"));
        text.TextChanged += (_, _) => group.TextDraft = text.Text ?? "";
        var tools = Horizontal();
        tools.Children.Add(AsyncButton(LocalizationService.Get("Common_Copy"), async () =>
        {
            if (Clipboard is null) return;
            await Clipboard.SetTextAsync(group.TextDraft);
        }));
        tools.Children.Add(AsyncButton(LocalizationService.Get("Common_Paste"), async () =>
        {
            if (Clipboard is null) return;
            string? pasted = await Clipboard.TryGetTextAsync();
            if (string.IsNullOrWhiteSpace(pasted)) { _error.Text = LocalizationService.Get("Error_ClipboardEmpty"); return; }
            group.TextDraft = pasted.Replace("\r\n", "\n").Replace('\r', '\n');
            Render();
        }));
        tools.Children.Add(Button(LocalizationService.Get("Routing_ApplyText"), () => { if (TryApplyText(group, leaveTextMode: false)) { group.TextDraft = RoutingValueText.FormatGroup(ToRouteRules(group)); Render(); } }));
        tools.Children.Add(Button(LocalizationService.Get("Routing_CancelText"), () => CancelTextMode(group)));
        panel.Children.Add(tools);
        panel.Children.Add(text);
        return panel;
    }

    private void ToggleTextMode(Group group)
    {
        if (group.TextMode)
        {
            if (TryApplyText(group, leaveTextMode: true)) Render();
            return;
        }
        BeginTextMode(group);
        Render();
    }

    private void BeginTextMode(Group group)
    {
        group.TextSnapshot = CloneRules(group.Rules);
        if (group.Rules.Count > 0 && group.Rules.Select(r => r.Target).Distinct(StringComparer.Ordinal).Count() == 1)
            group.DefaultTarget = group.Rules[0].Target;
        else if (string.IsNullOrEmpty(group.DefaultTarget))
            group.DefaultTarget = _selectedTarget ?? VpnRoutingPlan.Direct;
        group.TextDraft = RoutingValueText.FormatGroup(ToRouteRules(group));
        group.TextMode = true;
        _error.Text = "";
    }

    private void CancelTextMode(Group group)
    {
        if (group.TextSnapshot is not null)
        {
            group.Rules.Clear();
            group.Rules.AddRange(group.TextSnapshot);
        }
        group.TextSnapshot = null;
        group.TextDraft = "";
        group.TextMode = false;
        _error.Text = "";
        Render();
    }

    private bool TryApplyText(Group group, bool leaveTextMode)
    {
        if (!RoutingValueText.TryParseGroupText(group.TextDraft, group.DefaultTarget, 10, _nodeIds, out var parsed, out var error))
        {
            _error.Text = error;
            return false;
        }
        group.Rules.Clear();
        foreach (var rule in parsed)
            group.Rules.Add(new Rule { Kind = rule.Kind, Values = rule.Values, Target = rule.Target, Priority = rule.Priority, Enabled = rule.Enabled });
        _error.Text = "";
        if (leaveTextMode)
        {
            group.TextMode = false;
            group.TextDraft = "";
            group.TextSnapshot = null;
        }
        return true;
    }

    private bool TryApplyAllText()
    {
        foreach (var group in _groups)
            if (group.TextMode && !TryApplyText(group, leaveTextMode: true))
                return false;
        return true;
    }

    private static VpnRouteRule[] ToRouteRules(Group group) =>
        group.Rules.Select(r => new VpnRouteRule(r.Kind, r.Values, r.Target, r.Priority, r.Enabled)).ToArray();

    private static VpnRouteRule[] ToRouteRules(IEnumerable<Rule> rules) =>
        rules.Select(r => new VpnRouteRule(r.Kind, r.Values, r.Target, r.Priority, r.Enabled)).ToArray();

    private static List<Rule> CloneRules(IEnumerable<Rule> rules) =>
        rules.Select(r => new Rule { Kind = r.Kind, Values = r.Values, Target = r.Target, Priority = r.Priority, Enabled = r.Enabled }).ToList();

    private Control DragHandle(object item)
    {
        var handle = new TextBlock { Text = "↕", FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Cursor = new Cursor(StandardCursorType.SizeNorthSouth) };
        ToolTip.SetTip(handle, LocalizationService.Get("Hint_Routing_Drag"));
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
            if (!TryApplyAllText()) return;
            Sort();
            result = new VpnRoutingPlan((_final.SelectedItem as Choice)?.Key ?? "",
                _groups.Select(g => new VpnRouteGroup(g.Name,g.Priority,g.Enabled,
                    g.Rules.Select(r => new VpnRouteRule(r.Kind,r.Values,r.Target,r.Priority,r.Enabled)).ToArray())).ToArray());
        }
        else if (Leaves(_profile.RootNodes).Skip(1).Any())
        {
            _error.Text=LocalizationService.Get("Error_MultipleLeaves"); return;
        }
        var candidate = new VpnProfile(_profile.Id,_profile.Name,_profile.RootNodes,result,_profile.DnsStrategy);
        var errors = candidate.Validate();
        if (errors.Count>0) { _error.Text=errors[0].Message + " (" + errors[0].Path + ")"; return; }
        Accepted=true; Close(candidate);
    }
}
