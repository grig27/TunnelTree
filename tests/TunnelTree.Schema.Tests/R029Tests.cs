using System;
using System.IO;
using System.Linq;
using TunnelTree.App;
using TunnelTree.App.Diagnostics;
using TunnelTree.Core;

namespace TunnelTree.Schema.Tests;

internal static class R029Tests
{
    internal static void Run(Action<bool, string> check)
    {
        string directory = Path.Combine(Path.GetTempPath(), "TunnelTree-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string root = Path.Combine(directory, "repo", "publish", "app");
            Directory.CreateDirectory(root);
            string artifact = Path.Combine(directory, "repo", SingBoxEngineLocator.RelativeEnginePath.Replace('\\', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);
            File.WriteAllText(artifact, "synthetic");
            var fallback = SingBoxEngineLocator.Locate(baseDirectory: root);
            check(fallback.Path == artifact && fallback.Source == "Pinned artifact", "Engine locator walks upward to the pinned artifact");
            string portable = Path.Combine(root, "engine", "sing-box.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(portable)!);
            File.WriteAllText(portable, "synthetic");
            var local = SingBoxEngineLocator.Locate(baseDirectory: root);
            check(local.Path == portable && local.Source == "Portable engine", "Portable engine takes precedence over artifact");
            var explicitSetting = new ApplicationSettings(singBoxPath: "custom/sing-box.exe");
            var explicitLocation = SingBoxEngineLocator.Locate(explicitSetting, root);
            check(explicitLocation.Path == Path.Combine(root, "custom", "sing-box.exe") && explicitLocation.Source == "Settings" &&
                  !File.Exists(explicitLocation.Path), "Configured missing engine is reported, not silently replaced");
            File.Delete(portable);
            File.Delete(artifact);
            var missing = SingBoxEngineLocator.Locate(baseDirectory: root);
            check(missing.Path is null && missing.Source.Contains("not found"), "No discovered engine is explicitly reported");

            var journal = new ApplicationJournal(Path.Combine(directory, "logs"), maxFileBytes: 4096);
            try
            {
                journal.Engine("Connect", explicitLocation);
                var snapshot = journal.Read()!;
                check(snapshot.Lines.Single().Contains("source=Settings") && snapshot.Lines.Single().Contains("exists=False") &&
                      journal.Read(snapshot.Revision) is null, "Application log identifies a missing configured engine and tracks revision");
                journal.Failure("Synthetic error", new InvalidOperationException("test-private-token"));
                check(journal.Text().Contains("InvalidOperationException") && !journal.Text().Contains("test-private-token"),
                    "Error journal records exception type without raw exception text");
                for (int i = 0; i < 20; i++) journal.Write("test", $"entry {i} " + new string('Ж', 750));
                journal.Write("test", "final marker");
            }
            finally { journal.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            string path = journal.FilePath!;
            check(File.ReadAllText(path).Contains("final marker") && File.Exists(path + ".previous") &&
                  new FileInfo(path).Length <= 4096 && new FileInfo(path + ".previous").Length <= 4096,
                "Asynchronous writer drains and rotates UTF-8 logs at the byte limit");
            check(journal.Text().Contains("final marker"), "Recent application history is independent from file rotation");

            string blocked = Path.Combine(directory, "not-a-directory");
            File.WriteAllText(blocked, "fixture");
            var unavailable = new ApplicationJournal(blocked);
            unavailable.Write("test", "memory survives");
            unavailable.DisposeAsync().AsTask().GetAwaiter().GetResult();
            check(unavailable.Text().Contains("memory survives") && unavailable.Text().Contains("file unavailable"),
                "File I/O failure retains memory log and reports the failure");
            check(NativeAotCheck.CheckApplicationIdentity(), "Assembly build identity is available without dynamic JSON metadata");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
