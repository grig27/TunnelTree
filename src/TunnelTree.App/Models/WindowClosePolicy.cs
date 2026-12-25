namespace TunnelTree.App.Models;

internal enum WindowCloseAction
{
    HideToTray,
    ExitApplication
}

/// <summary>Hiding the main window is not the same as stopping TunnelTree.</summary>
internal static class WindowClosePolicy
{
    public static WindowCloseAction Decide(bool closeToTray, bool exitRequested, bool osShutdown, bool applicationShutdown)
    {
        if (exitRequested || osShutdown || applicationShutdown) return WindowCloseAction.ExitApplication;
        return closeToTray ? WindowCloseAction.HideToTray : WindowCloseAction.ExitApplication;
    }

    public static bool ShouldHideOnMinimize(bool minimizeToTray, bool exitRequested) =>
        minimizeToTray && !exitRequested;
}
