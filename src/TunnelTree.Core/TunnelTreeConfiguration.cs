using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>
/// Top-level portable configuration: a format version, a global connection catalog and a set of profiles.
/// One <see cref="VpnConnection"/> may be referenced by several profiles; profiles reference connections by id only.
/// </summary>
public sealed class TunnelTreeConfiguration
{
    public const int FormatVersion = 1;

    public int Version { get; }
    public IReadOnlyList<VpnConnection> Connections { get; }
    public IReadOnlyList<VpnProfile> Profiles { get; }

    public TunnelTreeConfiguration(int version, IReadOnlyList<VpnConnection>? connections = null, IReadOnlyList<VpnProfile>? profiles = null)
    {
        Version = version;
        Connections = connections is null ? Array.Empty<VpnConnection>() : CopyConnections(connections);
        Profiles = profiles is null ? Array.Empty<VpnProfile>() : CopyProfiles(profiles);
    }

    private static IReadOnlyList<VpnConnection> CopyConnections(IReadOnlyList<VpnConnection> source)
    {
        var copy = new VpnConnection[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i] ?? throw new ArgumentException("Connection entry must not be null.", nameof(source));
        return Array.AsReadOnly(copy);
    }

    private static IReadOnlyList<VpnProfile> CopyProfiles(IReadOnlyList<VpnProfile> source)
    {
        var copy = new VpnProfile[source.Count];
        for (int i = 0; i < source.Count; i++)
            copy[i] = source[i] ?? throw new ArgumentException("Profile entry must not be null.", nameof(source));
        return Array.AsReadOnly(copy);
    }

    /// <summary>
    /// Structural validation against the global connection catalog: duplicate connection ids in the catalog,
    /// duplicate profile ids, null entries, and per-profile node/connection-reference/cycle checks.
    /// </summary>
    public IReadOnlyList<VpnProfileValidationError> Validate()
    {
        var errors = new List<VpnProfileValidationError>();
        if (Version != FormatVersion) errors.Add(new("UnsupportedVersion", $"Unsupported configuration version {Version}.", "version"));

        var connectionIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Connections.Count; i++)
        {
            var connection = Connections[i];
            string path = $"connections[{i}]";
            if (connection is null)
            {
                errors.Add(new VpnProfileValidationError("NullConnection", "Connection entry is null.", path));
                continue;
            }
            if (!connectionIds.Add(connection.Id))
                errors.Add(new VpnProfileValidationError("DuplicateConnectionId", $"Connection id '{connection.Id}' is used more than once.", path));
        }

        var profileIds = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < Profiles.Count; i++)
        {
            var profile = Profiles[i];
            string path = $"profiles[{i}]";
            if (profile is null)
            {
                errors.Add(new VpnProfileValidationError("NullProfile", "Profile entry is null.", path));
                continue;
            }

            if (string.IsNullOrWhiteSpace(profile.Id))
                errors.Add(new VpnProfileValidationError("InvalidProfileId", "Profile id must not be empty.", path));
            else if (!profileIds.Add(profile.Id))
                errors.Add(new VpnProfileValidationError("DuplicateProfileId", $"Profile id '{profile.Id}' is used more than once.", path));

            // Reuse the profile's own structural checks, but resolve connection references against the global catalog.
            var profileErrors = profile.Validate(connectionIds);
            foreach (var error in profileErrors)
                errors.Add(error);
        }

        return errors.ToImmutableArray();
    }

    public JsonObject WriteJson()
    {
        var connections = new JsonArray();
        foreach (var connection in Connections)
            connections.Add(connection?.WriteJson());

        var profiles = new JsonArray();
        foreach (var profile in Profiles)
            if (profile is not null)
                profiles.Add(TunnelTreeConfigurationSerializer.WriteProfile(profile));

        return new JsonObject
        {
            ["version"] = Version,
            ["connections"] = connections,
            ["profiles"] = profiles
        };
    }
}
