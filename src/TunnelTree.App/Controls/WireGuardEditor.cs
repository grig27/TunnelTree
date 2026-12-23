using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TunnelTree.Core;

namespace TunnelTree.App.Controls;

/// <summary>One isolated draft per connection dialog; no disk writes or engine operations.</summary>
public sealed class WireGuardEditor : UserControl
{
    private const int MaxIniChars = 1024 * 1024;
    private readonly TabControl _tabs = new();
    private readonly StackPanel _form = new() { Spacing = 8, Margin = new Thickness(4) };
    private readonly TextBox _ini = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Consolas, monospace"),
        HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly JsonObject? _original;
    private readonly bool _russian;
    private WireGuardIniDocument _document;
    private bool _iniActive;
    private bool _changing;

    private bool _dirty;
    public bool IsDirty => _dirty;

    public WireGuardEditor(JsonObject? original, string language)
    {
        _original = (JsonObject?)original?.DeepClone();
        _russian = language != "en-US";
        _document = WireGuardIni.FromSettings(_original);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        AddAction(L("Из файла…", "Load file…"), LoadFileAsync);
        AddAction(L("Вставить текст", "Paste text"), PasteAsync);
        AddAction(L("Копировать INI", "Copy INI"), CopyAsync);
        _tabs.Items.Add(new TabItem { Header = L("Параметры", "Parameters"), Content = new ScrollViewer { Content = _form } });
        _tabs.Items.Add(new TabItem { Header = "INI", Content = _ini });
        _tabs.SelectedIndex = 0;
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6 };
        layout.Children.Add(actions);
        Grid.SetRow(_tabs, 1);
        layout.Children.Add(_tabs);
        var statusScroll = new ScrollViewer { Content = _status, MaxHeight = 120, IsVisible = false };
        _status.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) statusScroll.IsVisible = !string.IsNullOrEmpty(_status.Text);
        };
        Grid.SetRow(statusScroll, 2);
        layout.Children.Add(statusScroll);
        Content = layout;

        RenderForm();
        _tabs.SelectionChanged += (_, _) => SwitchTab();
        // Direct typing, paste and file import all use this exact same draft.
        _ini.TextChanged += (_, _) =>
        {
            if (!_changing && _iniActive)
            {
                _dirty = true;
                ShowDiagnostics(Validate());
            }
        };

        void AddAction(string caption, Func<Task> action)
        {
            var button = new Button { Content = caption, Margin = new Thickness(0, 0, 6, 4) };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); }
                catch (Exception)
                {
                    // IO and clipboard exceptions may include user data; do not print their messages.
                    _status.Text = L("Не удалось выполнить операцию с файлом или буфером обмена.", "File or clipboard operation failed.");
                }
                finally { button.IsEnabled = true; }
            };
            actions.Children.Add(button);
        }
    }

    private string L(string ru, string en) => _russian ? ru : en;

    private void SwitchTab()
    {
        if (_changing) return;
        _changing = true;
        try
        {
            if (_tabs.SelectedIndex == 1 && !_iniActive)
            {
                _ini.Text = _document.Format();
                _iniActive = true;
                ShowDiagnostics(Validate());
            }
            else if (_tabs.SelectedIndex == 0 && _iniActive)
            {
                if (!WireGuardIni.TryParse(_ini.Text, out var document, out var errors))
                {
                    _tabs.SelectedIndex = 1;
                    _status.Text = string.Join(Environment.NewLine, errors);
                    return;
                }
                _document = document;
                _iniActive = false;
                RenderForm();
                ShowDiagnostics(Validate());
            }
        }
        finally { _changing = false; }
    }

    private void RenderForm()
    {
        _form.Children.Clear();
        _form.Children.Add(new TextBlock { Text = "[Interface]", FontWeight = FontWeight.SemiBold });
        foreach (string field in WireGuardIni.InterfaceFields) AddField(_document.Interface, field);
        _form.Children.Add(new TextBlock
        {
            Text = L("DNS из INI не применяется к endpoint sing-box. Настраивается отдельно.",
                "INI DNS is not applied to the sing-box endpoint; configure DNS separately."),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75
        });

        for (int i = 0; i < _document.Peers.Count; i++)
        {
            var peer = _document.Peers[i];
            var header = new DockPanel { LastChildFill = true };
            var remove = new Button { Content = L("Удалить", "Remove"), HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) =>
            {
                _document.Peers.Remove(peer);
                _dirty = true;
                RenderForm();
                ShowDiagnostics(Validate());
            };
            header.Children.Add(remove);
            header.Children.Add(new TextBlock { Text = $"[Peer {i + 1}]", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            _form.Children.Add(header);
            foreach (string field in WireGuardIni.PeerFields) AddField(peer, field);
        }
        var add = new Button { Content = L("Добавить Peer", "Add peer") };
        add.Click += (_, _) =>
        {
            _document.AddPeer();
            _dirty = true;
            RenderForm();
            ShowDiagnostics(Validate());
        };
        _form.Children.Add(add);
    }

    private void AddField(Dictionary<string, string> target, string field)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), ColumnSpacing = 6 };
        row.Children.Add(new TextBlock { Text = field, VerticalAlignment = VerticalAlignment.Center });
        var editor = new TextBox
        {
            Text = target.TryGetValue(field, out string? value) ? value : "",
            PasswordChar = field is "PrivateKey" or "PresharedKey" ? '•' : '\0',
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (field is "Address" or "AllowedIPs")
            editor.PlaceholderText = L("IP/CIDR через запятую", "Comma-separated IP/CIDR");
        if (field == "Endpoint") editor.PlaceholderText = "host:port / [IPv6]:port";
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        editor.TextChanged += (_, _) =>
        {
            target[field] = editor.Text ?? "";
            _dirty = true;
            ShowDiagnostics(Validate());
        };
        _form.Children.Add(row);
    }

    public WireGuardIniResult Validate(bool requireComplete = true)
    {
        if (!_iniActive) return WireGuardIni.Build(_document, _original, requireComplete);
        if (!WireGuardIni.TryParse(_ini.Text, out var document, out var errors))
            return new WireGuardIniResult(null, errors, Array.Empty<string>());
        return WireGuardIni.Build(document, _original, requireComplete);
    }

    public void ShowDiagnostics(WireGuardIniResult result)
    {
        var messages = result.Errors.Concat(result.Warnings.Select(w => L("Предупреждение: ", "Warning: ") + w));
        _status.Text = string.Join(Environment.NewLine, messages);
    }

    private void ImportText(string text)
    {
        if (text.Length > MaxIniChars)
        {
            _status.Text = L("INI больше 1 МБ.", "INI exceeds the 1 MiB character limit.");
            return;
        }
        _changing = true;
        try
        {
            _ini.Text = text;
            _dirty = true;
            _iniActive = true;
            _tabs.SelectedIndex = 1;
        }
        finally { _changing = false; }
        ShowDiagnostics(Validate());
    }

    private async Task LoadFileAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L("Открыть конфигурацию WireGuard", "Open WireGuard configuration"),
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("WireGuard INI") { Patterns = new[] { "*.conf", "*.ini", "*.txt" } }, FilePickerFileTypes.All }
        });
        if (files.FirstOrDefault() is not { } file) return;
        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxIniChars + 1];
        int count = await reader.ReadBlockAsync(buffer.AsMemory());
        ImportText(new string(buffer, 0, count));
    }

    private async Task PasteAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        string? text = clipboard is null ? null : await clipboard.TryGetTextAsync();
        if (!string.IsNullOrWhiteSpace(text)) ImportText(text);
        else _status.Text = L("В буфере обмена нет текста.", "Clipboard contains no text.");
    }

    private async Task CopyAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        await clipboard.SetTextAsync(_iniActive ? _ini.Text ?? "" : _document.Format());
        _status.Text = L("INI скопирован. Буфер обмена содержит приватный ключ.", "INI copied. Clipboard contains the private key.");
    }
}
