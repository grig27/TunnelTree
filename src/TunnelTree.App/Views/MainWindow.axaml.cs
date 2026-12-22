using Avalonia.Controls;
using Avalonia.Interactivity;

namespace TunnelTree.App.Views;

public partial class MainWindow : Window
{
    private SchemaInspectorWindow? _schemaInspector;

    public MainWindow()
    {
        InitializeComponent();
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
