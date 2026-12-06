using Vultured.Editor;

namespace Vultured.Tests;

public class EditorConsoleTests
{
    [Fact]
    public void Ring_buffer_keeps_the_newest_messages_oldest_first_and_counts_follow_eviction()
    {
        var console = new EditorConsole(capacity: 3);
        console.Add(LogLevel.Error, "boom");
        console.Add(LogLevel.Info, "one");
        console.Add(LogLevel.Warning, "careful");
        console.Add(LogLevel.Debug, "two");

        Assert.Equal(["one", "careful", "two"], console.Entries().Select(entry => entry.Message));
        Assert.Equal(new ConsoleCounts(Info: 2, Warnings: 1, Errors: 0), console.Counts);
    }

    [Fact]
    public void Filters_combine_level_toggles_and_case_insensitive_search()
    {
        var console = new EditorConsole();
        console.Add(LogLevel.Info, "Saved Main");
        console.Add(LogLevel.Warning, "Texture missing");
        console.Add(LogLevel.Error, "Script.cs(3,1): error CS1002");
        console.Add(LogLevel.Error, "NullReferenceException in Scripts.Spin");

        string[] Show(ConsoleFilter filter) => [.. console.View(filter).Select(row => row.Entry.Message)];

        Assert.Equal(4, Show(new()).Length);
        Assert.Equal(["Saved Main", "Texture missing"], Show(new(Errors: false)));
        Assert.Equal(["Script.cs(3,1): error CS1002", "NullReferenceException in Scripts.Spin"], Show(new(Info: false, Warnings: false)));
        Assert.Equal(["NullReferenceException in Scripts.Spin"], Show(new(Search: "scripts.SPIN")));
        Assert.Empty(Show(new(Errors: false, Search: "cs1002")));
    }

    [Fact]
    public void Collapse_groups_identical_messages_at_their_first_occurrence()
    {
        var console = new EditorConsole();
        console.Add(LogLevel.Error, "boom");
        console.Add(LogLevel.Info, "tick");
        console.Add(LogLevel.Error, "boom");
        console.Add(LogLevel.Info, "boom");
        console.Add(LogLevel.Error, "boom");

        var rows = console.View(new(Collapse: true));

        Assert.Equal([("boom", LogLevel.Error, 3), ("tick", LogLevel.Info, 1), ("boom", LogLevel.Info, 1)],
            rows.Select(row => (row.Entry.Message, row.Entry.Level, row.Count)));
        Assert.Equal(0, rows[0].Entry.Sequence);
        Assert.All(console.View(new()), row => Assert.Equal(1, row.Count));
    }

    [Fact]
    public void Clear_empties_the_buffer_resets_counts_and_changes_the_version()
    {
        var console = new EditorConsole();
        console.Add(LogLevel.Error, "boom");
        var version = console.Version;

        console.Clear();

        Assert.Empty(console.Entries());
        Assert.Equal(default, console.Counts);
        Assert.NotEqual(version, console.Version);
        console.Add(LogLevel.Info, "again");
        Assert.Equal(["again"], console.Entries().Select(entry => entry.Message));
    }

    [Fact]
    public void Concurrent_writers_lose_nothing_but_evicted_messages()
    {
        const int threads = 8, perThread = 5000, capacity = 1000;
        var console = new EditorConsole(capacity);

        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, thread =>
        {
            for (var index = 0; index < perThread; index++)
                console.Add(index % 3 == 0 ? LogLevel.Error : LogLevel.Info, $"{thread}:{index}");
        });

        var entries = console.Entries();
        Assert.Equal(capacity, entries.Length);
        Assert.Equal(Enumerable.Range(threads * perThread - capacity, capacity).Select(n => (long)n), entries.Select(entry => entry.Sequence));
        var counts = console.Counts;
        Assert.Equal(capacity, counts.Info + counts.Warnings + counts.Errors);
        Assert.Equal(entries.Count(entry => entry.Level == LogLevel.Error), counts.Errors);
    }

    [Fact]
    public void Forwarding_sink_keeps_the_previous_sink_and_records_the_message()
    {
        var console = new EditorConsole();
        var forwarded = new List<string>();

        console.Forwarding((level, message) => forwarded.Add($"{level}:{message}"))(LogLevel.Warning, "low memory");

        Assert.Equal(["Warning:low memory"], forwarded);
        Assert.Equal(new ConsoleCounts(0, 1, 0), console.Counts);
    }
}
