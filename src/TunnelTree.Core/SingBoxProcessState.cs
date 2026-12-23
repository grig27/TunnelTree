namespace TunnelTree.Core;

/// <summary>
/// Lifecycle of a sing-box process owned by TunnelTree.
/// Running means the process started; it does not mean a VPN tunnel is confirmed.
/// </summary>
public enum SingBoxProcessState
{
    Stopped,
    Starting,
    Running,
    Stopping,
    Failed
}
