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
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using TunnelTree.App.ViewModels;
using TunnelTree.Core;

namespace TunnelTree.App.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly MainViewModel? _main;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly CancellationTokenSource _lifetime = new();
    private bool _refreshing, _refreshPending, _updatingProfiles, _networkBusy, _closed;
    private string? _lastId;

    public DiagnosticsWindow() => InitializeComponent();

    public DiagnosticsWindow(MainViewModel main) : this()
    {
        _main = main;
        UpdateProfiles(main.SelectedProfileId);
        ProfilePicker.SelectionChanged += async (_, _) =>
        {
            if (_updatingProfiles) return;
            ClearProfile();
            StateLabel.Text = "Reading profile diagnostics…";
            if (_refreshing) _refreshPending = true;
            else await RefreshAsync();
        };
        _timer.Tick += async (_, _) => { if (AutoRefresh.IsChecked == true) await RefreshAsync(); };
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
        if (ProfilePicker.ItemsSource is System.Collections.Generic.IEnumerable<VpnProfile> current &&
            current.SequenceEqual(profiles)) return;
        _updatingProfiles = true;
        try
        {
            ProfilePicker.ItemsSource = profiles;
            ProfilePicker.SelectedItem = profiles.FirstOrDefault(p => p.Id == selected) ?? profiles.FirstOrDefault();
        }
        finally { _updatingProfiles = false; }
    }

    private async void OnRefresh(object? sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_main is null || _refreshing || _closed) return;
        _refreshing = true;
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
            var snapshot = await _main.GetDiagnosticsAsync(profile.Id, _lifetime.Token);
            if (_closed || (ProfilePicker.SelectedItem as VpnProfile)?.Id != profile.Id) return;
            var info = snapshot.Info;
            var apiOk = snapshot.Api.Any(e => e.Succeeded);
            StateLabel.Text = $"{profile.Name} | {info.State} | {info.Mode} | PID {info.ProcessId?.ToString() ?? "—"} | API {(apiOk ? "available" : "unavailable")}";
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
            overview.AppendLine().AppendLine(ApiText(snapshot, "version", "configs"));
            SetText(OverviewBox, overview.ToString());
            SetText(TrafficBox, ApiText(snapshot, "traffic", "memory"));
            SetText(ConnectionsBox, ApiText(snapshot, "connections"));
            SetText(OutboundsBox, ApiText(snapshot, "proxies", "rules"));
            SetText(ConfigBox, string.IsNullOrEmpty(snapshot.RuntimeJson) ? _main.DiagnosticPreview(profile.Id) : snapshot.RuntimeJson);
            SetText(CheckBoxText, "Start preflight:\n" + snapshot.Preflight + "\nManual check:\n" + _main.DiagnosticCheck(profile.Id));
            SetText(LogTextBox, _main.DiagnosticLog(profile.Id));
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

    private static string ApiText(SingBoxDiagnosticSnapshot snapshot, params string[] endpoints) =>
        snapshot.Api.Count == 0 ? "API data is available only for a running session." :
        string.Join("\n\n", endpoints.Select(endpoint =>
        {
            var value = snapshot.Api.FirstOrDefault(x => x.Endpoint == endpoint);
            return "/" + endpoint + (value?.Succeeded == true ? " — OK" : " — unavailable") + "\n" + (value?.Text ?? "No response.");
        }));

    private void ClearProfile()
    {
        foreach (var box in new[] { OverviewBox, TrafficBox, ConnectionsBox, OutboundsBox, ConfigBox, CheckBoxText, LogTextBox })
            box.Text = "";
    }

    private static void SetText(TextBox box, string text)
    {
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
            await Clipboard.SetTextAsync(box.Text ?? "");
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
            NetworkBox.Text = "Reading interfaces and routes…";
            var result = await Task.Run(() => CollectNetworkAsync(_lifetime.Token), _lifetime.Token);
            if (!_closed) NetworkBox.Text = result;
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) { if (!_closed) NetworkBox.Text = "Network diagnostic failed: " + ex.GetType().Name; }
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
