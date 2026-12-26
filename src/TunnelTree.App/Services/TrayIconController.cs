using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;
using TunnelTree.App.ViewModels;
using TunnelTree.App.Views;

namespace TunnelTree.App.Services;

/// <summary>Avalonia TrayIcon, NativeMenu and tooltip. Reuses MainViewModel commands and traffic snapshots.</summary>
internal sealed class TrayIconController : IDisposable
{
    private readonly Application _app;
    private readonly MainWindow _window;
    private readonly MainViewModel _viewModel;
    private readonly TrayIcon _tray;
    private readonly NativeMenu _menu;
    private readonly NativeMenu _profilesMenu;
    private readonly NativeMenuItem _stopAll;
    private readonly Dictionary<TrayStatusKind, WindowIcon> _icons = new();
    private readonly EventHandler _statusHandler;
    private readonly EventHandler<EventArgs> _needsUpdate;
    private TrayStatusKind? _iconStatus;
    private string? _toolTip;
    private readonly Dictionary<NativeMenuItem, string> _localizedItems = new();
    private bool _disposed;

    public TrayIconController(Application app, MainWindow window, MainViewModel viewModel)
    {
        _app = app;
        _window = window;
        _viewModel = viewModel;
        _profilesMenu = new NativeMenu();
        _stopAll = new NativeMenuItem { Header = LocalizationService.Get("Tray_StopAll") };
        _localizedItems.Add(_stopAll, "Tray_StopAll");
        _stopAll.Click += async (_, _) => await _viewModel.StopAllProfilesAsync();
        _menu = BuildMenu();
        _menu.NeedsUpdate += _needsUpdate = (_, _) => RefreshMenu();
        _profilesMenu.NeedsUpdate += (_, _) => RefreshMenu();
        _tray = new TrayIcon
        {
            Icon = IconFor(TrayStatusKind.Stopped),
            ToolTipText = TrayPresentation.ApplicationName,
            IsVisible = true,
            Menu = _menu
        };
        _tray.Clicked += OnClicked;
        TrayIcon.SetIcons(_app, new TrayIcons { _tray });
        _statusHandler = (_, _) => Dispatcher.UIThread.Post(RefreshStatus, DispatcherPriority.Background);
        _viewModel.TrayStatusChanged += _statusHandler;
        LocalizationService.LanguageChanged += OnLanguageChanged;
        RefreshStatus();
        RefreshMenu();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _viewModel.TrayStatusChanged -= _statusHandler;
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        _menu.NeedsUpdate -= _needsUpdate;
        _tray.Clicked -= OnClicked;
        _tray.IsVisible = false;
        _tray.Dispose();
        TrayIcon.SetIcons(_app, []);
        _icons.Clear();
    }

    private NativeMenu BuildMenu()
    {
        var menu = new NativeMenu();
        menu.Add(LocalizedItem("Tray_OpenApplication", () => _window.RestoreFromTray()));
        var profiles = new NativeMenuItem { Header = LocalizationService.Get("Tray_Profiles"), Menu = _profilesMenu };
        _localizedItems.Add(profiles, "Tray_Profiles");
        menu.Add(profiles);
        menu.Add(_stopAll);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(LocalizedItem("Tray_Connections", () => _window.ShowConnectionsFromTray()));
        menu.Add(LocalizedItem("Tray_Logs", () => _window.ShowLogsFromTray()));
        menu.Add(LocalizedItem("Tray_Diagnostics", () => _window.ShowDiagnosticsFromTray()));
        menu.Add(LocalizedItem("Tray_Settings", () => _window.ShowSettingsFromTray()));
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(LocalizedItem("Tray_Exit", () => _window.RequestExit()));
        return menu;
    }

    private NativeMenuItem LocalizedItem(string key, Action action)
    {
        var item = Item(LocalizationService.Get(key), action);
        _localizedItems.Add(item, key);
        return item;
    }

    private static NativeMenuItem Item(string header, Action action)
    {
        var item = new NativeMenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        foreach (var (item, key) in _localizedItems)
            item.Header = LocalizationService.Get(key);
        _toolTip = null;
        RefreshStatus();
        RefreshMenu();
    }, DispatcherPriority.Background);

    private void RefreshStatus()
    {
        if (_disposed) return;
        var snapshot = _viewModel.CaptureTraySnapshot();
        if (_iconStatus != snapshot.Status)
        {
            _tray.Icon = IconFor(snapshot.Status);
            _iconStatus = snapshot.Status;
        }
        if (!string.Equals(_toolTip, snapshot.ToolTip, StringComparison.Ordinal))
        {
            _tray.ToolTipText = snapshot.ToolTip;
            _toolTip = snapshot.ToolTip;
        }
        _stopAll.IsEnabled = snapshot.CanStopAll;
    }

    private void RefreshMenu()
    {
        if (_disposed) return;
        var snapshot = _viewModel.CaptureTraySnapshot();
        _stopAll.IsEnabled = snapshot.CanStopAll;
        _profilesMenu.Items.Clear();
        if (snapshot.Profiles.Count == 0)
        {
            _profilesMenu.Add(new NativeMenuItem { Header = LocalizationService.Get("Tray_NoProfiles"), IsEnabled = false });
            return;
        }
        foreach (var profile in snapshot.Profiles)
        {
            var submenu = new NativeMenu();
            var start = Item(LocalizationService.Get("Common_Start"), () => StartProfile(profile.Id));
            start.IsEnabled = profile.CanStart;
            var stop = Item(LocalizationService.Get("Common_Stop"), () => StopProfile(profile.Id));
            stop.IsEnabled = profile.CanStop;
            var restart = Item(LocalizationService.Get("Common_Restart"), () => RestartProfile(profile.Id));
            restart.IsEnabled = profile.CanRestart;
            submenu.Add(start);
            submenu.Add(stop);
            submenu.Add(restart);
            _profilesMenu.Add(new NativeMenuItem
            {
                Header = profile.Name + " (" + TrayPresentation.ProcessStateText(profile.State) + ")",
                Menu = submenu
            });
        }
    }

    private async void StartProfile(string id)
    {
        if (_viewModel.SelectedMode == TunnelTree.Core.SingBoxRuntimeMode.Tun) _window.RestoreFromTray();
        await _viewModel.StartProfileAsync(id);
    }

    private async void StopProfile(string id) => await _viewModel.StopProfileAsync(id);

    private async void RestartProfile(string id)
    {
        if (_viewModel.SelectedMode == TunnelTree.Core.SingBoxRuntimeMode.Tun) _window.RestoreFromTray();
        await _viewModel.RestartProfileAsync(id);
    }

    private WindowIcon IconFor(TrayStatusKind status)
    {
        if (_icons.TryGetValue(status, out var icon)) return icon;
        icon = TrayIconFactory.Create(status);
        _icons[status] = icon;
        return icon;
    }

    // A single native tray activation is enough. Windows/Avalonia can coalesce
    // a double-click into one Clicked event; never require two events.
    private void OnClicked(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed) _window.RestoreFromTray();
        });
}
