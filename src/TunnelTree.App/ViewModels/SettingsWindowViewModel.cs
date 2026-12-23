using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TunnelTree.Core;

namespace TunnelTree.App.ViewModels;

public sealed partial class SettingsWindowViewModel : ViewModelBase
{
    private readonly string _settingsPath;
    private ApplicationSettings _settings;
    private SingBoxBaseSettings? _baseSettings;

    // General
    [ObservableProperty] private string _language = "en-US";
    [ObservableProperty] private string _theme = "System";
    [ObservableProperty] private string _storageDirectory = string.Empty;
    [ObservableProperty] private string _storageDirectoryError = string.Empty;

    public IReadOnlyList<string> LanguageOptions { get; } = new[] { "en-US", "ru-RU" };
    public IReadOnlyList<string> ThemeOptions { get; } = new[] { "System", "Light", "Dark" };
    public IReadOnlyList<string> ProxyTypeOptions { get; } = new[] { "mixed", "socks", "http" };
    public IReadOnlyList<string> LoggingLevelOptions { get; } = new[] { "info", "debug", "warning", "error", "silent" };

    // Engine
    [ObservableProperty] private string _singBoxPath = string.Empty;
    [ObservableProperty] private string _singBoxVersion = string.Empty;
    [ObservableProperty] private string _singBoxPathError = string.Empty;

    // Proxy
    [ObservableProperty] private bool _proxyEnabled;
    [ObservableProperty] private string _proxyType = "mixed";
    [ObservableProperty] private string _proxyListenAddress = "127.0.0.1";
    [ObservableProperty] private int _proxyListenPort = 2080;
    [ObservableProperty] private bool _systemProxyEnabled;

    // TUN
    [ObservableProperty] private bool _tunEnabled;
    [ObservableProperty] private string _tunInterfaceName = "tun0";
    [ObservableProperty] private string _tunAddress = "10.0.0.1/24";
    [ObservableProperty] private int _tunMtu = 1420;
    [ObservableProperty] private bool _tunAutoRoute = true;
    [ObservableProperty] private bool _tunStrictRoute = true;

    // Logging
    [ObservableProperty] private bool _loggingEnabled;
    [ObservableProperty] private string _loggingLevel = "info";
    [ObservableProperty] private bool _loggingTimestamp;
    [ObservableProperty] private string _loggingOutput = string.Empty;

    // Read-only preview
    [ObservableProperty] private string _generatedConfigPreview = string.Empty;

    public SettingsWindowViewModel(string settingsPath)
    {
        _settingsPath = settingsPath ?? throw new ArgumentNullException(nameof(settingsPath));
        var result = ApplicationSettingsStorage.Load(_settingsPath);
        _settings = result.Settings ?? new ApplicationSettings(ApplicationSettings.FormatVersion, GetDefaultStorageDirectory());

        StorageDirectory = _settings.StorageDirectory;

        // Загрузка SingBoxBaseSettings из хранилища (если есть) или дефолты
        var baseResult = SingBoxBaseSettings.TryRead(new JsonObject());
        _baseSettings = baseResult.Settings ?? new SingBoxBaseSettings();

        // Применяем типизированные значения к свойствам
        ProxyEnabled = _baseSettings.LocalProxy?.Enabled ?? false;
        ProxyType = Enum.TryParse<LocalProxyType>(_baseSettings.LocalProxy?.Type.ToString(), out var pt) ? pt.ToString().ToLowerInvariant() : "mixed";
        ProxyListenAddress = _baseSettings.LocalProxy?.ListenAddress ?? "127.0.0.1";
        ProxyListenPort = _baseSettings.LocalProxy?.ListenPort ?? 2080;
        SystemProxyEnabled = _baseSettings.SystemProxy?.Enabled ?? false;

        TunEnabled = _baseSettings.Tun?.Enabled ?? false;
        TunInterfaceName = _baseSettings.Tun?.InterfaceName ?? "tun0";
        TunAddress = _baseSettings.Tun?.Address is { Count: > 0 } addr ? string.Join(",", addr) : "10.0.0.1/24";
        TunMtu = _baseSettings.Tun?.Mtu ?? 1420;
        TunAutoRoute = _baseSettings.Tun?.AutoRoute ?? true;
        TunStrictRoute = _baseSettings.Tun?.StrictRoute ?? true;

        LoggingEnabled = _baseSettings.Logging?.Enabled ?? false;
        LoggingLevel = _baseSettings.Logging?.Level ?? "info";
        LoggingTimestamp = _baseSettings.Logging?.Timestamp ?? false;
        LoggingOutput = _baseSettings.Logging?.Output ?? string.Empty;

        UpdatePreview();
    }

    partial void OnProxyEnabledChanged(bool value) => UpdatePreview();
    partial void OnProxyTypeChanged(string value) => UpdatePreview();
    partial void OnProxyListenAddressChanged(string value) => UpdatePreview();
    partial void OnProxyListenPortChanged(int value) => UpdatePreview();
    partial void OnSystemProxyEnabledChanged(bool value) => UpdatePreview();
    partial void OnTunEnabledChanged(bool value) => UpdatePreview();
    partial void OnTunInterfaceNameChanged(string value) => UpdatePreview();
    partial void OnTunAddressChanged(string value) => UpdatePreview();
    partial void OnTunMtuChanged(int value) => UpdatePreview();
    partial void OnTunAutoRouteChanged(bool value) => UpdatePreview();
    partial void OnTunStrictRouteChanged(bool value) => UpdatePreview();
    partial void OnLoggingEnabledChanged(bool value) => UpdatePreview();
    partial void OnLoggingLevelChanged(string value) => UpdatePreview();
    partial void OnLoggingTimestampChanged(bool value) => UpdatePreview();
    partial void OnLoggingOutputChanged(string value) => UpdatePreview();

