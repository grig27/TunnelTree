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
            StateLabel.Text = "Reading profile diagnostics…";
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
        Closed += (_, _) => { _closed = true; _timer.Stop(); _lifetime.Cancel(); };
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
                StateLabel.Text = "No profile selected.";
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
            StateLabel.Text = $"{profile.Name} | {info.State} | {info.Mode} | PID {info.ProcessId?.ToString() ?? "—"} | API {(apiOk ? "available" : snapshot.ApiPort is not null && endpoints.Length == 0 ? "not queried on this tab" : "unavailable")}";
            var overview = new StringBuilder()
                .AppendLine($"Snapshot: {snapshot.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}")
                .AppendLine($"Profile ID: {profile.Id}")
                .AppendLine($"Engine: {snapshot.EnginePath ?? _main.DiagnosticEnginePath}")
                .AppendLine($"OS: {Environment.OSVersion}")
                .AppendLine($"Windows administrator: {SingBoxRuntimePolicy.HasTunPrivileges()}")
                .AppendLine($"Mode: {info.Mode}")
                .AppendLine($"State: {info.State}")
                .AppendLine($"PID: {info.ProcessId?.ToString() ?? "—"}")
                .AppendLine($"Start: {info.StartedAtUtc?.ToLocalTime().ToString("G") ?? "—"}")
                .AppendLine($"Uptime: {(info.StartedAtUtc is { } start && info.ProcessId is not null ? (snapshot.CapturedAtUtc - start).ToString(@"d\.hh\:mm\:ss") : "—")}")
                .AppendLine($"Exit code: {info.ExitCode?.ToString() ?? "—"}")
                .AppendLine($"Last error: {info.LastError ?? "—"}")
                .AppendLine($"Local proxy: {_main.DiagnosticProxy(profile.Id)}")
                .AppendLine($"Clash API: {(snapshot.ApiPort is int port ? $"127.0.0.1:{port} (authenticated)" : "not running")}")
                .AppendLine("Process running / API available do not imply VPN connectivity.");
            if (snapshot.Metrics is { } metrics)
                overview.AppendLine($"Working set: {metrics.WorkingSetBytes / 1048576.0:F1} MiB")
                    .AppendLine($"Private memory: {metrics.PrivateMemoryBytes / 1048576.0:F1} MiB")
                    .AppendLine($"CPU time: {metrics.CpuTime}").AppendLine($"Threads: {metrics.Threads}");
            _snapshot = snapshot;
            _overview = overview.ToString();
            RenderSelectedPage();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) StateLabel.Text = "Diagnostic refresh failed: " + ex.GetType().Name; }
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
        snapshot.Api.Count == 0 ? (snapshot.ApiPort is null ? "API data is available only for a running session." : "Reading selected API endpoints…") :
        string.Join("\n\n", endpoints.Select(endpoint =>
        {
            var value = snapshot.Api.FirstOrDefault(x => x.Endpoint == endpoint);
            return "/" + endpoint + (value?.Succeeded == true ? " — OK" : value is null ? " — not sampled yet" : " — unavailable") + "\n" + (value?.Text ?? "Refresh to read this endpoint.");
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
        if (box == CheckBoxText) return "Start preflight:\n" + snapshot.Preflight + "\nManual check:\n" + _main.DiagnosticCheck(id);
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
            const string notice = "[Preview limited. Use Copy tab for the full captured response.]";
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
            Footer.Text = "Copied. Review diagnostic addresses and domains before sharing.";
        }
        catch { Footer.Text = "Could not copy diagnostics."; }
    }

    private async void OnNetwork(object? sender, RoutedEventArgs e)
    {
        if (_networkBusy || _closed) return;
        _networkBusy = true;
        try
        {
            _network = "Reading interfaces and routes…";
            NetworkBox.Text = _network;
            var result = await Task.Run(() => CollectNetworkAsync(_lifetime.Token), _lifetime.Token);
            if (!_closed) { _network = result; SetText(NetworkBox, result); }
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) { _network = "Network diagnostic failed: " + ex.GetType().Name; SetText(NetworkBox, _network); } }
        finally { _networkBusy = false; }
    }

    private static async Task<string> CollectNetworkAsync(CancellationToken token)
    {
        var text = new StringBuilder().AppendLine($"Snapshot: {DateTime.Now:G}").AppendLine("Network interfaces");
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            token.ThrowIfCancellationRequested();
            text.AppendLine().AppendLine($"{adapter.Name} | {adapter.NetworkInterfaceType} | {adapter.OperationalStatus}").AppendLine(adapter.Description);
            try
            {
                var ip = adapter.GetIPProperties();
                text.AppendLine("  Addresses: " + string.Join(", ", ip.UnicastAddresses.Select(a => a.Address + "/" + a.PrefixLength)));
                text.AppendLine("  Gateways: " + string.Join(", ", ip.GatewayAddresses.Select(a => a.Address)));
                text.AppendLine("  DNS: " + string.Join(", ", ip.DnsAddresses));
                var stats = adapter.GetIPStatistics();
                text.AppendLine($"  RX: {stats.BytesReceived} bytes; TX: {stats.BytesSent} bytes");
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException) { text.AppendLine("  Details unavailable."); }
        }
        if (!OperatingSystem.IsWindows()) return text.ToString();
        // This is a read-only OS command. No route changes or external probes.
        text.AppendLine().AppendLine("Windows routing table (route print)");
        string exe = Path.Combine(Environment.SystemDirectory, "route.exe");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add("print");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { info.StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch (ArgumentException) { }
        using var process = Process.Start(info);
        if (process is null) return text.AppendLine("route.exe did not start.").ToString();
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
            text.AppendLine("route.exe timed out.");
        }
        return text.ToString();
    }
}
