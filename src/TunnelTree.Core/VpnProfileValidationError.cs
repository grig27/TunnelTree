namespace TunnelTree.Core;

/// <summary>Machine-readable validation problem of a <see cref="VpnProfile"/>.</summary>
public sealed record VpnProfileValidationError(string Code, string Message, string? Path)
{
    public override string ToString() => string.IsNullOrEmpty(Path) ? $"{Code}: {Message}" : $"{Code} @ {Path}: {Message}";
}