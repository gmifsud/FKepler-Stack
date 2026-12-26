using System.Diagnostics;
using Kepler.Calls;
using Kepler.Compensation;
using Kepler.Configuration;
using Kepler.Hosting;
using Microsoft.Extensions.Logging;

namespace Kepler.Core.Tests;

/// <summary>The records on a real disk, which fails when the test says so.</summary>
public sealed class FileCompensationStoreTests : IDisposable
{
    private const string Id = "0193f0d2a7c07e1c9a3c5d2b1f0e8a77";

    private static readonly CompensationRecord Record = new(Id, "cancel", new Order("ünï\n\"x\"", 7) { Lines = { ["a"] = 0.1 }, Note = "n" }, "blue", CallContext.Empty.Headers.Add("tenant", "7").Add("none", null));

    private readonly string _directory = Path.Combine(Directory.CreateTempSubdirectory("kepler-").FullName, "records");
    private readonly Journal _journal = new();
    private readonly List<FileCompensationStore> _all = [];

    private string PathOfRecord => Path.Combine(_directory, $"{Id}.json");

    public sealed record Order(string Article, int Count)
    {
        public Dictionary<string, double> Lines { get; } = [];

#pragma warning disable CA1051 // An application can have one, and it must not be lost
        public string? Note;
#pragma warning restore CA1051
    }

    public void Dispose()
    {
        _all.ForEach(each => each.Dispose());
        Directory.Delete(Path.GetDirectoryName(_directory)!, recursive: true);
    }

