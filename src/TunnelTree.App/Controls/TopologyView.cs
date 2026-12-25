using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Controls;

/// <summary>Read-only projection of the profile tree. A card selects a node; it never creates
/// or edits a connection. Existing traffic samples update cards and lines in place.</summary>
public sealed class TopologyView : UserControl
{
    public static readonly StyledProperty<ProfileTreeItem?> RootProperty =
        AvaloniaProperty.Register<TopologyView, ProfileTreeItem?>(nameof(Root));
    public static readonly StyledProperty<ProfileTreeItem?> SelectedItemProperty =
        AvaloniaProperty.Register<TopologyView, ProfileTreeItem?>(nameof(SelectedItem));

    public ProfileTreeItem? Root { get => GetValue(RootProperty); set => SetValue(RootProperty, value); }
    public ProfileTreeItem? SelectedItem { get => GetValue(SelectedItemProperty); set => SetValue(SelectedItemProperty, value); }

    private const double CardWidth = 212, CardHeight = 105, HorizontalGap = 26, VerticalGap = 42, PaddingSize = 12;
    private static readonly IBrush Neutral = new SolidColorBrush(Color.Parse("#8190A1"));
    private static readonly IBrush Selected = new SolidColorBrush(Color.Parse("#397CC4"));
    private static readonly IBrush Inbound = new SolidColorBrush(Color.Parse("#15966D"));
    private static readonly IBrush Outbound = new SolidColorBrush(Color.Parse("#397CC4"));
    private readonly Canvas _canvas = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Dictionary<ProfileTreeItem, Card> _cards = new();
    private bool _attached;

    private sealed record Card(Button Button, TextBlock Detail, TextBlock Rate, TextBlock Total,
        List<Line> Download, List<Line> Upload);
    private sealed record Placement(ProfileTreeItem Item, double X, double Y);

    public TopologyView()
    {
        Content = new ScrollViewer
        {
            Content = _canvas,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };
        AttachedToVisualTree += (_, _) => { _attached = true; Rebuild(); };
        DetachedFromVisualTree += (_, _) => { _attached = false; Clear(); };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (!_attached) return;
        if (change.Property == RootProperty) Rebuild();
        else if (change.Property == SelectedItemProperty) UpdateSelection();
    }

    private void Clear()
    {
        foreach (var item in _cards.Keys) item.PropertyChanged -= OnItemChanged;
        _cards.Clear();
        _canvas.Children.Clear();
    }

