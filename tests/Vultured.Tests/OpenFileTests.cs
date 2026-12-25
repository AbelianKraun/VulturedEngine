using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The files that the Animator, Logic graph, Dialogue and Strings windows show, while other programs write them.</summary>
public sealed class OpenFileTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();

    public void Dispose() => File.Delete(_path);

    private void Write(string text, int seconds)
    {
        File.WriteAllText(_path, text);
        File.SetLastWriteTimeUtc(_path, DateTime.UtcNow.AddSeconds(seconds));
    }

    private string Content() => File.ReadAllText(_path) is var text && text == "broken" ? throw new InvalidDataException("A bad quote.") : text;

    [Fact]
    public void A_file_that_cannot_be_understood_waits_for_its_next_change()
    {
        Write("one", 0);
        var file = new OpenFile(_path);
        Assert.Equal("one", file.Read(null, Content));
        Write("broken", 5);
        var reads = 0;
        for (var frame = 0; frame < 3; frame++)
            Assert.Equal("one", file.Read("one", () =>
            {
                reads++;
                return Content();
            }));
        Assert.Equal((1, "A bad quote."), (reads, file.Error));
        Write("two", 10);
        Assert.Equal("two", file.Read("one", Content));
        Assert.Null(file.Error);
    }

    [Fact]
    public void A_file_that_something_else_holds_is_read_once_it_is_free()
    {
        Write("one", 0);
        var file = new OpenFile(_path) { Pause = TimeSpan.Zero };
        Write("two", 5);
        using (File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Equal("one", file.Read("one", Content));
        Assert.NotNull(file.Error);
        Assert.Equal("two", file.Read("one", Content));
        Assert.Null(file.Error);
    }

    [Fact]
    public void What_the_window_wrote_is_not_read_back()
    {
        var file = new OpenFile(_path);
        Write("mine", 5);
        file.Written();
        Assert.False(file.Changed);
        Assert.Equal("shown", file.Read("shown", Content));
    }

    [Fact]
    public void A_file_that_something_else_wrote_counts_as_changed_until_it_is_read()
    {
        Write("one", 0);
        var file = new OpenFile(_path);
        Assert.False(file.Changed);
        Write("two", 5);
        Assert.True(file.Changed);
        Assert.Equal("two", file.Read("one", Content));
        Assert.False(file.Changed);
    }
}
