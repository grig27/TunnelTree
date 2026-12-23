using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class VpnModelTests
{
    public static int Run(Action<bool, string> check)
    {
        int passed = 0;
        void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"FAIL: {name}");
            passed++;
            Console.WriteLine($"PASS: {name}");
        }

        var wg = new VpnConnection("conn-wg", "WireGuard home", "endpoint", new JsonObject { ["type"] = "wireguard", ["mtu"] = 1420, ["futureUnknown"] = 42 });
        Check(wg.Id == "conn-wg" && wg.Section == "endpoint" && wg.Name == "WireGuard home", "Connection identity");
        Check(wg.Settings is not null && wg.Settings["type"]!.GetValue<string>() == "wireguard" && (int?)wg.Settings["futureUnknown"] == 42, "Settings preserved verbatim including unknown fields");

        var root = new VpnNode("node-1", "conn-wg");
        var profile = new VpnProfile("prof-home", "Home", new[] { root });
        Check(profile.Id == "prof-home" && profile.Name == "Home" && profile.RootNodes.Count == 1, "Single-VPN profile: id + one root node");
        Check(profile.Validate(new HashSet<string>(StringComparer.Ordinal) { "conn-wg" }).Count == 0, "Valid single profile reports no errors");

        var leaf = new VpnNode("node-2", "conn-wg");
        var parent = new VpnNode("node-3", "conn-wg", new[] { leaf });
        var forest = new VpnProfile("prof-cascade", "Cascade", new[] { parent, new VpnNode("node-4", "conn-wg") });
        Check(forest.Validate(new HashSet<string>(StringComparer.Ordinal) { "conn-wg" }).Count == 0, "Forest of two independent roots is valid");
        Check(forest.RootNodes[0].Children.Count == 1 && forest.RootNodes[0].Children[0].ConnectionId == "conn-wg", "Child node keeps its own connection reference");

        var duplicateId = new VpnNode("node-3", "conn-wg");
        var dupProfile = new VpnProfile("prof-dup", "Dup", new[] { parent, duplicateId });
        var dupErrors = dupProfile.Validate(new HashSet<string>(StringComparer.Ordinal) { "conn-wg" }).Where(e => e.Code == "DuplicateNodeId").ToList();
        Check(dupErrors.Count == 1 && dupErrors[0].Path == "nodes/node-3", "Duplicate node id reported once with path");

        var broken = new VpnNode("node-5", "conn-missing");
        var missingRef = new VpnProfile("prof-missingref", "MissingRef", new[] { broken });
        var missingErrors = missingRef.Validate(new HashSet<string>(StringComparer.Ordinal) { "conn-wg" }).Where(e => e.Code == "MissingConnectionReference").ToList();
        Check(missingErrors.Count == 1 && missingErrors[0].Path == "nodes/node-5", "Missing connection reference detected");

        var noRef = new VpnNode("node-6", null);
        Check(new VpnProfile("prof-noref", "NoRef", new[] { noRef }).Validate().Any(e => e.Code == "MissingConnectionReference"), "Node without connection reference is rejected");

        // In-memory cycle across instances (same logical id): parent2 -> child -> parent.
        var parentFirst = new VpnNode("p", "conn-wg");
        var childInCycle = new VpnNode("c", "conn-wg", new[] { parentFirst });
        var parentSecond = new VpnNode("p", "conn-wg", new[] { childInCycle });
        var cycleProfile = new VpnProfile("prof-cycle", "Cycle", new[] { parentSecond });
        var cycleErrors = cycleProfile.Validate();
        Check(cycleErrors.Count(e => e.Code == "Cycle") == 1, "In-memory cycle detected");
        Check(cycleErrors.Any(e => e.Code == "DuplicateNodeId"), "Repeated in-memory node id also reported");

        VpnNode? next = null;
        for (int i = 4000 - 1; i >= 0; i--)
            next = new VpnNode($"n{i}", "conn-wg", next is null ? Array.Empty<VpnNode>() : new[] { next });
        var deepRoot = next!;
        var deepProfile = new VpnProfile("prof-deep", "Deep", new[] { deepRoot });
        var deepErrors = deepProfile.Validate(new HashSet<string>(StringComparer.Ordinal) { "conn-wg" });
        Check(deepErrors.Count == 0, $"Deep chain of 4000 levels validates without stack overflow");
        Check(deepProfile.RootNodes[0].Children.Count == 1 && deepProfile.RootNodes[0].Children[0].Children.Count == 1, "Deep chain structure preserved");

        // Defensive copies.
        var mutable = new List<VpnNode> { leaf };
        var copyHolder = new VpnNode("holder", "conn-wg", mutable);
        mutable.Add(new VpnNode("node-99", "conn-wg"));
        Check(copyHolder.Children.Count == 1, "Children list is defensively copied");
        var settings = new JsonObject { ["type"] = "wireguard" };
        var connWithSettings = new VpnConnection("conn-s", "S", "endpoint", settings);
        settings["type"] = "openconnect";
        Check(connWithSettings.Settings!["type"]!.GetValue<string>() == "wireguard", "Settings object is defensively cloned");

        // Serialization.
        var json = VpnProfileSerializer.Write(profile);
        Check(json["id"]!.GetValue<string>() == "prof-home" && json["name"]!.GetValue<string>() == "Home" && json["nodes"] is JsonArray, "Write emits id/name/nodes");
        var read = VpnProfileSerializer.TryRead(json);
        Check(read.Succeeded && read.Profile is not null, "Round-trip read succeeds");
        Check(read.Profile!.Validate(new HashSet<string>(StringComparer.Ordinal) { "conn-wg" }).Count == 0, "Round-tripped profile validates cleanly");
        Check(VpnProfileSerializer.Write(read.Profile!).ToJsonString() == json.ToJsonString(), "Round-trip is byte-stable");

        var brokenJson = new JsonObject
        {
            ["id"] = "prof-broken",
            ["name"] = "Broken",
            ["nodes"] = new JsonArray { new JsonObject { ["id"] = "lonely", ["connectionId"] = "conn-ghost", ["children"] = new JsonArray() } }
        };
        var brokenResult = VpnProfileSerializer.TryRead(brokenJson, new HashSet<string>(StringComparer.Ordinal) { "conn-wg" });
        Check(!brokenResult.Succeeded && brokenResult.Profile is not null && brokenResult.Errors.Any(e => e.Code == "MissingConnectionReference"), "Broken reference survives read with error and best-effort profile");

        var cycleJson = new JsonObject
        {
            ["id"] = "prof-cycle",
            ["name"] = "CycleJson",
            ["nodes"] = new JsonArray
            {
                new JsonObject { ["id"] = "ra", ["connectionId"] = "conn-wg", ["children"] = new JsonArray { new JsonObject { ["id"] = "rb", ["connectionId"] = "conn-wg", ["children"] = new JsonArray { new JsonObject { ["id"] = "ra", ["connectionId"] = "conn-wg", ["children"] = new JsonArray() } } } } }
            }
        };
        var cycleResult = VpnProfileSerializer.TryRead(cycleJson);
        Check(!cycleResult.Succeeded && cycleResult.Errors.Any(e => e.Code == "Cycle"), "Cycle from JSON rejected");

        var emptyDoc = new JsonObject { ["id"] = "prof-empty", ["name"] = "Empty" };
        var emptyResult = VpnProfileSerializer.TryRead(emptyDoc);
        Check(!emptyResult.Succeeded && emptyResult.Errors.Any(e => e.Code == "InvalidNodes"), "Missing nodes array rejected");

        JsonNode? notObjectNode = new JsonArray();
        var notAnObject = VpnProfileSerializer.TryRead(notObjectNode as JsonObject);
        Check(!notAnObject.Succeeded && notAnObject.Errors.Any(e => e.Code == "InvalidDocument"), "Non-object document rejected");

        var malformedNode = new JsonObject
        {
            ["id"] = "prof-badnode",
            ["name"] = "BadNode",
            ["nodes"] = new JsonArray { new JsonObject { ["id"] = "ok", ["connectionId"] = "c1", ["children"] = "not-an-array" } }
        };
        var malformedResult = VpnProfileSerializer.TryRead(malformedNode);
        Check(!malformedResult.Succeeded && malformedResult.Errors.Any(e => e.Code == "InvalidNodeChildren"), "Non-array children rejected");
        Check(malformedResult.Profile is not null && malformedResult.Profile.RootNodes.Count == 1, "Best-effort node kept despite children error");

        // Node ids and connection ids are separate namespaces.
        var sharedConnection = new VpnConnection("shared", "Shared", "outbound", null);
        var sharedNode = new VpnNode("shared", "shared");
        Check(new VpnProfile("prof-shared", "Shared", new[] { sharedNode }).Validate(new HashSet<string>(StringComparer.Ordinal) { "shared" }).Count == 0, "Same id string in node and connection namespaces does not collide");

        // Constructor guards.
        try
        {
            new VpnProfile("", "NullConn", Array.Empty<VpnNode>());
            Check(false, "Empty profile id rejected");
        }
        catch (ArgumentException)
        {
            Check(true, "Empty profile id rejected");
        }
        try
        {
            new VpnNode("", "conn-wg");
            Check(false, "Empty node id rejected");
        }
        catch (ArgumentException)
        {
            Check(true, "Empty node id rejected");
        }
        try
        {
            new VpnConnection("  ", "name", "endpoint", null);
            Check(false, "Blank connection id rejected");
        }
        catch (ArgumentException)
        {
            Check(true, "Blank connection id rejected");
        }

        // Configuration: global catalog + profiles.
        var sharedConn = new VpnConnection("conn-shared", "Shared WG", "endpoint", new JsonObject { ["type"] = "wireguard" });
        var profileA = new VpnProfile("prof-a", "Profile A", new[] { new VpnNode("a1", "conn-shared") });
        var profileB = new VpnProfile("prof-b", "Profile B", new[] { new VpnNode("b1", "conn-shared") });
        var config = new TunnelTreeConfiguration(TunnelTreeConfiguration.FormatVersion, new[] { sharedConn }, new[] { profileA, profileB });
        Check(config.Version == 1 && config.Connections.Count == 1 && config.Profiles.Count == 2, "Global catalog with two profiles sharing one connection");
        Check(config.Validate().Count == 0, "Shared connection across profiles validates cleanly");

        // Configuration serializer round-trip.
        var configJson = TunnelTreeConfigurationSerializer.Write(config);
        Check(configJson["version"]!.GetValue<int>() == 1 && configJson["connections"] is JsonArray && configJson["profiles"] is JsonArray, "Configuration Write emits version/connections/profiles");
        var configRead = TunnelTreeConfigurationSerializer.TryRead(configJson);
        Check(configRead.Succeeded && configRead.Configuration is not null, "Configuration round-trip read succeeds");
        Check(configRead.Configuration!.Profiles.Count == 2 && configRead.Configuration.Connections.Count == 1, "Round-trip preserves catalog and profiles");
        Check(configRead.Configuration.Profiles[0].Id == "prof-a" && configRead.Configuration.Profiles[1].Id == "prof-b", "Profile ids preserved");

        // Duplicate connection id in global catalog is rejected.
        var dupCatalog = new TunnelTreeConfiguration(1, new[] { sharedConn, new VpnConnection("conn-shared", "Dup", "endpoint", null) }, Array.Empty<VpnProfile>());
        Check(dupCatalog.Validate().Count(e => e.Code == "DuplicateConnectionId") == 1, "Duplicate connection id in global catalog reported");

        // Duplicate profile id is rejected.
        var dupProfile2 = new TunnelTreeConfiguration(1, new[] { sharedConn }, new[] { profileA, new VpnProfile("prof-a", "Copy", Array.Empty<VpnNode>()) });
        Check(dupProfile2.Validate().Count(e => e.Code == "DuplicateProfileId") == 1, "Duplicate profile id reported");

        // Missing global reference is reported at configuration level.
        var missingGlobal = new TunnelTreeConfiguration(1, Array.Empty<VpnConnection>(), new[] { profileA });
        Check(missingGlobal.Validate().Any(e => e.Code == "MissingConnectionReference"), "Missing global connection reference reported");

