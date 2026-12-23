using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TunnelTree.Core;

internal static class WindowsConsoleInterrupt
{
    private static readonly object Gate = new();

    internal static bool TrySend(Process process)
    {
        if (!OperatingSystem.IsWindows()) return false;
        lock (Gate)
        {
            if (!AttachConsole((uint)process.Id)) return false; // never detach an existing console
            try
            {
                var ids = new uint[4];
                uint count = GetConsoleProcessList(ids, (uint)ids.Length);
                if (count != 2 || Array.IndexOf(ids, (uint)process.Id) < 0 ||
                    Array.IndexOf(ids, (uint)Environment.ProcessId) < 0) return false;
                if (!SetConsoleCtrlHandler(IntPtr.Zero, true)) return false;
                return GenerateConsoleCtrlEvent(0, 0); // CTRL_C_EVENT in this private console only
            }
            finally { FreeConsole(); }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList([Out] uint[] ids, uint count);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GenerateConsoleCtrlEvent(uint ctrlEvent, uint processGroupId);
}
