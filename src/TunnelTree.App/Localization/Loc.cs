using System.ComponentModel;
using System.Globalization;

namespace TunnelTree.App.Localization;

/// <summary>Bindable lookup used by AXAML. Raises Item[] when the UI language changes.</summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static Loc Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string this[string key] => LocalizationService.Get(key);

    public CultureInfo Culture => LocalizationService.UiCulture;

    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
