using Avalonia.Controls;
using Avalonia.Interactivity;
using TunnelTree.App.ViewModels;

namespace TunnelTree.App.Views;

/// <summary>Separate editor for a stopped profile. Existing mutation commands retain
/// their original immediate-save semantics; Close is deliberately not labelled Cancel.</summary>
public partial class ProfileEditorWindow : Window
{
    public ProfileEditorWindow() => InitializeComponent();

    public ProfileEditorWindow(MainViewModel viewModel) : this() => DataContext = viewModel;

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
