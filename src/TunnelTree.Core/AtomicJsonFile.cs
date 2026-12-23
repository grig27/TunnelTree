using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TunnelTree.Core;

/// <summary>Replace a complete file in the same directory; keep the previous valid revision.</summary>
public static class AtomicJsonFile
{
    public static void Save(string path, JsonObject document, Func<JsonObject, bool> isValid)
    {
        path = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        string backup = path + ".bak";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default) { WriteIndented = true }));
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path) && IsValid(path, isValid))
                File.Replace(temp, path, backup);
            else
            {
                // Never overwrite a good backup with an invalid primary.
                if (!File.Exists(backup)) File.Copy(temp, backup);
                File.Move(temp, path, overwrite: true);
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static bool IsValid(string path, Func<JsonObject, bool> validate)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) is JsonObject obj && validate(obj); }
        catch (JsonException) { return false; }
    }
}
