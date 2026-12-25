using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using TunnelTree.App.Models;

namespace TunnelTree.App.Diagnostics;

/// <summary>Process-wide application events, separate from profile/core stdout and stderr.</summary>
public sealed class ApplicationJournal : IAsyncDisposable
{
    private const string BufferId = "application";
    private const int MaxMessageChars = 2048;
    private readonly ProfileLogBuffer _buffer = new(maxProfiles: 1);
    private readonly Channel<string>? _pending;
    private readonly Task _writer;
    private readonly long _maxFileBytes;
    private long _dropped;
    public static ApplicationJournal Current { get; private set; } = new(null);
    public string? FilePath { get; }

    public ApplicationJournal(string? directory, long maxFileBytes = 1024 * 1024)
    {
        if (maxFileBytes < 4096) throw new ArgumentOutOfRangeException(nameof(maxFileBytes));
        _maxFileBytes = maxFileBytes;
        if (directory is null) { _writer = Task.CompletedTask; return; }
        FilePath = Path.Combine(directory, $"application-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}-{Guid.NewGuid():N}.log");
        _pending = Channel.CreateBounded<string>(new BoundedChannelOptions(512)
        {
            SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest
        }, _ => Interlocked.Increment(ref _dropped));
        _writer = Task.Run(WriteFileAsync);
    }

    public static void Start(string directory)
    {
        Current = new ApplicationJournal(directory);
        Current.Write("app", BuildIdentity());
        Current.Write("app", $"Executable: {Environment.ProcessPath ?? "unknown"}; Base directory: {AppContext.BaseDirectory}; PID={Environment.ProcessId}");
        Current.Write("app", $"Application log file: {Current.FilePath}");
    }

    public static string BuildIdentity()
    {
        var version = typeof(ApplicationJournal).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ApplicationJournal).Assembly.GetName().Version?.ToString() ?? "unknown";
        return $"TunnelTree {version}; dynamic code={RuntimeFeature.IsDynamicCodeSupported}; {RuntimeInformation.FrameworkDescription}; {RuntimeInformation.ProcessArchitecture}; {Environment.OSVersion}";
    }

    public void Write(string category, string message)
    {
        // No config JSON, engine output, exception messages or credentials should be passed here.
        message = message.Replace('\r', ' ').Replace('\n', ' ');
        if (message.Length > MaxMessageChars) message = message[..MaxMessageChars] + " … [truncated]";
        _buffer.Append(BufferId, category, message);
        _pending?.Writer.TryWrite($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{category}] {message}");
    }

    public void Failure(string operation, Exception error) =>
        Write("error", $"{operation}: {error.GetType().Name}; HRESULT=0x{error.HResult:X8}");

    public void Engine(string operation, SingBoxEngineLocation location) =>
        Write("engine", $"{operation}: source={location.Source}; path={location.Path ?? "not found"}; exists={File.Exists(location.Path)}");

    public ProfileLogSnapshot? Read(long knownRevision = -1) => _buffer.Read(BufferId, knownRevision);
    public string Text() => _buffer.Text(BufferId);

    private async Task WriteFileAsync()
    {
        StreamWriter? writer = null;
        try
        {
            string path = FilePath!;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            writer = Open(path);
            PruneOldFiles(Path.GetDirectoryName(path)!);
            await foreach (string line in _pending!.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                long dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0) await WriteLineAsync($"[{DateTimeOffset.Now:O}] [app] {dropped} queued file entries dropped.").ConfigureAwait(false);
                await WriteLineAsync(line).ConfigureAwait(false);
            }

            async Task WriteLineAsync(string entry)
            {
                if (writer!.BaseStream.Length + Encoding.UTF8.GetByteCount(entry) + Environment.NewLine.Length > _maxFileBytes)
                {
                    await writer.DisposeAsync().ConfigureAwait(false);
                    File.Move(path, path + ".previous", overwrite: true);
                    writer = Open(path);
                }
                await writer.WriteLineAsync(entry).ConfigureAwait(false);
                // The application journal is low volume and independent from sing-box output.
                // Flush off the UI thread, so diagnostics survive abnormal exits where possible.
                await writer.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _buffer.Append(BufferId, "error", $"Application log file unavailable: {ex.GetType().Name}. In-memory logging continues.");
            _pending!.Writer.TryComplete();
        }
        finally
        {
            if (writer is not null)
                try { await writer.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    private static StreamWriter Open(string path) => new(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
        bufferSize: 4096, useAsync: true), new UTF8Encoding(false));

    private static void PruneOldFiles(string directory)
    {
        // Each process gets its own file. Keep the ten most recent sessions, plus one rotation
        // per session; skip files held by another live process.
        try
        {
            foreach (var old in new DirectoryInfo(directory).EnumerateFiles("application-*.log")
                         .OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(10))
            {
                try
                {
                    using (new FileStream(old.FullName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    old.Delete();
                    File.Delete(old.FullName + ".previous");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _pending?.Writer.TryComplete();
        await _writer.ConfigureAwait(false);
    }
}
