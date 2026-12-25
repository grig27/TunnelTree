using System;
using System.Linq;
using TunnelTree.App.Models;

namespace TunnelTree.Schema.Tests;

internal static class R026Tests
{
    internal static void Run(Action<bool, string> check)
    {
        check(ProfileLogPreview.Format(Array.Empty<string>()) == "", "Empty log preview");
        var small = new[] { "first", "second\nmultiline", "third" };
        check(ProfileLogPreview.Format(small) == string.Join(Environment.NewLine, small), "Small log preview preserves text and line breaks");

        var logs = new ProfileLogBuffer();
        for (int i = 0; i < 1000; i++) logs.Append("p", "stdout", $"entry {i:D4} " + new string('x', 64));
        var snapshot = logs.Read("p")!;
        var full = logs.Text("p");
        var preview = ProfileLogPreview.Format(snapshot.Lines);
        check(preview.Length <= ProfileLogPreview.MaxChars && preview.StartsWith("[Live preview limited.") &&
            preview.EndsWith(snapshot.Lines.Last()), "Large preview is bounded and keeps newest complete entry");
        check(logs.Read("p", snapshot.Revision) is null && logs.Text("p") == full && full.Length > preview.Length,
            "Preview trimming does not remove any entries from the full copy buffer");
        var firstPreviewLine = preview.Split(Environment.NewLine, StringSplitOptions.None)[1];
        check(snapshot.Lines.Contains(firstPreviewLine), "Preview starts on a complete entry boundary");
        logs.Append("p", "stderr", "new marker");
        check(!preview.Contains("new marker") && ProfileLogPreview.Format(logs.Read("p")!.Lines).Contains("new marker"),
            "Captured preview remains stable as writers append; new snapshot sees new message");
        logs.Clear("p");
        check(ProfileLogPreview.Format(logs.Read("p")!.Lines) == "", "Cleared history gives an empty preview");
    }
}