// Atomic save/load with backup restore.
        //string tempDir = Path.GetTempPath();
        string tempDir = Path.Combine(Path.GetTempPath(), "TunnelTree-model-" + Guid.NewGuid().ToString("N"));

        System.IO.Directory.CreateDirectory(tempDir);
    
        string configPath = Path.Combine(tempDir, "tunneltree-test-config.json");
        string backupPath = configPath + ".bak";
        try
        {
            TunnelTreeConfigurationStorage.Save(config, configPath);
            var loaded = TunnelTreeConfigurationStorage.Load(configPath);
            Check(loaded.Succeeded && loaded.Configuration is not null, "Atomic save/load round-trip succeeds");
            Check(loaded.Configuration!.Connections.Count == 1 && loaded.Configuration.Profiles.Count == 2, "Loaded catalog and profiles match");

            // Corrupt the primary file and verify restore from backup.
            File.WriteAllText(configPath, "{ not valid json");
            var restored = TunnelTreeConfigurationStorage.Load(configPath);
            Check(restored.Succeeded && restored.Configuration is not null, "Restore from backup succeeds on corrupted primary");
            Check(restored.Errors.Any(e => e.Code == "RestoredFromBackup"), "RestoredFromBackup error recorded");
        }
        finally
        {
            try { if (File.Exists(configPath)) File.Delete(configPath); } catch { }
            try { if (File.Exists(backupPath)) File.Delete(backupPath); } catch { }
            Directory.Delete(tempDir, recursive: true);
        }

        // Non-object / damaged documents are rejected without throwing.
        var notObject = TunnelTreeConfigurationSerializer.TryRead(new JsonObject());
        Check(!notObject.Succeeded && notObject.Errors.Any(e => e.Code == "InvalidDocument"), "Non-object configuration rejected");
        var damaged = TunnelTreeConfigurationSerializer.TryRead(new JsonObject { ["version"] = 1 });
        Check(!damaged.Succeeded && damaged.Errors.Any(e => e.Code == "InvalidConnections") && damaged.Errors.Any(e => e.Code == "InvalidProfiles"), "Missing connections/profiles arrays rejected");

        Console.WriteLine($"PASS: {passed} VPN model assertions");
        return passed;
    }
}
