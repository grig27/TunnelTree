using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using TunnelTree.App.Models;
using TunnelTree.App.Services;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R033Tests
{
    internal static void Run(Action<bool, string> check)
    {
        var defaults = new ApplicationSettings();
        check(defaults.Tray.MinimizeToTray && defaults.Tray.CloseToTray &&
              !defaults.Tray.StartMinimized && !defaults.Tray.StartWithWindows,
            "Tray defaults: minimize and close to tray, start visible, no Windows startup");

        var custom = new ApplicationSettings(tray: new TraySettings(false, false, true, true));
        var roundTrip = ApplicationSettings.TryRead(custom.WriteJson());
        check(roundTrip.Succeeded && roundTrip.Settings!.Tray.MinimizeToTray == false &&
              !roundTrip.Settings.Tray.CloseToTray && roundTrip.Settings.Tray.StartMinimized &&
              roundTrip.Settings.Tray.StartWithWindows,
            "Tray settings round-trip through settings JSON");

        var legacy = ApplicationSettings.TryRead(JsonNode.Parse(
            """{"version":2,"storageDirectory":"data","language":"en-US","theme":"Dark","singBoxPath":"","singBox":{}}""") as JsonObject);
        check(legacy.Succeeded && legacy.Settings!.Tray.MinimizeToTray && legacy.Settings.Tray.CloseToTray &&
              !legacy.Settings.Tray.StartMinimized && !legacy.Settings.Tray.StartWithWindows &&
              legacy.Settings.Language == "en",
            "Old settings without tray keep language and receive tray defaults");

        var v1 = ApplicationSettings.TryRead(JsonNode.Parse(
            """{"version":1,"storageDirectory":"data","connections":[]}""") as JsonObject);
        check(v1.Succeeded && v1.Settings!.RequiresMigration && v1.Settings.Tray.CloseToTray,
            "Settings v1 remain readable and receive tray defaults");

        var partial = ApplicationSettings.TryRead(JsonNode.Parse(
            """{"version":2,"storageDirectory":"data","singBox":{},"tray":{"startMinimized":true}}""") as JsonObject);
        check(partial.Succeeded && partial.Settings!.Tray.StartMinimized && partial.Settings.Tray.MinimizeToTray,
            "Partial tray object fills omitted fields with defaults");

        var directory = Path.Combine(Path.GetTempPath(), "TunnelTree-r033-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json");
            ApplicationSettingsStorage.Save(custom, path);
            var loaded = ApplicationSettingsStorage.Load(path);
            check(loaded.Succeeded && loaded.Settings!.Tray.StartWithWindows && !loaded.Settings.Tray.CloseToTray,
                "Tray settings persist across save and load");
        }
        finally { Directory.Delete(directory, true); }

        check(WindowClosePolicy.Decide(true, false, false, false) == WindowCloseAction.HideToTray,
            "Close to tray hides the window");
        check(WindowClosePolicy.Decide(true, true, false, false) == WindowCloseAction.ExitApplication,
            "Exit request shuts down even when close to tray is enabled");
        check(WindowClosePolicy.Decide(true, false, true, false) == WindowCloseAction.ExitApplication,
            "Windows session end exits instead of hiding in the tray");
        check(WindowClosePolicy.Decide(false, false, false, false) == WindowCloseAction.ExitApplication,
            "Close without close-to-tray exits the application");
        check(WindowClosePolicy.ShouldHideOnMinimize(true, false) && !WindowClosePolicy.ShouldHideOnMinimize(true, true),
            "Minimize to tray is skipped while the application is exiting");

        check(TrayPresentation.StatusOf([]) == TrayStatusKind.Stopped, "No sessions: gray stopped tray state");
        check(TrayPresentation.StatusOf([Info("a", SingBoxProcessState.Running)]) == TrayStatusKind.Running,
            "A running process is the green tray state");
        check(TrayPresentation.StatusOf([Info("a", SingBoxProcessState.Starting)]) == TrayStatusKind.Transition &&
              TrayPresentation.StatusOf([Info("a", SingBoxProcessState.Stopping)]) == TrayStatusKind.Transition,
            "Starting or stopping is the yellow tray state");
        check(TrayPresentation.StatusOf([Info("a", SingBoxProcessState.Failed), Info("b", SingBoxProcessState.Running)]) == TrayStatusKind.Error,
            "Any failed profile is the red tray state");

        var connection = new VpnConnection("conn", "Direct", "outbounds", new JsonObject { ["type"] = "direct" });
        var idle = new VpnProfile("idle", "Idle", [new VpnNode("n1", "conn")]);
        var busy = new VpnProfile("busy", "Busy", [new VpnNode("n2", "conn")]);
        var empty = new VpnProfile("empty", "Empty");
        var configuration = new TunnelTreeConfiguration(1, [connection], [idle, busy, empty]);
        var index = new ConfigurationIndex(configuration);
        var idleState = Info("idle", SingBoxProcessState.Stopped);
        var busyState = Info("busy", SingBoxProcessState.Running);
        var states = new[] { idleState, busyState };
        var idleCommands = MainCommandState.Evaluate(index, states, true, false, idle, null, null, null, SingBoxRuntimeMode.Proxy, true);
        var busyCommands = MainCommandState.Evaluate(index, states, true, false, busy, null, null, null, SingBoxRuntimeMode.Proxy, true);
        var emptyCommands = MainCommandState.Evaluate(index, states, true, false, empty, null, null, null, SingBoxRuntimeMode.Proxy, true);
        var idleTray = TrayPresentation.EvaluateProfile(idle, idleState, idleCommands);
        var busyTray = TrayPresentation.EvaluateProfile(busy, busyState, busyCommands);
        var emptyTray = TrayPresentation.EvaluateProfile(empty, Info("empty", SingBoxProcessState.Stopped), emptyCommands);
        check(idleTray.CanStart && !idleTray.CanStop && idleTray.CanRestart, "Stopped profile can Start and Restart from the tray");
        check(!busyTray.CanStart && busyTray.CanStop && busyTray.CanRestart, "Running profile can Stop and Restart from the tray");
        check(!emptyTray.CanStart && !emptyTray.CanStop && !emptyTray.CanRestart, "Empty profile cannot Start from the tray");

        var tunBusy = MainCommandState.Evaluate(index, [Info("busy", SingBoxProcessState.Running, SingBoxRuntimeMode.Tun)],
            true, false, idle, null, null, null, SingBoxRuntimeMode.Proxy, true);
        check(!TrayPresentation.EvaluateProfile(idle, idleState, tunBusy).CanStart,
            "Tray Start stays disabled while an exclusive TUN session is active");

        var traffic = new Dictionary<string, SingBoxTrafficSnapshot>(StringComparer.Ordinal)
        {
            ["busy"] = new("busy", busyState.StartedAtUtc, DateTimeOffset.UtcNow, new TrafficCounters(2048, 4096, 100, 200),
                new Dictionary<string, TrafficCounters>(), null)
        };
        var totals = TrayPresentation.SumTraffic(states, traffic, new Dictionary<string, string>());
        check(totals.Upload == 2048 && totals.Download == 4096 && totals.UploadPerSecond == 100 && totals.DownloadPerSecond == 200 && !totals.Stale,
            "Tray traffic totals reuse collected profile snapshots");
        string tip = TrayPresentation.FormatToolTip(TrayStatusKind.Running, [idleTray, busyTray], totals);
        check(tip.Contains("TunnelTree", StringComparison.Ordinal) && tip.Contains("Running", StringComparison.Ordinal) &&
              tip.Contains("Busy", StringComparison.Ordinal) && tip.Contains("2 KiB", StringComparison.Ordinal) && tip.Length <= 127,
            "Tray tooltip includes application name, state, active profiles and traffic");

        var store = new MemoryStartupStore();
        WindowsStartupRegistration.Apply(true, @"C:\TunnelTree\TunnelTree.App.exe", store);
        check(store.Value == "\"C:\\TunnelTree\\TunnelTree.App.exe\"", "Windows startup stores the quoted executable path");
        WindowsStartupRegistration.Sync(true, @"D:\Portable\TunnelTree.App.exe", store);
        check(store.Value == "\"D:\\Portable\\TunnelTree.App.exe\"", "Windows startup updates a moved portable executable");
        WindowsStartupRegistration.Apply(false, store: store);
        check(store.Value is null, "Disabling Windows startup removes the current-user Run value");
        check(WindowsStartupRegistration.QuoteExecutable(@"C:\Apps\TunnelTree.App.exe").StartsWith('"'),
            "Startup command quotes the executable path");

        string mutex = @"Local\TunnelTree.Test." + Guid.NewGuid().ToString("N");
        string activate = mutex + ".Activate";
        using (var first = SingleInstanceGuard.TryAcquire(mutex, activate))
        {
            check(first.IsPrimary, "First instance owns the single-instance mutex");
            bool secondPrimary = true;
            bool signaled = false;
            // Named mutexes are reentrant on the same thread; a second process is a different owner.
            var secondThread = new Thread(() =>
            {
                using var second = SingleInstanceGuard.TryAcquire(mutex, activate);
                secondPrimary = second.IsPrimary;
                signaled = SingleInstanceGuard.SignalExisting(activate);
            });
            secondThread.Start();
            secondThread.Join();
            check(!secondPrimary, "Second launch does not become a primary instance");
            check(signaled, "Second launch signals the existing instance");
            check(first.ActivateSignal.WaitOne(1000), "Primary instance receives the activation signal");
        }
        using var restarted = SingleInstanceGuard.TryAcquire(mutex, activate);
        check(restarted.IsPrimary, "After the primary instance exits a new launch can become primary");
    }

    private static SingBoxProcessInfo Info(string id, SingBoxProcessState state, SingBoxRuntimeMode mode = SingBoxRuntimeMode.Proxy) =>
        new(id, state, state is SingBoxProcessState.Stopped or SingBoxProcessState.Failed ? null : 1,
            state == SingBoxProcessState.Stopped ? null : DateTimeOffset.UtcNow, null, state == SingBoxProcessState.Failed ? "failed" : null, mode);

    private sealed class MemoryStartupStore : IStartupStore
    {
        public string? Value { get; private set; }
        public string? Read() => Value;
        public void Write(string command) => Value = command;
        public void Delete() => Value = null;
    }
}
