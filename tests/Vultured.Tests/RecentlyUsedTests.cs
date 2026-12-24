using Xunit;

namespace Vultured.Tests;

/// <summary>The cache behind the render targets of weighted transparency, one set for each size of picture.</summary>
public sealed class RecentlyUsedTests
{
    [Fact]
    public void A_new_size_every_frame_keeps_a_few_and_those_of_one_frame_all_stay()
    {
        List<int> released = [];
        var sizes = new RecentlyUsed<int, int>(most: 3, frames: 10, released.Add);
        for (var width = 0; width < 100; width++)
        {
            sizes.BeginFrame();
            Assert.Equal(width, sizes.Get(width, static width => width));
            Assert.InRange(sizes.Count, 1, 3);
        }
        Assert.Equal(Enumerable.Range(0, 97), released);

        sizes.BeginFrame();
        for (var view = 200; view < 206; view++) sizes.Get(view, static view => view);
        Assert.Equal(6, sizes.Count);
        Assert.DoesNotContain(released, view => view >= 200);
        for (var frame = 0; frame < 11; frame++)
        {
            sizes.BeginFrame();
            sizes.Get(200, _ => throw new InvalidOperationException("It is still there."));
        }
        Assert.Equal(1, sizes.Count);
        sizes.Clear();
        Assert.Equal(200, released[^1]);
    }
}
