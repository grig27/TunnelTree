using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace TunnelTree.App.Diagnostics;

/// <summary>
/// Optional, one-shot startup instrumentation. All marks are taken on the startup/UI
/// thread; the report is written in the background only after the last mark.
/// </summary>
internal static class StartupTrace
{
    internal const string PathVariable = "TUNNELTREE_STARTUP_TRACE";

    private static string? _reportPath;
    private static long _mainTimestamp;
    private static DateTimeOffset _mainEnteredUtc;
    private static List<(string Name, double ElapsedMs)>? _marks;

    public static bool Enabled => _marks is not null;

    public static void Begin(long mainTimestamp, DateTimeOffset mainEnteredUtc)
    {
        string? path = Environment.GetEnvironmentVariable(PathVariable);
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            _reportPath = Path.GetFullPath(path);
            _mainTimestamp = mainTimestamp;
            _mainEnteredUtc = mainEnteredUtc;
            _marks = new() { ("MainEntered", 0) };
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Startup trace initialization failed: {0}", error.Message);
        }
    }

    public static void Mark(string name)
    {
        _marks?.Add((name, Stopwatch.GetElapsedTime(_mainTimestamp).TotalMilliseconds));
    }

    public static void Complete()
    {
        if (_marks is null || _reportPath is null)
            return;

        Mark("MainWindowOpened");
        var marks = _marks.ToArray();
        string reportPath = _reportPath;
        DateTimeOffset mainEnteredUtc = _mainEnteredUtc;
        _marks = null;

        // Do not block the UI thread writing the report. The timing was captured above.
        _ = Task.Run(() => WriteReport(reportPath, mainEnteredUtc, marks));
    }

    private static void WriteReport(
        string path,
        DateTimeOffset mainEnteredUtc,
        (string Name, double ElapsedMs)[] marks)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = File.Create(temporary))
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteNumber("schemaVersion", 1);
                json.WriteString("mainEnteredUtc", mainEnteredUtc);
                json.WriteNumber("mainToOpenedMs", marks[^1].ElapsedMs);
                json.WriteStartArray("stages");
                foreach (var mark in marks)
                {
                    json.WriteStartObject();
                    json.WriteString("name", mark.Name);
                    json.WriteNumber("elapsedMs", mark.ElapsedMs);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }

            // Publish a complete report so the external measuring script never reads
            // partially written JSON.
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error)
        {
            Trace.TraceWarning("Startup trace write failed: {0}", error.Message);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception error)
            {
                Trace.TraceWarning("Startup trace cleanup failed: {0}", error.Message);
            }
        }
    }
}
