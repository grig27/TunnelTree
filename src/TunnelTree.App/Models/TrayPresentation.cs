using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using TunnelTree.App.Localization;
using TunnelTree.Core;

namespace TunnelTree.App.Models;

internal enum TrayStatusKind
{
    Stopped,
    Running,
    Transition,
    Error
}

internal readonly record struct TrayProfileRuntime(
    string Id,
    string Name,
    SingBoxProcessState State,
    SingBoxRuntimeMode Mode,
    bool CanStart,
    bool CanStop,
    bool CanRestart);

internal readonly record struct TrayTrafficTotals(
    long Upload,
    long Download,
    double? UploadPerSecond,
    double? DownloadPerSecond,
    bool Stale);

internal sealed record TrayRuntimeSnapshot(
    TrayStatusKind Status,
    IReadOnlyList<TrayProfileRuntime> Profiles,
    TrayTrafficTotals Traffic,
    bool CanStopAll,
    string ToolTip);

/// <summary>Tray icon, tooltip and command availability from already collected process and traffic state.</summary>
internal static class TrayPresentation
{
    public const string ApplicationName = "TunnelTree";

    public static TrayStatusKind StatusOf(IEnumerable<SingBoxProcessInfo> states)
    {
        bool running = false, transition = false, failed = false;
        foreach (var state in states)
        {
            if (state.State == SingBoxProcessState.Failed) failed = true;
            else if (state.State is SingBoxProcessState.Starting or SingBoxProcessState.Stopping) transition = true;
            else if (state.State == SingBoxProcessState.Running) running = true;
        }
        if (failed) return TrayStatusKind.Error;
        if (transition) return TrayStatusKind.Transition;
        if (running) return TrayStatusKind.Running;
        return TrayStatusKind.Stopped;
    }

    public static string StatusText(TrayStatusKind status) => status switch
    {
        TrayStatusKind.Running => LocalizationService.Get("Common_Running"),
        TrayStatusKind.Transition => LocalizationService.Get("Tray_StartingOrStopping"),
        TrayStatusKind.Error => LocalizationService.Get("Common_Error"),
        _ => LocalizationService.Get("Common_Stopped")
    };

    public static string ProcessStateText(SingBoxProcessState state) => state switch
    {
        SingBoxProcessState.Starting => LocalizationService.Get("State_Starting"),
        SingBoxProcessState.Running => LocalizationService.Get("State_Running"),
        SingBoxProcessState.Stopping => LocalizationService.Get("State_Stopping"),
        SingBoxProcessState.Failed => LocalizationService.Get("State_Failed"),
        _ => LocalizationService.Get("State_Stopped")
    };

    public static TrayProfileRuntime EvaluateProfile(
        VpnProfile profile,
        SingBoxProcessInfo state,
        MainCommandState commands)
    {
        bool start = commands.Connect.Enabled;
        bool stop = commands.Disconnect.Enabled;
        return new(profile.Id, profile.Name, state.State, state.Mode, start, stop, start || stop);
    }

    public static TrayTrafficTotals SumTraffic(
        IReadOnlyList<SingBoxProcessInfo> states,
        IReadOnlyDictionary<string, SingBoxTrafficSnapshot> traffic,
        IReadOnlyDictionary<string, string> errors)
    {
        long upload = 0, download = 0;
        double upRate = 0, downRate = 0;
        bool anyRate = false, stale = false, any = false;
        foreach (var state in states)
        {
            if (!traffic.TryGetValue(state.ProfileId, out var snapshot) || snapshot.Profile is null) continue;
            if (snapshot.StartedAtUtc != state.StartedAtUtc && state.State == SingBoxProcessState.Running) continue;
            any = true;
            upload += snapshot.Profile.Upload;
            download += snapshot.Profile.Download;
            if (state.State == SingBoxProcessState.Running)
            {
                if (errors.ContainsKey(state.ProfileId) || snapshot.Profile.UploadPerSecond is null || snapshot.Profile.DownloadPerSecond is null)
                    stale = true;
                else
                {
                    upRate += snapshot.Profile.UploadPerSecond.Value;
                    downRate += snapshot.Profile.DownloadPerSecond.Value;
                    anyRate = true;
                }
            }
        }
        if (!any) return new(0, 0, null, null, false);
        return new(upload, download, anyRate && !stale ? upRate : null, anyRate && !stale ? downRate : null, stale);
    }

    public static string FormatToolTip(TrayStatusKind status, IReadOnlyList<TrayProfileRuntime> profiles, TrayTrafficTotals traffic)
    {
        var active = profiles.Where(p => p.State is SingBoxProcessState.Starting or SingBoxProcessState.Running or SingBoxProcessState.Stopping)
            .Select(p => p.Name).ToArray();
        var text = new StringBuilder();
        text.Append(ApplicationName);
        text.Append(" | ").Append(StatusText(status));
        text.Append(" | ").Append(active.Length == 0 ? LocalizationService.Get("Tray_NoActiveProfiles") : string.Join(", ", active));
        if (traffic.Stale) text.Append(" | ").Append(LocalizationService.Get("Tray_SpeedStale"));
        else if (traffic.UploadPerSecond is double up && traffic.DownloadPerSecond is double down)
            text.Append(" | ↑ ").Append(FormatBytes(up)).Append("/s ↓ ").Append(FormatBytes(down)).Append("/s");
        else text.Append(" | ").Append(LocalizationService.Get("Tray_SpeedEmpty"));
        text.Append(" | ").Append(LocalizationService.Format("Tray_Total", FormatBytes(traffic.Upload), FormatBytes(traffic.Download)));
        string tip = text.ToString();
        // Windows tray tooltips are limited; keep a compact single line.
        return tip.Length <= 127 ? tip : tip[..124] + "...";
    }

    public static string FormatBytes(double value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "0" : "0.##", CultureInfo.CurrentCulture) + " " + units[unit];
    }
}
