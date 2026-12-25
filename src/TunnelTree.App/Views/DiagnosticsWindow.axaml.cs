using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TunnelTree.App.Localization;
using TunnelTree.App.ViewModels;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly MainViewModel? _main;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly CancellationTokenSource _lifetime = new();
    private bool _refreshing, _refreshPending, _updatingProfiles, _networkBusy, _closed;
    private string? _lastId;
    private long _refreshEpoch;
    private SingBoxDiagnosticSnapshot? _snapshot;
    private string _overview = "", _network = "";
    private const int MaxPreviewChars = 24_000;

    public DiagnosticsWindow() => InitializeComponent();

    public DiagnosticsWindow(MainViewModel main) : this()
    {
        _main = main;
        UpdateProfiles(main.SelectedProfileId);
        ProfilePicker.SelectionChanged += async (_, e) =>
        {
            if (_updatingProfiles || !ReferenceEquals(e.Source, ProfilePicker)) return;
            ClearProfile();
            StateLabel.Text = LocalizationService.Get("Diag_Reading");
            if (_refreshing) _refreshPending = true;
            else await RefreshAsync();
        };
        Pages.SelectionChanged += async (_, e) =>
        {
            if (_closed || !ReferenceEquals(e.Source, Pages)) return;
            RenderSelectedPage();
            if (_refreshing) _refreshPending = true;
            else await RefreshAsync();
        };
        AutoRefresh.IsCheckedChanged += (_, _) =>
        {
            if (AutoRefresh.IsChecked == true) return;
            _refreshEpoch++;
            _refreshPending = false;
        };
        // A text selection must remain stable, even if a diagnostic request is already in flight.
        foreach (var box in new[] { OverviewBox, TrafficBox, ConnectionsBox, OutboundsBox, ConfigBox, CheckBoxText, LogTextBox })
        {
            box.AddHandler(InputElement.PointerPressedEvent, (_, _) => PauseAutoRefresh(), RoutingStrategies.Tunnel, handledEventsToo: true);
            box.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => PauseAutoRefresh(), RoutingStrategies.Tunnel, handledEventsToo: true);
            box.AddHandler(InputElement.KeyDownEvent, (_, _) => PauseAutoRefresh(), RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        _timer.Tick += async (_, _) => { if (AutoRefresh.IsChecked == true && WindowState != WindowState.Minimized) await RefreshAsync(); };
        Opened += async (_, _) =>
        {
            _timer.Start();
            await RefreshAsync();
        };
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => { _closed = true; _timer.Stop(); _lifetime.Cancel(); LocalizationService.LanguageChanged -= OnLanguageChanged; };
    }

    private void UpdateProfiles(string? preferredId = null)
    {
        if (_main is null) return;
        var profiles = _main.DiagnosticProfiles;
        string? selected = preferredId ?? (ProfilePicker.SelectedItem as VpnProfile)?.Id;
        if (ReferenceEquals(ProfilePicker.ItemsSource, profiles) ||
            (ProfilePicker.ItemsSource is System.Collections.Generic.IEnumerable<VpnProfile> current && current.SequenceEqual(profiles))) return;
        _updatingProfiles = true;
        try
        {
            ProfilePicker.ItemsSource = profiles;
            ProfilePicker.SelectedItem = profiles.FirstOrDefault(p => p.Id == selected) ?? profiles.FirstOrDefault();
        }
        finally { _updatingProfiles = false; }
    }

    private void PauseAutoRefresh()
    {
        if (AutoRefresh.IsChecked == true) AutoRefresh.IsChecked = false;
        else { _refreshEpoch++; _refreshPending = false; }
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e)
    {
        if (_refreshing) _refreshPending = true;
        else await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_main is null || _refreshing || _closed) return;
        _refreshing = true;
        long epoch = _refreshEpoch;
        try
        {
            UpdateProfiles();
            if (ProfilePicker.SelectedItem is not VpnProfile profile)
            {
                StateLabel.Text = LocalizationService.Get("Diag_NoProfile");
                ClearProfile();
                return;
            }
            if (_lastId != profile.Id) { ClearProfile(); _lastId = profile.Id; }
            var page = Pages.SelectedItem;
            string[] endpoints = page is TabItem selected ? EndpointsFor(selected.Content as TextBox) : Array.Empty<string>();
            var snapshot = await Task.Run(() => _main.GetDiagnosticsAsync(profile.Id, _lifetime.Token, endpoints), _lifetime.Token);
            if (_closed || epoch != _refreshEpoch || (ProfilePicker.SelectedItem as VpnProfile)?.Id != profile.Id || !ReferenceEquals(Pages.SelectedItem, page)) return;
            var info = snapshot.Info;
            var apiOk = snapshot.Api.Any(e => e.Succeeded);
            StateLabel.Text = $"{profile.Name} | {TrayPresentationState(info)} | {info.Mode} | PID {info.ProcessId?.ToString() ?? "—"} | API {(apiOk ? LocalizationService.Get("Diag_ApiAvailable") : snapshot.ApiPort is not null && endpoints.Length == 0 ? LocalizationService.Get("Diag_ApiNotQueried") : LocalizationService.Get("Diag_ApiUnavailable"))}";
            var overview = new StringBuilder()
                .AppendLine(LocalizationService.Format("Diag_Snapshot", snapshot.CapturedAtUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture)))
                .AppendLine(LocalizationService.Format("Diag_ProfileId", profile.Id))
                .AppendLine(LocalizationService.Format("Diag_Engine", snapshot.EnginePath ?? _main.DiagnosticEnginePath))
                .AppendLine(LocalizationService.Format("Diag_Os", Environment.OSVersion))
                .AppendLine(LocalizationService.Format("Diag_Admin", SingBoxRuntimePolicy.HasTunPrivileges()))
                .AppendLine(LocalizationService.Format("Diag_Mode", info.Mode))
                .AppendLine(LocalizationService.Format("Diag_State", TrayPresentationState(info)))
                .AppendLine(LocalizationService.Format("Diag_Pid", info.ProcessId?.ToString() ?? "—"))
                .AppendLine(LocalizationService.Format("Diag_Start", info.StartedAtUtc?.ToLocalTime().ToString("G", CultureInfo.CurrentCulture) ?? "—"))
                .AppendLine(LocalizationService.Format("Diag_Uptime", info.StartedAtUtc is { } start && info.ProcessId is not null ? (snapshot.CapturedAtUtc - start).ToString(@"d\.hh\:mm\:ss") : "—"))
                .AppendLine(LocalizationService.Format("Diag_ExitCode", info.ExitCode?.ToString() ?? "—"))
                .AppendLine(LocalizationService.Format("Diag_LastError", info.LastError ?? "—"))
                .AppendLine(LocalizationService.Format("Diag_LocalProxy", _main.DiagnosticProxy(profile.Id)))
                .AppendLine(LocalizationService.Format("Diag_ClashApi", snapshot.ApiPort is int port ? LocalizationService.Format("Diag_ApiAuthenticated", port) : LocalizationService.Get("Diag_ApiNotRunning")))
                .AppendLine(LocalizationService.Get("Diag_RunningNote"));
            if (snapshot.Metrics is { } metrics)
                overview.AppendLine(LocalizationService.Format("Diag_WorkingSet", (metrics.WorkingSetBytes / 1048576.0).ToString("F1", CultureInfo.CurrentCulture)))
                    .AppendLine(LocalizationService.Format("Diag_PrivateMemory", (metrics.PrivateMemoryBytes / 1048576.0).ToString("F1", CultureInfo.CurrentCulture)))
                    .AppendLine(LocalizationService.Format("Diag_CpuTime", metrics.CpuTime)).AppendLine(LocalizationService.Format("Diag_Threads", metrics.Threads));
            _snapshot = snapshot;
            _overview = overview.ToString();
            RenderSelectedPage();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) StateLabel.Text = LocalizationService.Format("Diag_RefreshFailed", ex.GetType().Name); }
        finally
        {
            _refreshing = false;
            if (_refreshPending && !_closed)
            {
                _refreshPending = false;
                await RefreshAsync();
            }
        }
    }

    private string[] EndpointsFor(TextBox? box)
    {
        if (box == OverviewBox) return ["version", "configs"];
        if (box == TrafficBox) return ["traffic", "memory"];
        if (box == ConnectionsBox) return ["connections"];
        if (box == OutboundsBox) return ["proxies", "rules"];
        return [];
    }

    private static string ApiText(SingBoxDiagnosticSnapshot snapshot, params string[] endpoints) =>
        snapshot.Api.Count == 0 ? (snapshot.ApiPort is null ? LocalizationService.Get("Diag_ApiOnlyRunning") : LocalizationService.Get("Diag_ReadingApi")) :
        string.Join("\n\n", endpoints.Select(endpoint =>
        {
            var value = snapshot.Api.FirstOrDefault(x => x.Endpoint == endpoint);
            return "/" + endpoint + (value?.Succeeded == true ? " — OK" : value is null ? " — " + LocalizationService.Get("Diag_NotSampled") : " — " + LocalizationService.Get("Diag_ApiUnavailable")) + "\n" + (value?.Text ?? LocalizationService.Get("Diag_RefreshToRead"));
        }));

    private void ClearProfile()
    {
        _snapshot = null; _overview = "";
        foreach (var box in new[] { OverviewBox, TrafficBox, ConnectionsBox, OutboundsBox, ConfigBox, CheckBoxText, LogTextBox })
            box.Text = "";
    }

    private string FullText(TextBox box)
    {
        if (box == NetworkBox) return _network;
        if (_snapshot is not { } snapshot || _main is null) return "";
        string id = snapshot.Info.ProfileId;
        if (box == OverviewBox) return _overview + "\n" + ApiText(snapshot, "version", "configs");
        if (box == TrafficBox) return ApiText(snapshot, "traffic", "memory");
        if (box == ConnectionsBox) return ApiText(snapshot, "connections");
        if (box == OutboundsBox) return ApiText(snapshot, "proxies", "rules");
        if (box == ConfigBox) return string.IsNullOrEmpty(snapshot.RuntimeJson) ? _main.DiagnosticPreview(id) : snapshot.RuntimeJson;
        if (box == CheckBoxText) return LocalizationService.Get("Diag_StartPreflight") + "\n" + snapshot.Preflight + "\n" + LocalizationService.Get("Diag_ManualCheck") + "\n" + _main.DiagnosticCheck(id);
        if (box == LogTextBox) return _main.DiagnosticLog(id);
        return "";
    }

    private void RenderSelectedPage()
    {
        if (_closed || Pages.SelectedItem is not TabItem tab) return;
        var box = tab.Content as TextBox ?? NetworkBox;
        // Never relayout megabytes of text on every poll; full bounded API response remains copyable.
        if (box == NetworkBox) return;
        string text = FullText(box);
        SetText(box, text, box == LogTextBox);
    }

    private static void SetText(TextBox box, string text, bool tail = false)
    {
        if (text.Length > MaxPreviewChars)
        {
            string notice = LocalizationService.Get("Diag_PreviewLimited");
            text = tail ? notice + "\n" + text[^MaxPreviewChars..] : text[..MaxPreviewChars] + "\n" + notice;
        }
        if (box.Text == text) return;
        int caret = box.CaretIndex;
        box.Text = text;
        box.CaretIndex = Math.Min(caret, text.Length);
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || Pages.SelectedItem is not TabItem tab) return;
        var box = tab.Content as TextBox ?? NetworkBox;
        try
        {
            await Clipboard.SetTextAsync(FullText(box));
            Footer.Text = LocalizationService.Get("Diag_Copied");
        }
        catch { Footer.Text = LocalizationService.Get("Diag_CopyFailed"); }
    }

    private async void OnNetwork(object? sender, RoutedEventArgs e)
    {
        if (_networkBusy || _closed) return;
        _networkBusy = true;
        try
        {
            _network = LocalizationService.Get("Diag_ReadingNetwork");
            NetworkBox.Text = _network;
            var result = await Task.Run(() => CollectNetworkAsync(_lifetime.Token), _lifetime.Token);
            if (!_closed) { _network = result; SetText(NetworkBox, result); }
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) { _network = LocalizationService.Format("Diag_NetworkFailed", ex.GetType().Name); SetText(NetworkBox, _network); } }
        finally { _networkBusy = false; }
    }

    private static async Task<string> CollectNetworkAsync(CancellationToken token)
    {
        var text = new StringBuilder().AppendLine(LocalizationService.Format("Diag_Snapshot", DateTime.Now.ToString("G", CultureInfo.CurrentCulture))).AppendLine(LocalizationService.Get("Diag_NetworkInterfaces"));
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            token.ThrowIfCancellationRequested();
            text.AppendLine().AppendLine($"{adapter.Name} | {adapter.NetworkInterfaceType} | {adapter.OperationalStatus}").AppendLine(adapter.Description);
            try
            {
                var ip = adapter.GetIPProperties();
                text.AppendLine(LocalizationService.Format("Diag_Addresses", string.Join(", ", ip.UnicastAddresses.Select(a => a.Address + "/" + a.PrefixLength))));
                text.AppendLine(LocalizationService.Format("Diag_Gateways", string.Join(", ", ip.GatewayAddresses.Select(a => a.Address))));
                text.AppendLine(LocalizationService.Format("Diag_Dns", string.Join(", ", ip.DnsAddresses)));
                var stats = adapter.GetIPStatistics();
                text.AppendLine(LocalizationService.Format("Diag_RxTx", stats.BytesReceived, stats.BytesSent));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { text.AppendLine(LocalizationService.Get("Diag_DetailsUnavailable")); }
        }
        if (!OperatingSystem.IsWindows()) return text.ToString();
        // This is a read-only OS command. No route changes or external probes.
        text.AppendLine().AppendLine(LocalizationService.Get("Diag_RoutePrint"));
        string exe = Path.Combine(Environment.SystemDirectory, "route.exe");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("print");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { info.StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch (ArgumentException) { }
        using var process = Process.Start(info);
        if (process is null) return text.AppendLine(LocalizationService.Get("Diag_RouteFailed")).ToString();
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(output, error).WaitAsync(timeout.Token);
            text.AppendLine(await output).AppendLine(await error);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            token.ThrowIfCancellationRequested();
            text.AppendLine(LocalizationService.Get("Diag_RouteTimeout"));
        }
        return text.ToString();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        if (_snapshot is not null) RenderSelectedPage();
        else if (string.IsNullOrEmpty(StateLabel.Text) || StateLabel.Text == "No profile selected." || StateLabel.Text == LocalizationService.Get("Diag_NoProfile"))
            StateLabel.Text = LocalizationService.Get("Diag_NoProfile");
    }

    private static string TrayPresentationState(SingBoxProcessInfo info) =>
        TunnelTree.App.Models.TrayPresentation.ProcessStateText(info.State);
}
