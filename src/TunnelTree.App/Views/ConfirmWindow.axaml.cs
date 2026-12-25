using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.App.Localization;

namespace TunnelTree.App.Views;

public sealed partial class ConfirmWindow : Window
{
    public ConfirmWindow()
        : this(LocalizationService.Get("Common_Confirm"), string.Empty)
    {
    }

    public ConfirmWindow(string title, string message, bool defaultYes = true)
    {
        InitializeComponent();
        DataContext = new ConfirmViewModel(this, title, message, defaultYes);
    }

    public Task<bool?> ShowDialogAndGetResult(Window owner)
    {
        return ShowDialog<bool?>(owner);
    }
}

public sealed partial class ConfirmViewModel : ObservableObject
{
    private readonly ConfirmWindow _window;

    public string Title { get; }
    public string Message { get; }
    public bool DefaultYes { get; }
    public bool DefaultNo => !DefaultYes;

    public ConfirmViewModel(ConfirmWindow window, string title, string message, bool defaultYes = true)
    {
        _window = window;
        Title = title;
        Message = message;
        DefaultYes = defaultYes;
    }

    [RelayCommand]
    private void Yes() => _window.Close(true);

    [RelayCommand]
    private void No() => _window.Close(false);
}
