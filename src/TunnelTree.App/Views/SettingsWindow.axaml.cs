using Avalonia.Controls;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(MainViewModel main) : this()
    {
        var vm = new SettingsWindowViewModel(this, main);
        DataContext = vm;
        Opened += async (_, _) => await vm.DetectVersionCommand.ExecuteAsync(null);
    }
}
