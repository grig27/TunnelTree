using System;
using System.IO;
using Microsoft.Win32;

namespace TunnelTree.App.Services;

internal interface IStartupStore
{
    string? Read();
    void Write(string command);
    void Delete();
}

/// <summary>Current-user Run key. Does not request elevation and does not start VPN profiles.</summary>
internal static class WindowsStartupRegistration
{
    public const string ValueName = "TunnelTree";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string QuoteExecutable(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Executable path must not be empty.");
        string full = Path.GetFullPath(path);
        return full.Contains('"', StringComparison.Ordinal) ? throw new ArgumentException("Executable path is invalid.") : "\"" + full + "\"";
    }

    public static void Apply(bool enabled, string? executablePath = null, IStartupStore? store = null)
    {
        store ??= new RegistryStartupStore();
        if (!enabled)
        {
            store.Delete();
            return;
        }
        string path = executablePath ?? Environment.ProcessPath ?? throw new InvalidOperationException("Executable path is unavailable.");
        store.Write(QuoteExecutable(path));
    }

    public static void Sync(bool enabled, string? executablePath = null, IStartupStore? store = null)
    {
        store ??= new RegistryStartupStore();
        if (!enabled)
        {
            if (store.Read() is not null) store.Delete();
            return;
        }
        Apply(true, executablePath, store);
    }

    private sealed class RegistryStartupStore : IStartupStore
    {
        public string? Read()
        {
            if (!OperatingSystem.IsWindows()) return null;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) as string;
        }

        public void Write(string command)
        {
            if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Windows startup registration is only available on Windows.");
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
                ?? throw new InvalidOperationException("Cannot open the current-user Run key.");
            key.SetValue(ValueName, command, RegistryValueKind.String);
        }

        public void Delete()
        {
            if (!OperatingSystem.IsWindows()) return;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}