    private void Rebuild()
    {
        Clear();
        if (Root is not { } root) { _canvas.Width = _canvas.Height = 0; return; }
        // Recursively reserve one horizontal slot for each leaf. Parent cards are
        // centred above their children. Structural changes, not traffic samples,
        // are the only reason to recompute positions.
        double next = 0;
        int deepest = 0;
        var positions = new List<Placement>();
        double Layout(ProfileTreeItem item, int depth, List<Placement> children)
        {
            deepest = Math.Max(deepest, depth);
            double x;
            if (item.Children.Count == 0) { x = next; next++; }
            else
            {
                double first = next;
                foreach (var child in item.Children) Layout(child, depth + 1, children);
                x = (first + next - 1) / 2;
            }
            children.Add(new Placement(item, PaddingSize + x * (CardWidth + HorizontalGap),
                PaddingSize + depth * (CardHeight + VerticalGap)));
            return x;
        }
        Layout(root, 0, positions);
        var map = new Dictionary<ProfileTreeItem, Placement>();
        foreach (var p in positions) map[p.Item] = p;
        _canvas.Width = 2 * PaddingSize + Math.Max(1, next) * (CardWidth + HorizontalGap) - HorizontalGap;
        _canvas.Height = 2 * PaddingSize + (deepest + 1) * CardHeight + deepest * VerticalGap;

        var lines = new Dictionary<ProfileTreeItem, (List<Line> Down, List<Line> Up)>();
        foreach (var p in positions)
        {
            foreach (var child in p.Item.Children)
            {
                var target = map[child];
                lines[child] = (AddThread(p, target, -2), AddThread(p, target, 2));
                // Neutral arrow at the downstream card indicates topology direction,
                // independent of the current sampled RX/TX activity.
                double cx = target.X + CardWidth / 2;
                AddLine(cx - 5, target.Y - 7, cx, target.Y, Neutral, 1.5);
                AddLine(cx + 5, target.Y - 7, cx, target.Y, Neutral, 1.5);
            }
        }
        foreach (var p in positions)
        {
            var name = Label(p.Item.TopologyName, 13);
            name.FontWeight = FontWeight.SemiBold;
            var detail = Label("", 11);
            var rate = Label("", 11);
            var total = Label("", 11);
            var body = new StackPanel { Spacing = 3, Children = { name, detail, rate, total } };
            var button = new Button
            {
                Width = CardWidth, Height = CardHeight,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(10), CornerRadius = new CornerRadius(8), Content = body, Tag = p.Item
            };
            var item = p.Item;
            button.Click += (_, _) => SetCurrentValue(SelectedItemProperty, item);
            Canvas.SetLeft(button, p.X);
            Canvas.SetTop(button, p.Y);
            _canvas.Children.Add(button);
            var link = lines.TryGetValue(item, out var l) ? l : (new List<Line>(), new List<Line>());
            _cards[item] = new Card(button, detail, rate, total, link.Item1, link.Item2);
            item.PropertyChanged += OnItemChanged;
            UpdateCard(item, _cards[item]);
        }
        UpdateSelection();
    }

    private static TextBlock Label(string text, double size) => new()
    {
        Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap
    };

    private Line AddLine(double x1, double y1, double x2, double y2, IBrush brush, double width)
    {
        var line = new Line
        {
            StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2),
            Stroke = brush, StrokeThickness = width, IsHitTestVisible = false
        };
        _canvas.Children.Add(line);
        return line;
    }

    private List<Line> AddThread(Placement parent, Placement child, double offset)
    {
        double x1 = parent.X + CardWidth / 2 + offset, x2 = child.X + CardWidth / 2 + offset;
        double y1 = parent.Y + CardHeight, y2 = child.Y, middle = (y1 + y2) / 2 + offset;
        var lines = new List<Line>
        {
            AddLine(x1, y1, x1, middle, Neutral, 1),
            AddLine(x1, middle, x2, middle, Neutral, 1),
            AddLine(x2, middle, x2, y2, Neutral, 1)
        };
        return lines;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is ProfileTreeItem item && _cards.TryGetValue(item, out var card))
            UpdateCard(item, card);
    }

    private static void UpdateCard(ProfileTreeItem item, Card card)
    {
        card.Detail.Text = item.Detail;
        card.Rate.Text = item.TrafficRate;
        card.Total.Text = item.TrafficTotal;
        ToolTip.SetTip(card.Button, item.FullPath + "\n" + item.Detail + "\n" + item.TrafficRate + "\n" + item.TrafficTotal + "\n" + item.TrafficStatus);
        Paint(card.Download, item.DownloadRate, Inbound);
        Paint(card.Upload, item.UploadRate, Outbound);
    }

    private static void Paint(List<Line> lines, double? rate, IBrush active)
    {
        bool observed = rate is double r && double.IsFinite(r) && r > 0;
        double width = observed ? Math.Clamp(1 + Math.Log10(1 + rate!.Value / 1024), 1.5, 5) : 1;
        foreach (var line in lines)
        {
            line.Stroke = observed ? active : Neutral;
            line.StrokeThickness = width;
            line.Opacity = observed ? 1 : .45;
        }
    }

    private void UpdateSelection()
    {
        foreach (var (item, card) in _cards)
        {
            bool selected = ReferenceEquals(item, SelectedItem);
            card.Button.BorderBrush = selected ? Selected : Neutral;
            card.Button.BorderThickness = new Thickness(selected ? 2 : 1);
        }
    }
}
