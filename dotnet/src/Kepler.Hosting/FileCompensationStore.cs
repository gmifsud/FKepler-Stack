using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Kepler.Compensation;
using Kepler.Configuration;
using Microsoft.Extensions.Logging;

namespace Kepler.Hosting;

/// <summary>
/// One file for each step. The first line is the record, in JSON. A second one says that the step has succeeded. The file names the
/// handler and never a type, so it can create only what the application has registered (SEC-001).
/// </summary>
internal partial class FileCompensationStore(Settings settings, IEnumerable<CompensationHandler> handlers, ILogger<FileCompensationStore> logger) : ICompensationStore, IDisposable
{
    private const int Version = 1;
    private const string Extension = ".json";
    private const string Unfinished = ".tmp";
    private const string LockName = ".lock";
    private const string JavaFiles = "persistent_*";
    private const byte EndOfLine = (byte)'\n';
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    // Otherwise a field would be lost without a word
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

    private readonly string _directory = settings.Get(KeplerKeys.CompensationDirectory);
    /// <summary>The <see cref="Compensator"/> refuses a name that is there twice.</summary>
    private readonly FrozenDictionary<string, Type> _types = handlers.DistinctBy(handler => handler.Name).ToFrozenDictionary(handler => handler.Name, handler => handler.Arguments);
    /// <summary>Read by whoever works with a file, and written to end it all.</summary>
    private readonly ReaderWriterLockSlim _ending = new();
    private FileStream? _lock;

    private static ReadOnlySpan<byte> Success => "done\n"u8;
    private static ReadOnlySpan<byte> NoSuccess => "failed\n"u8;

    /// <summary>A moment at which the process can die. For tests.</summary>
    internal enum Moment
    {
        Written,
        Renamed,
        Added,
        Noted,
        TakingBack,
        TakenBack,
        Completed,
        Removed,
    }

    public Task<IReadOnlyList<string>> OpenAsync() => Task.Run<IReadOnlyList<string>>(() =>
    {
        if (_directory.Length == 0)
        {
            throw new InvalidSettingException(KeplerKeys.CompensationDirectory.Name, "a directory that outlasts the process");
        }

        List<string> changed = [];
        for (var each = Path.GetFullPath(_directory); !Directory.Exists(each) && Path.GetDirectoryName(each) is { } parent; each = parent)
        {
            changed.Add(parent);
        }

        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_directory);
        }
        else if (Directory.CreateDirectory(_directory, OwnerOnly | UnixFileMode.UserExecute).UnixFileMode is var mode && mode.HasFlag(UnixFileMode.OtherWrite))
        {
            // Whoever can write a file there chooses what this node undoes
            throw new InvalidSettingException(KeplerKeys.CompensationDirectory.Name, "a directory that not everybody can write to");
        }
        else if (mode.HasFlag(UnixFileMode.GroupWrite))
        {
            LogGroupCanWrite(_directory);
        }

        changed.ForEach(FlushDirectory);

        try
        {
            _lock = new FileStream(PathOf(LockName, ""), Restricted(FileMode.OpenOrCreate));
        }
        catch (IOException taken)
        {
            throw new IOException($"'{_directory}' cannot be used, probably because another process does. Each node needs a directory of its own in '{KeplerKeys.CompensationDirectory.Name}'", taken);
        }

        foreach (var id in Identifiers(Unfinished))
        {
            // Its step has never begun
            File.Delete(PathOf(id, Unfinished));
        }

        if (Directory.EnumerateFiles(_directory, JavaFiles).Count() is > 0 and var java)
        {
            LogJavaFiles(java, _directory);
        }

