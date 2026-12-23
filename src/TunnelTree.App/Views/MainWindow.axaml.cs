using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TunnelTree.App.ViewModels;
using TunnelTree.App.Views;

namespace TunnelTree.App.Views;

public partial class MainWindow : Window
{
    private SchemaInspectorWindow? _schemaInspector;
    private bool _allowClose;

    public MainWindow()
    {
        InitializeComponent();
        DataContext ??= new MainViewModel();
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        if (DataContext is MainViewModel vm)
        {
            try
            {
                await vm.StopOwnedProcessesAsync();
            }
            catch (Exception)
            {
                // Owned processes are stopped on a best-effort basis before exit.
            }
        }

        _allowClose = true;
        Close();
    }

    private async void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        var settingsPath = SettingsIntegration.GetDefaultSettingsPath();
        var vm = new SettingsWindowViewModel(settingsPath);
        var window = new SettingsWindow { DataContext = vm };
        var result = await window.ShowDialog<bool?>(this);
        if (result == true)
        {
            // OK pressed: changes already persisted by the dialog.
        }
        // Cancel/close (X): nothing saved.
    }

    private void OnSchemaInspectorClick(object? sender, RoutedEventArgs e)
    {
        if (_schemaInspector is not null)
        {
            if (_schemaInspector.WindowState == WindowState.Minimized)
                _schemaInspector.WindowState = WindowState.Normal;
            _schemaInspector.Activate();
            return;
        }

        var inspector = new SchemaInspectorWindow();
        _schemaInspector = inspector;
        inspector.Closed += (_, _) => _schemaInspector = null;
        inspector.Show(this);
    }
}
