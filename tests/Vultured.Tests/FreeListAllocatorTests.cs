using Xunit;

namespace Vultured.Tests;

public class FreeListAllocatorTests
{
    [Theory]
    [InlineData(1UL)]
    [InlineData(16UL)]
    [InlineData(256UL)]
    [InlineData(4096UL)]
    public void Allocations_respect_alignment(ulong alignment)
    {
        var allocator = new FreeListAllocator(1 << 20);
        Assert.True(allocator.TryAllocate(3, 1, out _)); // Misaligns the next free offset.
        Assert.True(allocator.TryAllocate(100, alignment, out var offset));
        Assert.Equal(0UL, offset % alignment);
    }

    [Fact]
    public void Allocations_do_not_overlap()
    {
        var allocator = new FreeListAllocator(1 << 16);
        var ranges = new List<(ulong Offset, ulong Size)>();
        for (ulong size = 1; size < 200; size += 7)
        {
            Assert.True(allocator.TryAllocate(size, 16, out var offset));
            ranges.Add((offset, size));
        }
        AssertDisjoint(ranges);
    }

    [Fact]
    public void Freeing_everything_restores_one_full_range()
    {
        var allocator = new FreeListAllocator(4096);
        var live = new List<(ulong Offset, ulong Size)>();
        for (var i = 0; i < 20; i++)
        {
            Assert.True(allocator.TryAllocate(50, 64, out var offset));
            live.Add((offset, 50));
        }
        // Free out of order so merging has to handle both neighbours.
        foreach (var (offset, size) in live.Where((_, i) => i % 2 == 0)) allocator.Free(offset, size);
        foreach (var (offset, size) in live.Where((_, i) => i % 2 == 1)) allocator.Free(offset, size);

        Assert.Equal([(0UL, 4096UL)], allocator.FreeRanges);
        Assert.Equal(4096UL, allocator.FreeBytes);
    }

    [Fact]
    public void Allocation_fails_when_full()
    {
        var allocator = new FreeListAllocator(100);
        Assert.True(allocator.TryAllocate(100, 1, out _));
        Assert.False(allocator.TryAllocate(1, 1, out _));
    }

    [Fact]
    public void Allocation_fails_when_alignment_padding_eats_the_remainder()
    {
        var allocator = new FreeListAllocator(100);
        Assert.True(allocator.TryAllocate(10, 1, out _));
        Assert.False(allocator.TryAllocate(60, 64, out _)); // Aligned start is 64, only 36 bytes left.
    }

    [Fact]
    public void Freed_space_can_be_reused()
    {
        var allocator = new FreeListAllocator(100);
        Assert.True(allocator.TryAllocate(100, 1, out var offset));
        allocator.Free(offset, 100);
        Assert.True(allocator.TryAllocate(100, 1, out _));
    }

    [Fact]
    public void Double_free_is_rejected()
    {
        var allocator = new FreeListAllocator(100);
        Assert.True(allocator.TryAllocate(40, 1, out var offset));
        allocator.Free(offset, 40);
        Assert.Throws<ArgumentException>(() => allocator.Free(offset, 40));
    }

    [Fact]
    public void Random_alloc_free_sequences_stay_consistent()
    {
        const ulong capacity = 1 << 16;
        for (var seed = 0; seed < 20; seed++)
        {
            var random = new Random(seed);
            var allocator = new FreeListAllocator(capacity);
            var live = new List<(ulong Offset, ulong Size, ulong Alignment)>();

            for (var step = 0; step < 2000; step++)
            {
                if (live.Count > 0 && random.Next(3) == 0)
                {
                    var index = random.Next(live.Count);
                    allocator.Free(live[index].Offset, live[index].Size);
                    live.RemoveAt(index);
                }
                else
                {
                    var size = (ulong)random.Next(1, 600);
                    var alignment = 1UL << random.Next(0, 9);
                    if (allocator.TryAllocate(size, alignment, out var offset))
                        live.Add((offset, size, alignment));
                }
                AssertConsistent(allocator, live);
            }

            foreach (var (offset, size, _) in live) allocator.Free(offset, size);
            Assert.Equal([(0UL, capacity)], allocator.FreeRanges);
        }
    }

    private static void AssertConsistent(FreeListAllocator allocator, List<(ulong Offset, ulong Size, ulong Alignment)> live)
    {
        foreach (var (offset, _, alignment) in live) Assert.Equal(0UL, offset % alignment);

        // Live and free ranges together must tile the address space without overlap.
        var all = live.Select(r => (r.Offset, r.Size)).Concat(allocator.FreeRanges).ToList();
        AssertDisjoint(all);

        var freeTotal = allocator.FreeRanges.Sum(r => (long)r.Size);
        var liveTotal = live.Sum(r => (long)r.Size);
        // Alignment padding sits in the free list, so the two always add up to the capacity.
        Assert.Equal((long)allocator.Capacity, freeTotal + liveTotal);
        Assert.Equal((ulong)freeTotal, allocator.FreeBytes);

        var free = allocator.FreeRanges;
        for (var i = 1; i < free.Count; i++)
            Assert.True(free[i - 1].Offset + free[i - 1].Size < free[i].Offset, "free ranges must be merged");
    }

    private static void AssertDisjoint(IEnumerable<(ulong Offset, ulong Size)> ranges)
    {
        var sorted = ranges.OrderBy(r => r.Offset).ToList();
        for (var i = 1; i < sorted.Count; i++)
            Assert.True(sorted[i - 1].Offset + sorted[i - 1].Size <= sorted[i].Offset, "ranges overlap");
    }
}
