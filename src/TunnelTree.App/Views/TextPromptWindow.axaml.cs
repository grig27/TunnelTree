using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.App.Localization;

namespace TunnelTree.App.Views;

public sealed partial class TextPromptWindow : Window
{
    public TextPromptWindow()
        : this(LocalizationService.Get("Common_Prompt"), string.Empty, string.Empty)
    {
    }

    public TextPromptWindow(string title, string message, string? initialText = "")
    {
        InitializeComponent();
        DataContext = new TextPromptViewModel(this, title, message, initialText ?? string.Empty);
    }

    public Task<string?> ShowDialogAndGetResult(Window owner)
    {
        return ShowDialog<string?>(owner);
    }
}

public sealed partial class TextPromptViewModel : ObservableObject
{
    private readonly TextPromptWindow _window;
    private string _text;

    public string Title { get; }
    public string Message { get; }
    public string Text { get => _text; set => SetProperty(ref _text, value); }

    public TextPromptViewModel(TextPromptWindow window, string title, string message, string initialText)
    {
        _window = window;
        Title = title;
        Message = message;
        _text = initialText;
    }

    [RelayCommand]
    private void Ok() => _window.Close(Text);

    [RelayCommand]
    private void Cancel() => _window.Close(null);
}
