using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

/// <summary>Explicitly resolves routes targeting a subtree before the original profile is changed.</summary>
internal sealed class DeleteBranchWindow : Window
{
    private sealed record ExitChoice(string Target, string Label)
    {
        public override string ToString() => Label;
    }

    public DeleteBranchWindow(BranchDeletion plan, string path, IReadOnlyDictionary<string, VpnConnection> catalog)
    {
        Title = LocalizationService.Get("Dialog_DeleteBranch");
        Width = 580;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var choices = new List<ExitChoice> { new(VpnRoutingPlan.Direct, LocalizationService.Get("Routing_DirectNoVpn")) };
        void Collect(IEnumerable<VpnNode> nodes, string prefix)
        {
            foreach (var node in nodes)
            {
                string name = node.ConnectionId is string id && catalog.TryGetValue(id, out var c)
                    ? c.Name : LocalizationService.Get("Routing_MissingConnection");
                string full = prefix + name;
                choices.Add(new(VpnRoutingPlan.NodeTarget(node.Id), full + " [" + node.Id + "]"));
                Collect(node.Children, full + " → ");
            }
        }
        Collect(plan.RemainingRoots, "");

        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        void Label(string message) => panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        Label(LocalizationService.Format("Dialog_DeleteBranchMessage", path));
        if (plan.AffectedRuleCount != 0)
            Label(LocalizationService.Format("DeleteBranch_Rules", plan.AffectedRuleCount));
        if (plan.AffectsFinal) Label(LocalizationService.Get("DeleteBranch_Final"));

        var removeRules = new CheckBox { Content = LocalizationService.Get("DeleteBranch_RemoveRules"),
            IsVisible = plan.AffectedRuleCount != 0, IsChecked = false };
        panel.Children.Add(removeRules);
        var warning = new TextBlock { Text = LocalizationService.Get("DeleteBranch_RemoveWarning"),
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };
        panel.Children.Add(warning);

        var exitPanel = new StackPanel { Spacing = 4 };
        exitPanel.Children.Add(new TextBlock { Text = LocalizationService.Get("DeleteBranch_Replacement") });
        var exit = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedIndex = -1 };
        exitPanel.Children.Add(exit);
        panel.Children.Add(exitPanel);
        Label(LocalizationService.Get("DeleteBranch_CatalogUnchanged"));

        var delete = new Button { Content = LocalizationService.Get("Common_Delete"), MinWidth = 100 };
        var cancel = new Button { Content = LocalizationService.Get("Common_Cancel"), MinWidth = 100, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(delete);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        bool NeedsExit() => plan.AffectsFinal || (plan.AffectedRuleCount != 0 && removeRules.IsChecked != true);
        void Refresh()
        {
            exitPanel.IsVisible = NeedsExit();
            warning.IsVisible = removeRules.IsChecked == true;
            delete.IsEnabled = !NeedsExit() || exit.SelectedItem is ExitChoice;
        }
        removeRules.IsCheckedChanged += (_, _) => Refresh();
        exit.SelectionChanged += (_, _) => Refresh();
        delete.Click += (_, _) =>
        {
            if (NeedsExit() && exit.SelectedItem is not ExitChoice) return;
            Close(plan.Apply(removeRules.IsChecked == true, (exit.SelectedItem as ExitChoice)?.Target));
        };
        cancel.Click += (_, _) => Close(null);
        Refresh();
    }
}