    [Fact, Parity("KP-TXN-02")]
    public async Task A_record_comes_back_as_it_was()
    {
        var record = Record with { Arguments = new Order("ünï\n\"x\"", 7) { Note = "n" } };
        using (var first = await OpenAsync())
        {
            await first.AddAsync(record);
        }

        var store = Create();
        Assert.Equal([Id], await store.OpenAsync());
        var read = (await store.ReadAsync(Id))!;

        var order = Assert.IsType<Order>(read.Arguments);
        Assert.Equal(("ünï\n\"x\"", 7, "n"), (order.Article, order.Count, order.Note));
        Assert.Equal(("cancel", "blue"), (read.Name, read.Tag));
        Assert.False(await store.HasSucceededAsync(Id));
        Assert.Equal(record.Headers, read.Headers);
        await store.CompleteAsync(Id);
        Assert.True(await store.HasSucceededAsync(Id));
        await store.RemoveAsync(Id);
        Assert.Equal([".lock"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    /// <summary>Here <c>Lines</c> has no setter, so it would come back empty.</summary>
    [Fact]
    public async Task What_would_not_come_back_is_refused_before_the_step()
    {
        var store = await OpenAsync();

        var failure = await Assert.ThrowsAsync<CompensationRecordException>(() => store.AddAsync(Record));

        Assert.Contains("setter", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ünï", failure.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(PathOfRecord));
    }

    public sealed class Tangled
    {
        public Tangled? Self { get; set; }
    }

    [Fact]
    public async Task What_cannot_be_written_is_refused_before_the_step()
    {
        var store = Create(handlers: [new("cancel", typeof(Tangled), (_, _, _) => Task.CompletedTask)]);
        await store.OpenAsync();
        var tangled = new Tangled();
        tangled.Self = tangled;

        await Assert.ThrowsAsync<CompensationRecordException>(() => store.AddAsync(Record with { Arguments = tangled }));

        Assert.False(File.Exists(PathOfRecord));
    }

    /// <summary>S9b-2: wherever the file ends, it is a whole record, or none, and never a success that was not noted.</summary>
    [Fact]
    public async Task A_file_that_is_cut_off_anywhere_is_never_taken_for_something_else()
    {
        var store = await OpenAsync();
        await store.AddAsync(Plain());
        var begun = (await File.ReadAllBytesAsync(PathOfRecord, Token)).Length;
        await store.CompleteAsync(Id);
        var whole = await File.ReadAllBytesAsync(PathOfRecord, Token);
        Assert.Equal(begun + 5, whole.Length);

        for (var length = 0; length <= whole.Length; length++)
        {
            await File.WriteAllBytesAsync(PathOfRecord, whole[..length], Token);
            if (length < begun)
            {
                await Assert.ThrowsAsync<CompensationRecordException>(() => store.ReadAsync(Id));
            }
            else
            {
                Assert.NotNull(await store.ReadAsync(Id));
            }

            Assert.Equal(length == whole.Length, await store.HasSucceededAsync(Id));
        }
    }

    /// <summary>S9b-2 and S9b-3: whatever fails while a record is written, there is none.</summary>
    [Theory]
    [InlineData(nameof(FileCompensationStore.Moment.Written))]
    [InlineData(nameof(FileCompensationStore.Moment.Renamed))]
    [InlineData(nameof(FileCompensationStore.Moment.Added))]
    public async Task A_record_that_fails_leaves_nothing_behind(string moment)
    {
        var store = await OpenAsync(moment);

        await Assert.ThrowsAsync<IOException>(() => store.AddAsync(Plain()));

        Assert.Equal([".lock"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    /// <summary>Otherwise the next start takes the step for one that has succeeded, although the application has seen it fail.</summary>
    [Theory]
    [InlineData(nameof(FileCompensationStore.Moment.Noted))]
    [InlineData(nameof(FileCompensationStore.Moment.Noted), nameof(FileCompensationStore.Moment.TakingBack))]
    [InlineData(nameof(FileCompensationStore.Moment.Noted), nameof(FileCompensationStore.Moment.TakenBack))]
    public async Task A_note_that_fails_is_taken_back(params string[] failing)
    {
        var store = await OpenAsync(failing);
        await store.AddAsync(Plain());

        await Assert.ThrowsAsync<IOException>(() => store.CompleteAsync(Id));

        Assert.False(await store.HasSucceededAsync(Id));
        Assert.NotNull(await store.ReadAsync(Id));
    }

    /// <summary>A step that has succeeded needs no handler any more.</summary>
    [Fact]
    public async Task A_note_counts_whatever_the_record_says()
    {
        var store = await OpenAsync();
        await File.WriteAllTextAsync(PathOfRecord, """{"Version":1,"Name":"renamed since","Tag":null,"Headers":{},"Arguments":{}}""" + "\ndone\n", Token);

        Assert.True(await store.HasSucceededAsync(Id));
    }

    public sealed record Strict
    {
        public Strict(int number) => Number = number > 0 ? number : throw new FormatException("s3cret");

        public int Number { get; }
    }

    /// <summary>The reason can hold what the step worked on, and a log gets it.</summary>
    [Fact]
    public async Task What_a_type_refuses_is_a_damaged_file_and_its_content_is_not_shown()
    {
        var store = Create(handlers: [new("cancel", typeof(Strict), (_, _, _) => Task.CompletedTask)]);
        await store.OpenAsync();
        await File.WriteAllTextAsync(PathOfRecord, """{"Version":1,"Name":"cancel","Tag":null,"Headers":{},"Arguments":{"Number":-1}}""" + "\n", Token);

        var failure = await Assert.ThrowsAsync<CompensationRecordException>(() => store.ReadAsync(Id));

        Assert.Contains("FormatException", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", failure.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A disk that does not answer must not keep the process from ending.</summary>
    [Fact]
    public async Task Work_that_hangs_does_not_hold_up_the_end_and_keeps_the_directory()
    {
        var store = await OpenAsync();
        using var gate = new ManualResetEventSlim();
        store.Hold = gate;
        var hanging = store.AddAsync(Plain());
        Assert.True(SpinWait.SpinUntil(() => store.IsHeld, TimeSpan.FromSeconds(10)));

        var started = Stopwatch.StartNew();
        store.Dispose();

        Assert.InRange(started.ElapsedMilliseconds, 100, 5000);
        await Assert.ThrowsAsync<IOException>(() => Create().OpenAsync());
        gate.Set();
        await hanging;
    }

    [Fact]
    public async Task Without_the_directory_nothing_can_be_recorded()
    {
        var store = await OpenAsync();
        Directory.Delete(_directory, recursive: true);

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => store.AddAsync(Plain()));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => store.CompleteAsync(Id));
    }

    [Fact]
    public async Task What_a_crash_left_unfinished_is_removed_at_the_start()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, $"{Id}.tmp"), "{\"Vers", Token);
        await File.WriteAllTextAsync(Path.Combine(_directory, "own.tmp"), "somebody else's", Token);

        Assert.Empty(await Create().OpenAsync());

        Assert.Equal([".lock", "own.tmp"], Directory.GetFiles(_directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>S9b-6 (SEC-001).</summary>
    [Theory]
    [InlineData("""{"Version":1,"Name":"System.Diagnostics.Process","Tag":null,"Headers":{},"Arguments":{}}""")]
    [InlineData("""{"Version":1,"Name":"other","Tag":null,"Headers":{},"Arguments":{}}""")]
    [InlineData("""{"Version":2,"Name":"cancel","Tag":null,"Headers":{},"Arguments":{"Article":"a","Count":1}}""")]
    [InlineData("""{"Version":1,"Name":"cancel","Tag":null,"Headers":{},"Arguments":null}""")]
    [InlineData("""{"Version":1,"Name":"cancel","Tag":null,"Headers":{},"Arguments":[1]}""")]
    [InlineData("""{"Version":1,"Name":"cancel","Tag":null,"Headers":null,"Arguments":{"Article":"a","Count":1}}""")]
    [InlineData("""{"Version":1,"Name":"cancel","Tag":null,"Arguments":{"Article":"a","Count":1}}""")]
    [InlineData("""{"Version":1,"Name":"cancel","Tag":null,"Headers":{}}""")]
    [InlineData("""{"Version":1,"Tag":null,"Headers":{},"Arguments":{}}""")]
    [InlineData("null")]
    [InlineData("rubbish")]
    [InlineData("")]
    public async Task A_file_creates_only_what_the_application_has_registered(string text)
    {
        var store = await OpenAsync();
        await File.WriteAllTextAsync(PathOfRecord, text + "\n", Token);

        await Assert.ThrowsAsync<CompensationRecordException>(() => store.ReadAsync(Id));

        Assert.True(File.Exists(PathOfRecord));
    }

    [Fact]
    public async Task A_type_in_a_file_means_nothing()
    {
        var store = await OpenAsync();
        await File.WriteAllTextAsync(PathOfRecord, """{"$type":"System.Diagnostics.Process, System","Version":1,"Name":"cancel","Tag":null,"Headers":{},"Arguments":{"$type":"System.IO.FileInfo","Article":"a","Count":1}}""" + "\n", Token);

        Exception? failure = null;
        CompensationRecord? read = null;
        try
        {
            read = await store.ReadAsync(Id);
        }
        catch (CompensationRecordException refused)
        {
            failure = refused;
        }

        Assert.True(failure is not null || read?.Arguments is Order);
    }

    [Fact]
    public async Task A_file_that_somebody_has_removed_is_not_waited_for()
    {
        var store = await OpenAsync();

        Assert.Null(await store.ReadAsync(Id));
        Assert.False(await store.HasSucceededAsync(Id));
    }

    /// <summary>S9b-7.</summary>
    [Fact]
    public async Task Nobody_else_can_read_it()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has other rights");
        var store = await OpenAsync();
        await store.AddAsync(Plain());

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(PathOfRecord));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_directory));
        }
    }

    [Fact]
    public async Task A_directory_that_everybody_can_write_to_is_refused_and_one_for_the_group_is_reported()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has other rights");
        Directory.CreateDirectory(_directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_directory, (UnixFileMode)0b111_111_111);
            await Assert.ThrowsAsync<InvalidSettingException>(() => Create().OpenAsync());

            File.SetUnixFileMode(_directory, (UnixFileMode)0b111_111_101);
            await OpenAsync();
            // It is not this node's place to change what an administrator has set
            Assert.Equal((UnixFileMode)0b111_111_101, File.GetUnixFileMode(_directory));
        }

        Assert.Contains("The group of", Assert.Single(_journal.Entries), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_directory_has_to_be_set() =>
        Assert.Equal(KeplerKeys.CompensationDirectory.Name, (await Assert.ThrowsAsync<InvalidSettingException>(() => Create(directory: "").OpenAsync())).Key);

    [Fact]
    public async Task One_directory_belongs_to_one_store()
    {
        var first = await OpenAsync();
        await first.AddAsync(Plain());

        var failure = await Assert.ThrowsAsync<IOException>(() => Create().OpenAsync());

        Assert.Contains("filepersistent.dir", failure.Message, StringComparison.Ordinal);
        first.Dispose();
        Assert.Equal([Id], await Create().OpenAsync());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => first.CompleteAsync(Id));
    }

    [Fact]
    public async Task Files_of_a_Java_node_are_counted_and_left_alone()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "persistent_1"), "x", Token);
        await File.WriteAllTextAsync(Path.Combine(_directory, "persistent_2"), "x", Token);
        await File.WriteAllTextAsync(Path.Combine(_directory, "notes.json"), "x", Token);

        Assert.Empty(await Create().OpenAsync());

        Assert.StartsWith("2 files in", Assert.Single(_journal.Entries), StringComparison.Ordinal);
        Assert.Equal(4, Directory.GetFiles(_directory).Length);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static CompensationRecord Plain() => Record with { Arguments = new Order("ünï", 7) };

    private async Task<FailingStore> OpenAsync(params string[] failing)
    {
        var store = Create(failing);
        await store.OpenAsync();
        return store;
    }

    private FailingStore Create(string[]? failing = null, string? directory = null, CompensationHandler[]? handlers = null)
    {
        var store = new FailingStore(
            new Settings([KeyValuePair.Create(KeplerKeys.CompensationDirectory.Name, directory ?? _directory)]),
            handlers ?? [new("cancel", typeof(Order), (_, _, _) => Task.CompletedTask)],
            _journal)
        { Failing = failing ?? [] };
        _all.Add(store);
        return store;
    }

    private sealed class FailingStore(Settings settings, IEnumerable<CompensationHandler> handlers, ILogger<FileCompensationStore> logger) : FileCompensationStore(settings, handlers, logger)
    {
        public required string[] Failing { get; init; }

        public ManualResetEventSlim? Hold { get; set; }

        public bool IsHeld { get; private set; }

        private protected override TimeSpan Patience => TimeSpan.FromMilliseconds(200);

        private protected override void At(Moment moment)
        {
            if (Hold is { } gate)
            {
                IsHeld = true;
                gate.Wait(TimeSpan.FromSeconds(20));
            }

            if (Failing.Contains(moment.ToString()))
            {
                throw new IOException("No space left on device");
            }
        }
    }

    private sealed class Journal : ILogger<FileCompensationStore>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Entries.Add(formatter(state, exception));
    }
}
