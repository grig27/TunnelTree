using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using TunnelTree.App.ViewModels;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.Localization;
using TunnelTree.App.Models;

namespace TunnelTree.App.Views;

public partial class MainWindow : Window
{
    private SchemaInspectorWindow? _schemaInspector;
    private DiagnosticsWindow? _diagnostics;
    private ProfileEditorWindow? _profileEditor;
    private bool _panelExpanded = true;
    private GridLength _panelHeight = new(270);
    private bool _allowClose;
    private bool _closing;
    private bool _exitRequested;
    private bool _hiddenToTray;
    private bool _restoreMaximized;
    private readonly DispatcherTimer _logTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private string? _logProfile;
    private long _logRevision = -1;
    private long _applicationLogRevision = -1;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
        Closing += OnClosing;
        PropertyChanged += OnWindowPropertyChanged;
        _logTimer.Tick += (_, _) => RefreshVisibleLog();
        Opened += (_, _) => { UpdateWorkspace(); RefreshVisibleLog(); _logTimer.Start(); };
        Closed += (_, _) => _logTimer.Stop();
        // SelectionChanged bubbles from nested selectors. Only a genuine tab switch may refresh this view.
        BottomTabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, BottomTabs)) { UpdateWorkspace(); RefreshVisibleLog(); }
        };
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (ReferenceEquals(e.Source, MainTabs)) UpdateWorkspace();
        };
        FollowLog.IsCheckedChanged += (_, _) => { if (FollowLog.IsChecked == true) RefreshLog(true); };
        // Freeze the text BEFORE the TextBox processes mouse selection, keyboard selection or scrolling.
        LogBox.AddHandler(InputElement.PointerPressedEvent, (_, _) => PauseLog(), RoutingStrategies.Tunnel, handledEventsToo: true);
        LogBox.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => PauseLog(), RoutingStrategies.Tunnel, handledEventsToo: true);
        LogBox.AddHandler(InputElement.KeyDownEvent, (_, _) => PauseLog(), RoutingStrategies.Tunnel, handledEventsToo: true);
        FollowApplicationLog.IsCheckedChanged += (_, _) => { if (FollowApplicationLog.IsChecked == true) RefreshApplicationLog(true); };
        ApplicationLogBox.AddHandler(InputElement.PointerPressedEvent, (_, _) => PauseApplicationLog(), RoutingStrategies.Tunnel, handledEventsToo: true);
        ApplicationLogBox.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => PauseApplicationLog(), RoutingStrategies.Tunnel, handledEventsToo: true);
        ApplicationLogBox.AddHandler(InputElement.KeyDownEvent, (_, _) => PauseApplicationLog(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    internal bool HiddenToTray => _hiddenToTray;
    internal bool ExitRequested => _exitRequested;
    internal bool AllowClose => _allowClose;

    internal void HideToTray()
    {
        if (_exitRequested || _allowClose) return;
        _restoreMaximized = WindowState == WindowState.Maximized || _restoreMaximized && WindowState == WindowState.Minimized;
        _hiddenToTray = true;
        UpdateWorkspace();
        ShowInTaskbar = false;
        Hide();
    }

    internal void RestoreFromTray()
    {
        _hiddenToTray = false;
        ShowInTaskbar = true;
        Show();
        WindowState = _restoreMaximized ? WindowState.Maximized : WindowState.Normal;
        UpdateWorkspace();
        if (_profileEditor is { } editor) editor.Activate(); else Activate();
    }

    internal void RequestExit()
    {
        _exitRequested = true;
        Close();
    }

    internal void ShowConnectionsFromTray()
    {
        RestoreFromTray();
        if (_profileEditor is not null) return;
        MainTabs.SelectedItem = ProfilesTab;
        SetPanelExpanded(true);
        BottomTabs.SelectedItem = ConnectionsTab;
    }

    internal void ShowLogsFromTray()
    {
        RestoreFromTray();
        if (_profileEditor is not null) return;
        MainTabs.SelectedItem = ProfilesTab;
        SetPanelExpanded(true);
        BottomTabs.SelectedItem = LogTab;
    }

    internal void ShowDiagnosticsFromTray()
    {
        RestoreFromTray();
        OnDiagnosticsClick(this, new RoutedEventArgs());
    }

    internal void ShowSettingsFromTray()
    {
        RestoreFromTray();
        OnSettingsClick(this, new RoutedEventArgs());
    }

    private void OnWindowPropertyChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty || DataContext is not MainViewModel vm) return;
        if (WindowState == WindowState.Minimized && WindowClosePolicy.ShouldHideOnMinimize(vm.Settings.Tray.MinimizeToTray, _exitRequested))
            HideToTray();
    }

    private void RefreshVisibleLog()
    {
        if (_hiddenToTray || !_panelExpanded || MainTabs.SelectedItem != ProfilesTab) return;
        if (BottomTabs.SelectedItem == ApplicationLogTab) RefreshApplicationLog();
        else RefreshLog();
    }

    private void UpdateWorkspace()
    {
        if (DataContext is not MainViewModel vm) return;
        vm.SetCatalogInspection(ReferenceEquals(MainTabs.SelectedItem, CatalogTab));
        bool visible = !_hiddenToTray && _panelExpanded &&
            ReferenceEquals(MainTabs.SelectedItem, ProfilesTab) && ReferenceEquals(BottomTabs.SelectedItem, ConnectionsTab);
        if (vm.ConnectionsMonitor.TabVisible == visible) return;
        vm.ConnectionsMonitor.TabVisible = visible;
        if (visible) vm.ProjectConnections(true);
    }

    private void OnTogglePanel(object? sender, RoutedEventArgs e) => SetPanelExpanded(!_panelExpanded);

    private void SetPanelExpanded(bool expanded)
    {
        if (_panelExpanded == expanded) return;
        if (!expanded) _panelHeight = WorkspaceGrid.RowDefinitions[2].Height;
        _panelExpanded = expanded;
        WorkspaceGrid.RowDefinitions[1].Height = new GridLength(expanded ? 5 : 0);
        WorkspaceGrid.RowDefinitions[2].Height = expanded ? _panelHeight : new GridLength(0);
        PanelSplitter.IsVisible = BottomTabs.IsVisible = expanded;
        UpdateWorkspace();
        if (expanded) RefreshVisibleLog();
    }

    private async void OnEditProfileClick(object? sender, RoutedEventArgs e)
    {
        if (_profileEditor is not null) { _profileEditor.Activate(); return; }
        if (DataContext is not MainViewModel vm || !vm.CanChangeDnsStrategy) return;
        var editor = new ProfileEditorWindow(vm);
        _profileEditor = editor;
        vm.ProfileEditorOwner = editor;
        try { await editor.ShowDialog<bool?>(this); }
        finally { vm.ProfileEditorOwner = null; _profileEditor = null; }
    }

    private void PauseApplicationLog() => FollowApplicationLog.IsChecked = false;

    private void RefreshApplicationLog(bool force = false)
    {
        if (BottomTabs.SelectedItem != ApplicationLogTab) return;
        if (!force && ApplicationLogBox.SelectionStart != ApplicationLogBox.SelectionEnd) PauseApplicationLog();
        if (!force && FollowApplicationLog.IsChecked != true) return;
        var snapshot = ApplicationJournal.Current.Read(_applicationLogRevision);
        if (snapshot is not null)
        {
            _applicationLogRevision = snapshot.Revision;
            string text = ProfileLogPreview.Format(snapshot.Lines);
            if (ApplicationLogBox.Text != text) ApplicationLogBox.Text = text;
        }
        if (FollowApplicationLog.IsChecked == true && (force || snapshot is not null))
        {
            int end = ApplicationLogBox.Text?.Length ?? 0;
            ApplicationLogBox.SelectionStart = ApplicationLogBox.SelectionEnd = ApplicationLogBox.CaretIndex = end;
        }
    }

    private async void OnCopyApplicationLog(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null) return;
        try { await Clipboard.SetTextAsync(ApplicationJournal.Current.Text()); }
        catch (Exception ex) { ApplicationJournal.Current.Failure("Copy application log", ex); }
    }

    private async void OnCopyApplicationLogPath(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || ApplicationJournal.Current.FilePath is not string path) return;
        try { await Clipboard.SetTextAsync(path); }
        catch (Exception ex) { ApplicationJournal.Current.Failure("Copy application log path", ex); }
    }

    private void PauseLog() => FollowLog.IsChecked = false;

    private void RefreshLog(bool force = false)
    {
        if (DataContext is not MainViewModel vm || BottomTabs.SelectedItem != LogTab) return;
        string? profile = vm.SelectedProfileId;
        bool profileChanged = profile != _logProfile;
        if (profileChanged) { _logProfile = profile; _logRevision = -1; force = true; }

        // Also protect a selection made via accessibility or a control's context menu.
        if (!force && LogBox.SelectionStart != LogBox.SelectionEnd) PauseLog();
        if (!force && FollowLog.IsChecked != true) return;

        var snapshot = vm.ReadLog(profile, _logRevision);
        if (snapshot is not null)
        {
            _logRevision = snapshot.Revision;
            string text = ProfileLogPreview.Format(snapshot.Lines);
            if (LogBox.Text != text) LogBox.Text = text;
        }
        // A deliberate profile change must not carry a selection into a different profile.
        if (profileChanged && FollowLog.IsChecked != true)
            LogBox.SelectionStart = LogBox.SelectionEnd = LogBox.CaretIndex = 0;
        // Only follow the tail while live. Pausing never replaces the visible text or touches selection.
        if (FollowLog.IsChecked == true && (force || snapshot is not null))
        {
            int end = LogBox.Text?.Length ?? 0;
            LogBox.SelectionStart = LogBox.SelectionEnd = LogBox.CaretIndex = end;
        }
    }

    private void OnClearLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) { vm.ClearLogCommand.Execute(null); RefreshLog(true); }
    }

    private async void OnCopyConnection(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || Clipboard is null) return;
        string text = vm.ConnectionsMonitor.CopyText();
        if (string.IsNullOrEmpty(text)) return;
        try { await Clipboard.SetTextAsync(text); }
        catch { vm.Status = LocalizationService.Get("Error_CopyConnection"); }
    }

    private async void OnCopyLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedProfileId is not string id || Clipboard is null) return;
        try { await Clipboard.SetTextAsync(vm.DiagnosticLog(id)); }
        catch { vm.Status = LocalizationService.Get("Error_CopyLog"); }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        var tray = DataContext is MainViewModel vmSettings ? vmSettings.Settings.Tray.CloseToTray : false;
        var action = WindowClosePolicy.Decide(tray, _exitRequested,
            e.CloseReason == WindowCloseReason.OSShutdown,
            e.CloseReason == WindowCloseReason.ApplicationShutdown);
        if (action == WindowCloseAction.HideToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        _exitRequested = true;
        try
        {
            if (DataContext is MainViewModel vm) await vm.StopOwnedProcessesAsync();
            _allowClose = true;
            Close();
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel vm) vm.Status = LocalizationService.Format("Status_StopFailed", UiText.Exception(ex));
            _closing = false;
            _exitRequested = false;
        }
    }

    internal async System.Threading.Tasks.Task OfferEngineSetupAsync()
    {
        if (DataContext is not MainViewModel vm || !vm.CanChangeSettings || !IsVisible) return;
        try
        {
            var path = SingBoxEngineLocator.Resolve(vm.Settings);
            if (path is not null && System.IO.File.Exists(path)) return;
            var setup = new EngineSetupWindow(true, () => vm.CanChangeSettings && !vm.HasActiveProfiles);
            var selection = await setup.ShowDialog<string?>(this);
            if (selection is null || vm.IsShuttingDown) return;
            var old = vm.Settings;
            var settings = new TunnelTree.Core.ApplicationSettings(old.StorageDirectory, old.Language, old.Theme,
                SettingsIntegration.PortablePath(selection), old.BaseSettings, old.LegacyConnections, old.RequiresMigration, old.Tray);
            if (!vm.ApplySettings(settings, out string error))
                vm.Status = error;
        }
        catch (Exception ex) { ApplicationJournal.Current.Failure("Initial engine setup", ex); }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_profileEditor is not null) { _profileEditor.Activate(); return; }
        if (DataContext is MainViewModel vm && vm.CanChangeSettings)
            await new SettingsWindow(vm).ShowDialog<bool?>(this);
    }

    private void OnDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
        if (_profileEditor is not null) { _profileEditor.Activate(); return; }
        if (_diagnostics is not null)
        {
            if (_diagnostics.WindowState == WindowState.Minimized) _diagnostics.WindowState = WindowState.Normal;
            _diagnostics.Activate();
            return;
        }
        if (DataContext is not MainViewModel vm) return;
        var window = new DiagnosticsWindow(vm);
        _diagnostics = window;
        window.Closed += (_, _) => _diagnostics = null;
        window.Show(this);
    }

    private void OnSchemaInspectorClick(object? sender, RoutedEventArgs e)
    {
        if (_schemaInspector is not null)
        {
            if (_schemaInspector.WindowState == WindowState.Minimized) _schemaInspector.WindowState = WindowState.Normal;
            _schemaInspector.Activate();
            return;
        }
        var inspector = new SchemaInspectorWindow();
        _schemaInspector = inspector;
        inspector.Closed += (_, _) => _schemaInspector = null;
        inspector.Show(this);
    }
}