    private void UpdatePreview()
    {
        try
        {
            var baseSettings = BuildBaseSettingsFromForm();
            var json = baseSettings.WriteJson();
            GeneratedConfigPreview = json.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            GeneratedConfigPreview = "Preview unavailable.";
        }
    }

    private SingBoxBaseSettings BuildBaseSettingsFromForm()
    {
        var logging = new LoggingSettings(LoggingEnabled, LoggingLevel, LoggingTimestamp, LoggingOutput);
        var localProxy = new LocalProxySettings(ProxyEnabled, Enum.TryParse<LocalProxyType>(ProxyType, true, out var pt) ? pt : LocalProxyType.Mixed, ProxyListenAddress, ProxyListenPort);
        var systemProxy = new SystemProxySettings(SystemProxyEnabled);
        var tunAddressList = new List<string>();
        if (!string.IsNullOrWhiteSpace(TunAddress))
        {
            foreach (var part in TunAddress.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                tunAddressList.Add(part);
        }
        var tun = new TunSettings(TunEnabled, TunInterfaceName, tunAddressList, TunMtu, TunAutoRoute, TunStrictRoute);
        return new SingBoxBaseSettings(logging, localProxy, systemProxy, tun, _baseSettings?.Log, _baseSettings?.Dns, _baseSettings?.Inbounds, _baseSettings?.Outbounds, _baseSettings?.Route, _baseSettings?.Experimental);
    }

    [RelayCommand]
    private async Task BrowseSingBoxAsync()
    {
        if (Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            || desktop.MainWindow is null)
        {
            return;
        }

        var files = await desktop.MainWindow.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Select sing-box.exe",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new Avalonia.Platform.Storage.FilePickerFileType("Executable")
                {
                    Patterns = new[] { "*.exe" }
                }
            }
        });

        var file = files?.FirstOrDefault();
        if (file is null)
        {
            return;
        }

        SingBoxPath = file?.Path?.LocalPath ?? string.Empty;
        DetectVersion();
    }

    private void DetectVersion()
    {
        if (File.Exists(SingBoxPath))
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = SingBoxPath,
                    Arguments = "version",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = System.Diagnostics.Process.Start(psi);
                if (proc != null)
                {
                    proc.WaitForExit(2000);
                    SingBoxVersion = proc.StandardOutput.ReadLine()?.Trim() ?? "unknown";
                }
                else
                {
                    SingBoxVersion = "unknown";
                }
            }
            catch
            {
                SingBoxVersion = "unknown";
            }
        }
        else
        {
            SingBoxVersion = "not found";
        }
    }

    [RelayCommand]
    private async Task OkAsync()
    {
        StorageDirectoryError = string.Empty;
        SingBoxPathError = string.Empty;

        if (string.IsNullOrWhiteSpace(StorageDirectory))
        {
            StorageDirectoryError = "Storage directory must not be empty.";
            return;
        }
        try
        {
            if (!Directory.Exists(StorageDirectory))
                Directory.CreateDirectory(StorageDirectory);
        }
        catch (Exception ex)
        {
            StorageDirectoryError = $"Cannot create storage directory: {ex.Message}";
            return;
        }

        if (string.IsNullOrWhiteSpace(SingBoxPath))
        {
            SingBoxPathError = "sing-box.exe path must not be empty.";
            return;
        }
        if (!File.Exists(SingBoxPath))
        {
            SingBoxPathError = "sing-box.exe not found at the specified path.";
            return;
        }

        var updatedBase = BuildBaseSettingsFromForm();

        // Валидация через SingBoxConfigBuilder вместо простой проверки порта.
        try
        {
            SingBoxConfigBuilder.BuildBase(updatedBase);
        }
        catch (InvalidOperationException ex)
        {
            SingBoxPathError = ex.Message;
            return;
        }

        var updatedSettings = new ApplicationSettings(_settings.Version, StorageDirectory, _settings.Connections, Language, Theme, SingBoxPath);

        // Сохраняем ApplicationSettings (каталог данных, версия, каталог подключений, язык, тема, путь к ядру)
        ApplicationSettingsStorage.Save(updatedSettings, _settingsPath);

        // Сохраняем SingBoxBaseSettings отдельно (в том же каталоге, рядом с settings.json)
        var basePath = Path.Combine(Path.GetDirectoryName(_settingsPath) ?? ".", "singbox-base.json");
        var baseJson = updatedBase.WriteJson();
        var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(basePath, System.Text.Json.JsonSerializer.Serialize(baseJson, options));

        // Закрываем окно с результатом
        CloseWindow(true);
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseWindow(false);
    }

    private void CloseWindow(bool dialogResult)
    {
        if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            foreach (var w in desktop.Windows)
            {
                if (w is Views.SettingsWindow sw)
                {
                    sw.Close(dialogResult);
                    break;
                }
            }
        }
    }

    private static string GetDefaultStorageDirectory() => Path.Combine(AppContext.BaseDirectory, "data");
}
