using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Views;

public partial class MainWindow : Window
{
    private SchemaInspectorWindow? _schemaInspector;
    private DiagnosticsWindow? _diagnostics;
    private bool _allowClose;
    private bool _closing;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
        Closing += OnClosing;
        var log = this.FindControl<TextBox>("LogBox")!;
        var follow = this.FindControl<CheckBox>("FollowLog")!;
        log.TextChanged += (_, _) =>
        {
            if (follow.IsChecked == true) log.CaretIndex = log.Text?.Length ?? 0;
        };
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
