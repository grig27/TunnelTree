using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.ViewModels;
using TunnelTree.App.Views;

namespace TunnelTree.App;

public partial class App : Application
{
    public override void Initialize()
    {
        StartupTrace.Mark("AppInitializeStarted");
        AvaloniaXamlLoader.Load(this);
        StartupTrace.Mark("AppInitializeCompleted");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        StartupTrace.Mark("FrameworkInitializationCompletedEntered");
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindow window = new();
            StartupTrace.Mark("MainWindowCreated");
            if (StartupTrace.Enabled)
            {
                window.Opened += (_, _) => StartupTrace.Complete();
            }
            desktop.MainWindow = window;
            desktop.ShutdownRequested += async (_, _) =>
            {
                if (window.DataContext is MainViewModel vm)
                {
                    try { await vm.StopOwnedProcessesAsync(); }
                    catch { /* best-effort */ }
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
        StartupTrace.Mark("FrameworkInitializationCompletedReturned");
    }
}