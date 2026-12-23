using System;

namespace TunnelTree.Core;

public sealed class SingBoxProcessInfo
{
    public SingBoxProcessInfo(
        string profileId,
        SingBoxProcessState state,
        int? processId,
        DateTimeOffset? startedAtUtc,
        int? exitCode,
        string? lastError)
    {
        ProfileId = profileId ?? throw new ArgumentNullException(nameof(profileId));
        State = state;
        ProcessId = processId;
        StartedAtUtc = startedAtUtc;
        ExitCode = exitCode;
        LastError = lastError;
    }

    public string ProfileId { get; }
    public SingBoxProcessState State { get; }
    public int? ProcessId { get; }
    public DateTimeOffset? StartedAtUtc { get; }
    public int? ExitCode { get; }
    public string? LastError { get; }
}

public sealed class SingBoxLogEventArgs : EventArgs
{
    public SingBoxLogEventArgs(string profileId, string stream, string line)
    {
        ProfileId = profileId ?? throw new ArgumentNullException(nameof(profileId));
        Stream = stream ?? throw new ArgumentNullException(nameof(stream));
        Line = line ?? string.Empty;
    }

    public string ProfileId { get; }
    public string Stream { get; }
    public string Line { get; }
}
