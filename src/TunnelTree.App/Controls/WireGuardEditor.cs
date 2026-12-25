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
using Avalonia.Threading;
using TunnelTree.App.Localization;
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
    private WireGuardIniDocument _document;
    private readonly Button _load;
    private readonly Button _paste;
    private readonly Button _copy;
    private readonly TabItem _parametersTab;
    private readonly TabItem _iniTab;
    private bool _iniActive;
    private bool _changing;
    private readonly DispatcherTimer _validationTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };

    private bool _dirty;
    public bool IsDirty => _dirty;

    public WireGuardEditor(JsonObject? original, string language)
    {
        _original = (JsonObject?)original?.DeepClone();
        _document = WireGuardIni.FromSettings(_original);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        _load = AddAction(actions, LocalizationService.Get("Wg_LoadFile"), LocalizationService.Get("Hint_Wg_LoadFile"), LoadFileAsync);
        _paste = AddAction(actions, LocalizationService.Get("Wg_PasteText"), LocalizationService.Get("Hint_Wg_Paste"), PasteAsync);
        _copy = AddAction(actions, LocalizationService.Get("Wg_CopyIni"), LocalizationService.Get("Hint_Wg_Copy"), CopyAsync);
        _parametersTab = new TabItem { Header = LocalizationService.Get("Wg_Parameters"), Content = new ScrollViewer { Content = _form } };
        _iniTab = new TabItem { Header = "INI", Content = _ini };
        _tabs.Items.Add(_parametersTab);
        _tabs.Items.Add(_iniTab);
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

        ToolTip.SetTip(_ini, LocalizationService.Get("Hint_Wg_IniSecret"));
        _validationTimer.Tick += (_, _) => { _validationTimer.Stop(); ShowDiagnostics(Validate()); };
        LocalizationService.LanguageChanged += OnLanguageChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            _validationTimer.Stop();
            LocalizationService.LanguageChanged -= OnLanguageChanged;
        };
        RenderForm();
        _tabs.SelectionChanged += (_, _) => SwitchTab();
        // Direct typing, paste and file import all use this exact same draft.
        _ini.TextChanged += (_, _) =>
        {
            if (!_changing && _iniActive)
            {
                _dirty = true;
                ScheduleValidation();
            }
        };

        Button AddAction(WrapPanel panel, string caption, string hint, Func<Task> action)
        {
            var button = new Button { Content = caption, Margin = new Thickness(0, 0, 6, 4) };
            ToolTip.SetTip(button, hint);
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); }
                catch (Exception)
                {
                    // IO and clipboard exceptions may include user data; do not print their messages.
                    _status.Text = LocalizationService.Get("Wg_FileClipboardFailed");
                }
                finally { button.IsEnabled = true; }
            };
            panel.Children.Add(button);
            return button;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _load.Content = LocalizationService.Get("Wg_LoadFile");
        _paste.Content = LocalizationService.Get("Wg_PasteText");
        _copy.Content = LocalizationService.Get("Wg_CopyIni");
        ToolTip.SetTip(_load, LocalizationService.Get("Hint_Wg_LoadFile"));
        ToolTip.SetTip(_paste, LocalizationService.Get("Hint_Wg_Paste"));
        ToolTip.SetTip(_copy, LocalizationService.Get("Hint_Wg_Copy"));
        _parametersTab.Header = LocalizationService.Get("Wg_Parameters");
        ToolTip.SetTip(_ini, LocalizationService.Get("Hint_Wg_IniSecret"));
        if (!_iniActive) RenderForm();
        ShowDiagnostics(Validate());
    }

    private void SwitchTab()
    {
        if (_changing) return;
        _validationTimer.Stop();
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
            Text = LocalizationService.Get("Wg_DnsNote"),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75
        });

        for (int i = 0; i < _document.Peers.Count; i++)
        {
            var peer = _document.Peers[i];
            var header = new DockPanel { LastChildFill = true };
            var remove = new Button { Content = LocalizationService.Get("Common_Remove"), HorizontalAlignment = HorizontalAlignment.Right };
            ToolTip.SetTip(remove, LocalizationService.Get("Hint_Wg_RemovePeer"));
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
        var add = new Button { Content = LocalizationService.Get("Wg_AddPeer") };
        ToolTip.SetTip(add, LocalizationService.Get("Hint_Wg_AddPeer"));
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
            editor.PlaceholderText = LocalizationService.Get("Wg_CidrPlaceholder");
        if (field == "Endpoint") editor.PlaceholderText = "host:port / [IPv6]:port";
        ToolTip.SetTip(editor, field switch
        {
            "PrivateKey" => LocalizationService.Get("Hint_Wg_PrivateKey"),
            "PublicKey" => LocalizationService.Get("Hint_Wg_PublicKey"),
            "PresharedKey" => LocalizationService.Get("Hint_Wg_PresharedKey"),
            "Address" => LocalizationService.Get("Hint_Wg_Address"),
            "AllowedIPs" => LocalizationService.Get("Hint_Wg_AllowedIPs"),
            "Endpoint" => LocalizationService.Get("Hint_Wg_Endpoint"),
            "PersistentKeepalive" => LocalizationService.Get("Hint_Wg_Keepalive"),
            "DNS" => LocalizationService.Get("Hint_Wg_Dns"),
            "MTU" => LocalizationService.Get("Hint_Wg_Mtu"),
            _ => field
        });
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        editor.TextChanged += (_, _) =>
        {
            target[field] = editor.Text ?? "";
            _dirty = true;
            ScheduleValidation();
        };
        _form.Children.Add(row);
    }

    private void ScheduleValidation()
    {
        _validationTimer.Stop();
        _validationTimer.Start();
    }

    public WireGuardIniResult Validate(bool requireComplete = true)
    {
        _validationTimer.Stop();
        if (!_iniActive) return WireGuardIni.Build(_document, _original, requireComplete);
        if (!WireGuardIni.TryParse(_ini.Text, out var document, out var errors))
            return new WireGuardIniResult(null, errors, Array.Empty<string>());
        return WireGuardIni.Build(document, _original, requireComplete);
    }

    public void ShowDiagnostics(WireGuardIniResult result)
    {
        var messages = result.Errors.Concat(result.Warnings.Select(w => LocalizationService.Get("Wg_WarningPrefix") + w));
        _status.Text = string.Join(Environment.NewLine, messages);
    }

    private void ImportText(string text)
    {
        if (text.Length > MaxIniChars)
        {
            _status.Text = LocalizationService.Get("Wg_IniTooLarge");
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
            Title = LocalizationService.Get("Wg_OpenConfig"),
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
        else _status.Text = LocalizationService.Get("Error_ClipboardEmpty");
    }

    private async Task CopyAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        await clipboard.SetTextAsync(_iniActive ? _ini.Text ?? "" : _document.Format());
        _status.Text = LocalizationService.Get("Wg_IniCopied");
    }
}
