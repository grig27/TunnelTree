using System;
using System.Threading;

namespace TunnelTree.App.Services;

/// <summary>One TunnelTree process per user session. A second launch signals the first instance.</summary>
internal sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultMutexName = @"Local\TunnelTree.App.SingleInstance";
    public const string DefaultActivateName = @"Local\TunnelTree.App.Activate";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly bool _owned;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle activate, bool owned)
    {
        _mutex = mutex;
        _activate = activate;
        _owned = owned;
    }

    public bool IsPrimary => _owned;
    public EventWaitHandle ActivateSignal => _activate;

    public static SingleInstanceGuard TryAcquire(string mutexName = DefaultMutexName, string activateName = DefaultActivateName)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Single-instance coordination is implemented for Windows.");
        var mutex = new Mutex(false, mutexName);
        bool owned;
        try { owned = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owned = true; }
        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, activateName);
        return new SingleInstanceGuard(mutex, activate, owned);
    }

    public static bool SignalExisting(string activateName = DefaultActivateName)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var activate = EventWaitHandle.OpenExisting(activateName);
            return activate.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); }
            catch (ApplicationException) { }
        }
        _activate.Dispose();
        _mutex.Dispose();
    }
}
