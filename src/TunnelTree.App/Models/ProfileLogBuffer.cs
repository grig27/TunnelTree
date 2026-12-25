using System;
using System.Collections.Generic;
using System.Text;

namespace TunnelTree.App.Models;

public sealed record ProfileLogSnapshot(long Revision, IReadOnlyList<string> Lines);

/// <summary>Bounded per-profile log. Writers never schedule work on the UI dispatcher.</summary>
public sealed class ProfileLogBuffer
{
    private sealed class History
    {
        public readonly Queue<string> Lines = new();
        public int Chars;
        public long Revision;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, History> _histories = new(StringComparer.Ordinal);
    private readonly int _maxLines, _maxChars, _maxProfiles;
    private long _revision;
    public ProfileLogBuffer(int maxLines = 1000, int maxChars = 100_000, int maxProfiles = 64)
    {
        if (maxLines < 1 || maxChars < 64 || maxProfiles < 1) throw new ArgumentOutOfRangeException();
        _maxLines = maxLines; _maxChars = maxChars; _maxProfiles = maxProfiles;
    }

    public void Append(string id, string stream, string line)
    {
        // Limit individual entries before retaining them (including multi-line check output).
        const int maxEntry = 4096;
        int limit = Math.Min(maxEntry, _maxChars - 64);
        if (line.Length > limit) line = line[..limit] + " … [truncated]";
        if (stream.Length > 40) stream = stream[..40];
        string entry = $"{DateTime.Now:HH:mm:ss.fff} [{stream}] {line}";
        if (entry.Length > _maxChars) entry = entry[.._maxChars];
        lock (_gate)
        {
            if (!_histories.TryGetValue(id, out var history))
            {
                if (_histories.Count == _maxProfiles)
                {
                    string? oldest = null; long revision = long.MaxValue;
                    foreach (var pair in _histories)
                        if (pair.Value.Revision < revision) { oldest = pair.Key; revision = pair.Value.Revision; }
                    if (oldest is not null) _histories.Remove(oldest);
                }
                _histories[id] = history = new();
            }
            history.Lines.Enqueue(entry);
            history.Chars += entry.Length;
            while (history.Lines.Count > _maxLines || history.Chars > _maxChars)
                history.Chars -= history.Lines.Dequeue().Length;
            history.Revision = ++_revision;
        }
    }

    public ProfileLogSnapshot? Read(string? id, long knownRevision = -1)
    {
        lock (_gate)
        {
            if (id is null || !_histories.TryGetValue(id, out var history))
                return knownRevision == 0 ? null : new(0, Array.Empty<string>());
            return knownRevision == history.Revision ? null : new(history.Revision, history.Lines.ToArray());
        }
    }

    public void Clear(string id) { lock (_gate) _histories.Remove(id); }
    public string Text(string id) => string.Join(Environment.NewLine, Read(id)!.Lines);
}

/// <summary>Bounded text view for selection; the full history remains available to Copy log.</summary>
public static class ProfileLogPreview
{
    public const int MaxChars = 24_000;
    private const string Notice = "[Live preview limited. Copy log for the full buffered history.]";
    public static string Format(IReadOnlyList<string> lines)
    {
        int start = lines.Count;
        int length = 0;
        int separator = Environment.NewLine.Length;
        while (start > 0)
        {
            int add = lines[start - 1].Length + (start == lines.Count ? 0 : separator);
            if (add > MaxChars - length) break;
            length += add;
            start--;
        }
        if (start == 0) return string.Join(Environment.NewLine, lines);
        // Keep only whole entries, including the notice, within the layout budget.
        while (start < lines.Count && length > MaxChars - Notice.Length - separator)
        {
            length -= lines[start++].Length;
            if (start < lines.Count) length -= separator;
        }
        var preview = new StringBuilder(length + Notice.Length + separator);
        preview.AppendLine(Notice);
        for (int i = start; i < lines.Count; i++)
        {
            if (i > start) preview.AppendLine();
            preview.Append(lines[i]);
        }
        return preview.ToString();
    }
}
