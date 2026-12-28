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
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed record LanguageOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ThemeOption(string Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record PrimaryDnsOption(PrimaryDnsMode Id, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed partial class SettingsWindowViewModel : ViewModelBase
{
    private readonly SettingsWindow _window;
    private readonly MainViewModel _main;
    private readonly SingBoxBaseSettings _original;
    private bool _initializing = true;
    public LanguageOption[] LanguageOptions { get; } =
    [
        new(LocalizationService.System, LocalizationService.Get("Language_System")),
        new(LocalizationService.English, LocalizationService.Get("Language_English")),
        new(LocalizationService.Russian, LocalizationService.Get("Language_Russian"))
    ];
    public ThemeOption[] ThemeOptions { get; } =
    [
        new("System", LocalizationService.Get("Theme_System")),
        new("Light", LocalizationService.Get("Theme_Light")),
        new("Dark", LocalizationService.Get("Theme_Dark"))
    ];
    public string[] ProxyTypeOptions { get; } = ["mixed", "socks", "http"];
    public string[] LoggingLevelOptions { get; } = ["trace", "debug", "info", "warn", "error", "fatal", "panic"];

    [ObservableProperty] private LanguageOption? _selectedLanguage;
    [ObservableProperty] private ThemeOption? _selectedTheme;
    public string Language => SelectedLanguage?.Id ?? LocalizationService.System;
    public string Theme => SelectedTheme?.Id ?? "System";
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
    public PrimaryDnsOption[] PrimaryDnsOptions { get; } =
    [
        new(PrimaryDnsMode.System, LocalizationService.Get("Dns_ModeSystem")),
        new(PrimaryDnsMode.Direct, LocalizationService.Get("Dns_ModeDirect")),
        new(PrimaryDnsMode.DefaultExit, LocalizationService.Get("Dns_ModeDefaultExit"))
    ];
    [ObservableProperty] private PrimaryDnsOption? _selectedPrimaryDns;
    [ObservableProperty] private bool _bootstrapAutomatic;
    [ObservableProperty] private bool _monitorSystemDns = true;
    [ObservableProperty] private string _detectedDns = "";
    public bool ManualPrimaryDns => SelectedPrimaryDns?.Id != PrimaryDnsMode.System;
    public bool ManualBootstrapDns => !BootstrapAutomatic;
    public bool CanManageEngine => !_main.HasActiveProfiles;
    [ObservableProperty] private string _tunDns = "1.1.1.1";
    [ObservableProperty] private string _tunBootstrapDns = "1.1.1.1";
    [ObservableProperty] private bool _minimizeToTray = true;
    [ObservableProperty] private bool _closeToTray = true;
    [ObservableProperty] private bool _startMinimized;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private string _error = "";
    [ObservableProperty] private string _generatedConfigPreview = "";

    public SettingsWindowViewModel(SettingsWindow window, MainViewModel main)
    {
        _window = window;
        _main = main;
        var settings = main.Settings;
        _original = settings.BaseSettings;
        SelectedLanguage = LanguageOptions.FirstOrDefault(o => o.Id == ApplicationSettings.NormalizeLanguage(settings.Language)) ?? LanguageOptions[0];
        SelectedTheme = ThemeOptions.FirstOrDefault(o => o.Id == settings.Theme) ?? ThemeOptions[0];
        StorageDirectory = settings.StorageDirectory;
        SingBoxPath = settings.SingBoxPath;
        ProxyType = _original.LocalProxy?.Type.ToString().ToLowerInvariant() ?? "mixed";
        ProxyListenAddress = _original.LocalProxy?.ListenAddress ?? "127.0.0.1";
        ProxyListenPort = _original.LocalProxy?.ListenPort ?? 2080;
        LoggingEnabled = _original.Logging?.Enabled ?? true;
        LoggingLevel = _original.Logging?.Level == "warning" ? "warn" : _original.Logging?.Level ?? "info";
        LoggingTimestamp = _original.Logging?.Timestamp ?? true;
        var tun = _original.Tun ?? SingBoxRuntimePolicy.AutomaticTunSettings;
        TunDefault = tun.Enabled;
        TunName = tun.InterfaceName ?? SingBoxRuntimePolicy.DefaultTunSettings.InterfaceName!;
        TunAddresses = string.Join(", ", tun.Address.Count == 0 ? SingBoxRuntimePolicy.DefaultTunSettings.Address : tun.Address);
        TunMtu = tun.Mtu ?? 1500;
        TunStrictRoute = tun.Address.Count == 0 || tun.StrictRoute;
        SelectedPrimaryDns = PrimaryDnsOptions.Single(x => x.Id == tun.DnsMode);
        BootstrapAutomatic = tun.BootstrapDnsAutomatic;
        MonitorSystemDns = tun.MonitorSystemDns;
        TunDns = tun.DnsServer;
        TunBootstrapDns = tun.BootstrapDnsServer;
        MinimizeToTray = settings.Tray.MinimizeToTray;
        CloseToTray = settings.Tray.CloseToTray;
        StartMinimized = settings.Tray.StartMinimized;
        StartWithWindows = settings.Tray.StartWithWindows;
        _initializing = false;
        RefreshSystemDns();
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
    partial void OnSelectedPrimaryDnsChanged(PrimaryDnsOption? value) { OnPropertyChanged(nameof(ManualPrimaryDns)); UpdatePreview(); }
    partial void OnBootstrapAutomaticChanged(bool value) { OnPropertyChanged(nameof(ManualBootstrapDns)); UpdatePreview(); }

    [RelayCommand]
    private void RefreshSystemDns()
    {
        try
        {
            var snapshot = _main.ReadSystemDns(TunName);
            DetectedDns = snapshot.Primary is null ? LocalizationService.Get("Dns_NoneDetected") :
                LocalizationService.Format("Dns_Detected", snapshot.InterfaceName, string.Join(", ", snapshot.Servers), snapshot.Primary);
        }
        catch (Exception ex) { DetectedDns = UiText.Exception(ex); }
    }

    private SingBoxBaseSettings BuildSettings()
    {
        if (!SingBoxRuntimePolicy.IsLoopbackListenAddress(ProxyListenAddress)) throw new InvalidOperationException(LocalizationService.Get("Error_ListenLoopback"));
        if (!Enum.TryParse<LocalProxyType>(ProxyType, true, out var type) || !Enum.IsDefined(type)) throw new InvalidOperationException(LocalizationService.Get("Error_SelectProxyType"));
        if (string.IsNullOrWhiteSpace(TunName) || string.IsNullOrWhiteSpace(TunAddresses))
            throw new InvalidOperationException(LocalizationService.Get("Error_TunNameAddresses"));
        var tun = new TunSettings(TunDefault, TunName.Trim(),
            TunAddresses.Split(new[] { ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            TunMtu, true, TunStrictRoute, TunDns.Trim(), TunBootstrapDns.Trim(),
            SelectedPrimaryDns?.Id ?? PrimaryDnsMode.System, BootstrapAutomatic, MonitorSystemDns);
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
            catch (Exception ex) { GeneratedConfigPreview = UiText.Exception(ex); }
    }

    [RelayCommand]
    private async Task BrowseSingBoxAsync()
    {
        var items = await _window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = LocalizationService.Get("Dialog_SelectSingBox"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(LocalizationService.Get("FileType_Executable")) { Patterns = ["*.exe"] }]
        });
        if (items.FirstOrDefault() is { } file)
        {
            SingBoxPath = file.Path.LocalPath;
            await DetectVersionAsync();
        }
    }

    [RelayCommand]
    private async Task ManageEngineAsync()
    {
        if (!_main.CanChangeSettings || _main.HasActiveProfiles) return;
        try
        {
            var setup = new EngineSetupWindow(false, () => _main.CanChangeSettings && !_main.HasActiveProfiles);
            var selected = await setup.ShowDialog<string?>(_window);
            if (selected is null) return;
            SingBoxPath = selected;
            await DetectVersionAsync();
        }
        catch (Exception ex) { Error = UiText.Exception(ex); ApplicationJournal.Current.Failure("Engine setup dialog", ex); }
    }

    [RelayCommand]
    private async Task BrowseDataAsync()
    {
        var items = await _window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = LocalizationService.Get("Dialog_SelectDataDirectory"), AllowMultiple = false });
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
            if (path is null || !File.Exists(path)) { SingBoxVersion = LocalizationService.Get("Error_SingBoxNotFound"); return; }
            var info = new ProcessStartInfo { FileName = path, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add("version");
            using var process = Process.Start(info) ?? throw new InvalidOperationException(LocalizationService.Get("Error_SingBoxStart"));
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await process.WaitForExitAsync(timeout.Token); await Task.WhenAll(output, error).WaitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(entireProcessTree: true); throw new TimeoutException(LocalizationService.Get("Error_VersionTimeout")); }
            SingBoxVersion = process.ExitCode == 0 ? (await output).Trim() : (await error).Trim();
            var firstLine = SingBoxVersion.Split('\n', 2)[0].Trim();
            // The known version header is sufficient; do not persist arbitrary command output.
            ApplicationJournal.Current.Write("engine", $"Version command exit={process.ExitCode}" +
                (process.ExitCode == 0 && firstLine.StartsWith("sing-box version ", StringComparison.Ordinal) ? $"; {firstLine}" : ""));
        }
        catch (Exception ex) { SingBoxVersion = UiText.Exception(ex); ApplicationJournal.Current.Failure("Detect engine version", ex); }
    }

    [RelayCommand]
    private void Ok()
    {
        try
        {
            var settings = new ApplicationSettings(SettingsIntegration.PortablePath(StorageDirectory.Trim()), Language, Theme, SettingsIntegration.PortablePath(SingBoxPath.Trim()), BuildSettings(),
                tray: new TraySettings(MinimizeToTray, CloseToTray, StartMinimized, StartWithWindows));
            SingBoxConfigBuilder.BuildBase(SingBoxRuntimePolicy.CreateLoopbackOnlySettings(settings.BaseSettings));
            SingBoxConfigBuilder.BuildBase(SingBoxRuntimePolicy.CreateTunSettings(settings.BaseSettings));
            if (!string.IsNullOrWhiteSpace(settings.SingBoxPath) && !File.Exists(SettingsIntegration.ResolvePath(settings.SingBoxPath)))
                throw new InvalidOperationException(LocalizationService.Get("Error_EnginePathMissing"));
            if (!_main.ApplySettings(settings, out string error)) { Error = error; return; }
            _window.Close(true);
        }
        catch (Exception ex) { Error = UiText.Exception(ex); }
    }

    [RelayCommand] private void Cancel() => _window.Close(false);
}
