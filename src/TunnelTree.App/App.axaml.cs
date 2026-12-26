using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.Services;
using TunnelTree.App.ViewModels;
using TunnelTree.App.Views;

namespace TunnelTree.App;

public partial class App : Application
{
    internal static SingleInstanceGuard? InstanceGuard { get; set; }
    private TrayIconController? _tray;
    private CancellationTokenSource? _activation;
    private MainWindow? _window;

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
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var startupSettings = SettingsIntegration.Load(SettingsIntegration.GetDefaultSettingsPath(), out _);
                Localization.LocalizationService.Apply(startupSettings.Language);
            }
            catch
            {
                Localization.LocalizationService.Apply(Localization.LocalizationService.System);
            }
            MainWindow window = new();
            _window = window;
            StartupTrace.Mark("MainWindowCreated");
            if (StartupTrace.Enabled)
            {
                window.Opened += (_, _) => StartupTrace.Complete();
            }
            desktop.MainWindow = window;
            var vm = (MainViewModel)window.DataContext!;
            try { WindowsStartupRegistration.Sync(vm.Settings.Tray.StartWithWindows); }
            catch (Exception ex) { ApplicationJournal.Current.Failure("Sync Windows startup", ex); }
            try { _tray = new TrayIconController(this, window, vm); }
            catch (Exception ex) { ApplicationJournal.Current.Failure("Create tray icon", ex); }
            if (OperatingSystem.IsWindows() && !vm.Settings.Tray.StartMinimized)
                window.Opened += (_, _) => Dispatcher.UIThread.Post(async () => await window.OfferEngineSetupAsync(), DispatcherPriority.Background);
            if (vm.Settings.Tray.StartMinimized)
            {
                window.Opened += (_, _) => window.HideToTray();
                Dispatcher.UIThread.Post(() => window.HideToTray(), DispatcherPriority.Loaded);
            }
            window.Closed += (_, _) =>
            {
                _tray?.Dispose();
                _tray = null;
                desktop.Shutdown();
            };
            desktop.ShutdownRequested += (_, e) =>
            {
                if (window.AllowClose) return;
                e.Cancel = true;
                window.RequestExit();
            };
            StartActivationListener();
        }

        base.OnFrameworkInitializationCompleted();
        StartupTrace.Mark("FrameworkInitializationCompletedReturned");
    }

    private void StartActivationListener()
    {
        if (InstanceGuard is not { IsPrimary: true } guard) return;
        _activation = new CancellationTokenSource();
        var token = _activation.Token;
        _ = Task.Run(() =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (guard.ActivateSignal.WaitOne(500))
                        Dispatcher.UIThread.Post(() => _window?.RestoreFromTray());
                }
                catch (ObjectDisposedException) { break; }
            }
        }, token);
    }

    public static void StopActivationListener(App app)
    {
        app._activation?.Cancel();
        app._activation?.Dispose();
        app._activation = null;
    }
}
