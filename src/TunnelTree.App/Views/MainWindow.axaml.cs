using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Views;

public partial class MainWindow : Window
{
    private SchemaInspectorWindow? _schemaInspector;
    private DiagnosticsWindow? _diagnostics;
    private bool _allowClose;
    private bool _closing;
    private readonly DispatcherTimer _logTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
    private string? _logProfile;
    private long _logRevision = -1;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
        Closing += OnClosing;
        _logTimer.Tick += (_, _) => RefreshLog();
        Opened += (_, _) => { RefreshLog(true); _logTimer.Start(); };
        Closed += (_, _) => _logTimer.Stop();
        BottomTabs.SelectionChanged += (_, _) => { if (BottomTabs.SelectedItem == LogTab) RefreshLog(true); };
        FollowLog.IsCheckedChanged += (_, _) => { if (FollowLog.IsChecked == true) RefreshLog(true); };
    }

    private void RefreshLog(bool force = false)
    {
        if (DataContext is not MainViewModel vm || BottomTabs.SelectedItem != LogTab) return;
        string? profile = vm.SelectedProfileId;
        if (profile != _logProfile) { _logProfile = profile; _logRevision = -1; force = true; }
        if (!force && FollowLog.IsChecked != true) return;
        var snapshot = vm.ReadLog(profile, force ? -1 : _logRevision);
        if (snapshot is null) return;
        _logRevision = snapshot.Revision;
        LogBox.ItemsSource = snapshot.Lines;
        if (FollowLog.IsChecked == true && snapshot.Lines.Count > 0)
            LogBox.ScrollIntoView(snapshot.Lines.Count - 1);
    }

    private void OnClearLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) { vm.ClearLogCommand.Execute(null); RefreshLog(true); }
    }

    private async void OnCopyLog(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm || vm.SelectedProfileId is not string id || Clipboard is null) return;
        try { await Clipboard.SetTextAsync(vm.DiagnosticLog(id)); }
        catch { vm.Status = "Could not copy log."; }
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_closing) return;
        _closing = true;
        try
        {
            if (DataContext is MainViewModel vm) await vm.StopOwnedProcessesAsync();
            _allowClose = true;
            Close();
        }
        catch (Exception ex)
        {
            if (DataContext is MainViewModel vm) vm.Status = "Stop failed: " + ex.Message;
            _closing = false;
        }
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.CanChangeSettings)
            await new SettingsWindow(vm).ShowDialog<bool?>(this);
    }

    private void OnDiagnosticsClick(object? sender, RoutedEventArgs e)
    {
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
