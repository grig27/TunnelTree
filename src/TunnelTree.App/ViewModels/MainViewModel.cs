using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace TunnelTree.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    [ObservableProperty]
    public partial string Greeting { get; set; } = "Welcome to Avalonia!";

    [RelayCommand]
    private static void Exit() => Environment.Exit(0);

    [RelayCommand]
    private static void Copy() { }

    [RelayCommand]
    private static void Paste() { }

    [RelayCommand]
    private static void About() { }
}