        return [.. Identifiers(Extension).Order(StringComparer.Ordinal)];
    });

    public Task AddAsync(CompensationRecord record) => DoAsync(() =>
    {
        var bytes = Write(record);
        var unfinished = PathOf(record.Id, Unfinished);
        var path = PathOf(record.Id, Extension);
        try
        {
            using (var file = new FileStream(unfinished, Restricted(FileMode.CreateNew)))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }

            At(Moment.Written);
            File.Move(unfinished, path);
            At(Moment.Renamed);
            FlushDirectory(_directory);
            At(Moment.Added);
        }
        catch
        {
            // The step will not run. If this fails too, the next start undoes it all the same, which its handler has to cope with
            TryTo(() => File.Delete(unfinished));
            TryTo(() => File.Delete(path));
            throw;
        }

        return true;
    });

    public Task CompleteAsync(string id) => DoAsync(() =>
    {
        using var file = new FileStream(PathOf(id, Extension), Restricted(FileMode.Open));
        var length = file.Seek(0, SeekOrigin.End);
        try
        {
            file.Write(Success);
            file.Flush(flushToDisk: true);
            At(Moment.Noted);
        }
        catch
        {
            if (!TryTo(() =>
            {
                At(Moment.TakingBack);
                file.SetLength(length);
                At(Moment.TakenBack);
                file.Flush(flushToDisk: true);
            }))
            {
                // Whatever stands there now, with this behind it, it is no note. If the disk refuses that as well, nothing helps
                TryTo(() =>
                {
                    file.Seek(0, SeekOrigin.End);
                    file.Write(NoSuccess);
                    file.Flush(flushToDisk: true);
                });
            }

            throw;
        }

        At(Moment.Completed);
        return true;
    });

    public Task RemoveAsync(string id) => DoAsync(() =>
    {
        // Without waiting for the disk: a file that comes back after a power failure says how its step ended, or is undone twice
        File.Delete(PathOf(id, Extension));
        At(Moment.Removed);
        return true;
    });

    public Task<bool> HasSucceededAsync(string id) => DoAsync(() =>
        BytesOf(id) is { } bytes && Array.IndexOf(bytes, EndOfLine) is >= 0 and var end && bytes.AsSpan(end + 1).SequenceEqual(Success));

    public Task<CompensationRecord?> ReadAsync(string id) => DoAsync(() => BytesOf(id) is { } bytes ? Read(id, bytes) : null);

    public void Dispose()
    {
        // After the last write: as soon as the lock is gone, another process can undo what is still open
        if (_ending.TryEnterWriteLock(Patience))
        {
            _lock?.Dispose();
            _lock = null;
            _ending.ExitWriteLock();
        }

        // Otherwise the disk hangs. The lock then ends with the process
        GC.SuppressFinalize(this);
    }

    /// <summary>How long the end waits for the disk.</summary>
    private protected virtual TimeSpan Patience => TimeSpan.FromSeconds(5);

    /// <summary>Lets a test end the process, or make the disk fail.</summary>
    private protected virtual void At(Moment moment)
    {
    }

    private byte[] Write(CompensationRecord record)
    {
        try
        {
            // The type that it will be read as, not that of the object
            var type = _types[record.Name];
            var arguments = JsonSerializer.SerializeToUtf8Bytes(record.Arguments, type, Options);
            var again = JsonSerializer.SerializeToUtf8Bytes(JsonSerializer.Deserialize(arguments, type, Options), type, Options);
            if (!arguments.AsSpan().SequenceEqual(again))
            {
                throw new CompensationRecordException($"What '{record.Name}' needs is not the same after it has been written and read. Every property needs a setter or a parameter of the constructor");
            }

            using var json = JsonDocument.Parse(arguments);
            return [.. JsonSerializer.SerializeToUtf8Bytes(new Content(Version, record.Name, record.Tag, record.Headers, json.RootElement), Options), EndOfLine];
        }
        catch (Exception failure) when (failure is not CompensationRecordException)
        {
            // Of the serializer, or of the type itself
            throw new CompensationRecordException($"What '{record.Name}' needs cannot be recorded", failure);
        }
    }

    private CompensationRecord Read(string id, byte[] bytes)
    {
        var end = Array.IndexOf(bytes, EndOfLine);
        try
        {
            if (end < 0 || JsonSerializer.Deserialize<Content>(bytes.AsSpan(0, end), Options) is not { Name: not null, Headers: not null } content)
            {
                throw new CompensationRecordException("The file is damaged");
            }

            if (content.Version != Version)
            {
                throw new CompensationRecordException($"The file has the version {content.Version.ToString(CultureInfo.InvariantCulture)}, and this node knows only {Version}");
            }

            var type = _types.GetValueOrDefault(content.Name) ?? throw new CompensationRecordException("The application has no compensation with the name that the file has");
            return new CompensationRecord(id, content.Name, content.Arguments.Deserialize(type, Options) ?? throw new CompensationRecordException("The file is damaged"), content.Tag, content.Headers);
        }
        catch (Exception failure) when (failure is not CompensationRecordException)
        {
            // Without the failure itself: it can quote what is in the file, and this goes to a log
            throw new CompensationRecordException($"The file is damaged, or does not fit the type that the application has now ({failure.GetType().Name})");
        }
    }

    private static bool TryTo(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Whoever calls this throws a better one
            return false;
        }
    }

    private static FileStreamOptions Restricted(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.None, BufferSize = 0 };
        if (!OperatingSystem.IsWindows() && mode != FileMode.Open)
        {
            options.UnixCreateMode = OwnerOnly;
        }

        return options;
    }

    /// <summary>Only files that are named as this store names them. Any other belongs to somebody else.</summary>
    private List<string> Identifiers(string extension) =>
        Directory.EnumerateFiles(_directory, $"*{extension}").Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(name => Guid.TryParseExact(name, "N", out _)).ToList();

    private byte[]? BytesOf(string id)
    {
        try
        {
            return File.ReadAllBytes(PathOf(id, Extension));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private string PathOf(string id, string extension) => Path.Combine(_directory, id + extension);

    /// <summary>The disk makes its caller wait, so not on the caller's thread.</summary>
    private Task<T> DoAsync<T>(Func<T> work) => Task.Run(() =>
    {
        _ending.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_lock is null, this);
            return work();
        }
        finally
        {
            _ending.ExitReadLock();
        }
    });

    /// <summary>Without this, a new name can be missing after a power failure. Windows has nothing like it.</summary>
    private static void FlushDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var handle = Native.Open(directory, Native.ReadOnly);
        var hasFailed = handle < 0 || Native.Sync(handle) != 0;
        var error = Marshal.GetLastPInvokeError();
        if (handle >= 0)
        {
            _ = Native.Close(handle);
        }

        if (hasFailed)
        {
            throw new IOException($"'{directory}' cannot be written to the disk: {Marshal.GetPInvokeErrorMessage(error)}");
        }
    }

    [LoggerMessage(1, LogLevel.Warning, "{Count} files in {Directory} seem to come from a Java node. This node cannot read them, and nobody undoes their steps. Let the Java node finish them first")]
    private partial void LogJavaFiles(int count, string directory);

    [LoggerMessage(2, LogLevel.Warning, "The group of {Directory} can write to it, and so make this node undo what it wants")]
    private partial void LogGroupCanWrite(string directory);

    /// <summary>The first line of a file.</summary>
    /// <param name="Name">Of the handler.</param>
    private sealed record Content(int Version, string Name, string? Tag, ImmutableDictionary<string, string?> Headers, JsonElement Arguments);

    private static class Native
    {
        public const int ReadOnly = 0;

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int Sync(int handle);

        [DllImport("libc", EntryPoint = "close")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static extern int Close(int handle);
    }
}
