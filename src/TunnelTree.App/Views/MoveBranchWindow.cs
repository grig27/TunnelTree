using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Views;

/// <summary>Explicitly choose the transport for an existing branch. Closing never changes the profile.</summary>
internal sealed class MoveBranchWindow : Window
{
    private sealed record Choice(string? Id, string Path)
    {
        public override string ToString() => Path + (Id is null ? "" : " [" + Id + "]");
    }

    public MoveBranchWindow(ProfileTreeItem root, ProfileTreeItem selected)
    {
        var plan = new BranchMove(root.Profile, selected.Node!.Id);
        Title = LocalizationService.Get("Topology_MoveBranch");
        Width = 620;
        MinWidth = 440;
        SizeToContent = SizeToContent.Height;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var choices = new List<Choice>();
        void Collect(ProfileTreeItem item)
        {
            string? id = item.Node?.Id;
            if (plan.ExcludesParent(id)) return;
            if (id != plan.OriginalParentId) choices.Add(new Choice(id, item.FullPath));
            foreach (var child in item.Children) Collect(child);
        }
        Collect(root);

        var destination = new ComboBox { ItemsSource = choices, SelectedIndex = -1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        var move = new Button { Content = LocalizationService.Get("Topology_MoveBranch"), IsEnabled = false, MinWidth = 100 };
        var cancel = new Button { Content = LocalizationService.Get("Common_Cancel"), IsCancel = true, MinWidth = 100 };
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = LocalizationService.Format("Topology_MoveCurrent", selected.FullPath), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = LocalizationService.Get("Topology_MoveNewParent"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(destination);
        panel.Children.Add(preview);
        panel.Children.Add(new TextBlock { Text = LocalizationService.Get("Topology_MoveKeepsRoutes"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
            Children = { move, cancel } });
        Content = panel;
        destination.SelectionChanged += (_, _) =>
        {
            move.IsEnabled = destination.SelectedItem is Choice;
            preview.Text = destination.SelectedItem is Choice c
                ? LocalizationService.Format("Topology_ProposedPath", c.Path + " → " + selected.Name) : "";
        };
        move.Click += (_, _) => { if (destination.SelectedItem is Choice c) Close(plan.Apply(c.Id)); };
        cancel.Click += (_, _) => Close(null);
    }
}
