using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.App.Views;
using TunnelTree.App.Diagnostics;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed partial class SettingsWindowViewModel : ViewModelBase
{
    private readonly SettingsWindow _window;
    private readonly MainViewModel _main;
    private readonly SingBoxBaseSettings _original;
    private bool _initializing = true;
    public string[] LanguageOptions { get; } = ["en-US", "ru-RU"];
    public string[] ThemeOptions { get; } = ["System", "Light", "Dark"];
    public string[] ProxyTypeOptions { get; } = ["mixed", "socks", "http"];
    public string[] LoggingLevelOptions { get; } = ["trace", "debug", "info", "warn", "error", "fatal", "panic"];

    [ObservableProperty] private string _language = "ru-RU";
    [ObservableProperty] private string _theme = "System";
    [ObservableProperty] private string _storageDirectory = "data";
    [ObservableProperty] private string _singBoxPath = "";
    [ObservableProperty] private string _singBoxVersion = "";
    [ObservableProperty] private string _proxyType = "mixed";
    [ObservableProperty] private string _proxyListenAddress = "127.0.0.1";
    [ObservableProperty] private int _proxyListenPort = 2080;
    [ObservableProperty] private bool _loggingEnabled = true;
    [ObservableProperty] private string _loggingLevel = "info";
    [ObservableProperty] private bool _loggingTimestamp = true;
    [ObservableProperty] private bool _tunDefault;
    [ObservableProperty] private string _tunName = "TunnelTree";
    [ObservableProperty] private string _tunAddresses = "172.19.0.1/30, fdfe:dcba:9876::1/126";
    [ObservableProperty] private int _tunMtu = 1500;
    [ObservableProperty] private bool _tunStrictRoute = true;
    [ObservableProperty] private string _tunDns = "1.1.1.1";
    [ObservableProperty] private string _tunBootstrapDns = "1.1.1.1";
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _generatedConfigPreview = "";

    public SettingsWindowViewModel(SettingsWindow window, MainViewModel main)
    {
        _window = window;
        _main = main;
        var settings = main.Settings;
        _original = settings.BaseSettings;
        Language = settings.Language;
        Theme = settings.Theme;
        StorageDirectory = settings.StorageDirectory;
        SingBoxPath = settings.SingBoxPath;
        ProxyType = _original.LocalProxy?.Type.ToString().ToLowerInvariant() ?? "mixed";
        ProxyListenAddress = _original.LocalProxy?.ListenAddress ?? "127.0.0.1";
        ProxyListenPort = _original.LocalProxy?.ListenPort ?? 2080;
        LoggingEnabled = _original.Logging?.Enabled ?? true;
        LoggingLevel = _original.Logging?.Level == "warning" ? "warn" : _original.Logging?.Level ?? "info";
        LoggingTimestamp = _original.Logging?.Timestamp ?? true;
        var tun = _original.Tun ?? SingBoxRuntimePolicy.DefaultTunSettings;
        TunDefault = tun.Enabled;
        TunName = tun.InterfaceName ?? SingBoxRuntimePolicy.DefaultTunSettings.InterfaceName!;
        TunAddresses = string.Join(", ", tun.Address.Count == 0 ? SingBoxRuntimePolicy.DefaultTunSettings.Address : tun.Address);
        TunMtu = tun.Mtu ?? 1500;
        TunStrictRoute = tun.Address.Count == 0 || tun.StrictRoute;
        TunDns = tun.DnsServer;
        TunBootstrapDns = tun.BootstrapDnsServer;
        _initializing = false;
        UpdatePreview();
    }

    partial void OnProxyTypeChanged(string value) => UpdatePreview();
    partial void OnProxyListenAddressChanged(string value) => UpdatePreview();
    partial void OnProxyListenPortChanged(int value) => UpdatePreview();
    partial void OnLoggingEnabledChanged(bool value) => UpdatePreview();
    partial void OnLoggingLevelChanged(string value) => UpdatePreview();
    partial void OnLoggingTimestampChanged(bool value) => UpdatePreview();

    partial void OnTunDefaultChanged(bool value) => UpdatePreview();
    partial void OnTunNameChanged(string value) => UpdatePreview();
    partial void OnTunAddressesChanged(string value) => UpdatePreview();
    partial void OnTunMtuChanged(int value) => UpdatePreview();
    partial void OnTunStrictRouteChanged(bool value) => UpdatePreview();
    partial void OnTunDnsChanged(string value) => UpdatePreview();
    partial void OnTunBootstrapDnsChanged(string value) => UpdatePreview();

    private SingBoxBaseSettings BuildSettings()
    {
        if (!SingBoxRuntimePolicy.IsLoopbackListenAddress(ProxyListenAddress)) throw new InvalidOperationException("Listen address must be loopback (127.0.0.1 or ::1).");
        if (!Enum.TryParse<LocalProxyType>(ProxyType, true, out var type) || !Enum.IsDefined(type)) throw new InvalidOperationException("Select proxy type.");
        if (string.IsNullOrWhiteSpace(TunName) || string.IsNullOrWhiteSpace(TunAddresses))
            throw new InvalidOperationException("TUN interface name and addresses are required.");
        var tun = new TunSettings(TunDefault, TunName.Trim(),
            TunAddresses.Split(new[] { ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            TunMtu, true, TunStrictRoute, TunDns.Trim(), TunBootstrapDns.Trim());
        return new SingBoxBaseSettings(new LoggingSettings(LoggingEnabled, LoggingLevel, LoggingTimestamp), new LocalProxySettings(true, type, ProxyListenAddress, ProxyListenPort),
            new SystemProxySettings(false), tun,
            _original.Log, _original.Dns, _original.Inbounds, _original.Outbounds, _original.Route, _original.Experimental);
    }

    private void UpdatePreview()
    {
        if (_initializing) return;
        try
        {
            var settings = BuildSettings();
            var json = SingBoxConfigBuilder.BuildBase(TunDefault ? SingBoxRuntimePolicy.CreateTunSettings(settings) : SingBoxRuntimePolicy.CreateLoopbackOnlySettings(settings));
            GeneratedConfigPreview = json.ToJsonString(TunnelTree.Core.TunnelTreeJson.Indented);
        }
        catch (Exception ex) { GeneratedConfigPreview = ex.Message; }
    }

    [RelayCommand]
    private async Task BrowseSingBoxAsync()
    {
        var items = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select sing-box.exe", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Executable") { Patterns = ["*.exe"] }]
        });
        if (items.FirstOrDefault() is { } file)
        {
            SingBoxPath = file.Path.LocalPath;
            await DetectVersionAsync();
        }
    }

    [RelayCommand]
    private async Task BrowseDataAsync()
    {
        var items = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select data directory", AllowMultiple = false });
        if (items.FirstOrDefault() is { } folder) StorageDirectory = folder.Path.LocalPath;
    }

    [RelayCommand]
    private async Task DetectVersionAsync()
    {
        try
        {
            var location = SingBoxEngineLocator.Locate(new ApplicationSettings(StorageDirectory, singBoxPath: SingBoxPath));
            ApplicationJournal.Current.Engine("Detect version", location);
            var path = location.Path;
            if (path is null || !File.Exists(path)) { SingBoxVersion = "sing-box not found"; return; }
            var info = new ProcessStartInfo { FileName = path, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add("version");
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start sing-box.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(timeout.Token); await Task.WhenAll(output, error).WaitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw new TimeoutException("Version detection timed out."); }
            SingBoxVersion = process.ExitCode == 0 ? (await output).Trim() : (await error).Trim();
            var firstLine = SingBoxVersion.Split('\n', 2)[0].Trim();
            // The known version header is sufficient; do not persist arbitrary command output.
            ApplicationJournal.Current.Write("engine", $"Version command exit={process.ExitCode}" +
                (process.ExitCode == 0 && firstLine.StartsWith("sing-box version ", StringComparison.Ordinal) ? $"; {firstLine}" : ""));
        }
        catch (Exception ex) { SingBoxVersion = ex.Message; ApplicationJournal.Current.Failure("Detect engine version", ex); }
    }

    [RelayCommand]
    private void Ok()
    {
        try
        {
            var settings = new ApplicationSettings(SettingsIntegration.PortablePath(StorageDirectory.Trim()), Language, Theme, SettingsIntegration.PortablePath(SingBoxPath.Trim()), BuildSettings());
            SingBoxConfigBuilder.BuildBase(SingBoxRuntimePolicy.CreateLoopbackOnlySettings(settings.BaseSettings));
            SingBoxConfigBuilder.BuildBase(SingBoxRuntimePolicy.CreateTunSettings(settings.BaseSettings));
            if (!string.IsNullOrWhiteSpace(settings.SingBoxPath) && !File.Exists(SettingsIntegration.ResolvePath(settings.SingBoxPath)))
                throw new InvalidOperationException("Configured engine path does not exist.");
            if (!_main.ApplySettings(settings, out string error)) { Error = error; return; }
            _window.Close(true);
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    [RelayCommand] private void Cancel() => _window.Close(false);
}
