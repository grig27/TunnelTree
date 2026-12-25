using Avalonia;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.Services;

namespace TunnelTree.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static int Main(string[] args)
    {
        long entered = Stopwatch.GetTimestamp();
        if (args.Length == 1 && args[0] == "--native-aot-check")
            return Diagnostics.NativeAotCheck.Run();
        using var instance = SingleInstanceGuard.TryAcquire();
        if (!instance.IsPrimary)
        {
            SingleInstanceGuard.SignalExisting();
            return 0;
        }
        App.InstanceGuard = instance;
        StartupTrace.Begin(entered, DateTimeOffset.UtcNow);
        ApplicationJournal.Start(Path.Combine(AppContext.BaseDirectory, "data", "logs"));
        try
        {
            RunAvalonia(args);
            return 0;
        }
        catch (Exception ex)
        {
            ApplicationJournal.Current.Failure("Unhandled application error", ex);
            throw;
        }
        finally
        {
            if (Application.Current is App app) App.StopActivationListener(app);
            App.InstanceGuard = null;
            ApplicationJournal.Current.Write("app", "Application exiting.");
            // The UI lifetime has ended. Give the background file writer a bounded drain time.
            try { ApplicationJournal.Current.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); }
            catch { }
        }
    }

    // Keep Avalonia initialization out of Main's own JIT compilation.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunAvalonia(string[] args)
    {
        AppBuilder builder = BuildAvaloniaApp();
        StartupTrace.Mark("AvaloniaBuilderCreated");
        builder.StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
