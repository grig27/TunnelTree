using Avalonia.Controls;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    public SettingsWindow(string settingsPath)
    {
        InitializeComponent();
        DataContext = new SettingsWindowViewModel(settingsPath);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        // Cancel/close (X) must not save changes.
        // The ViewModel only persists on explicit OK.
    }
}
