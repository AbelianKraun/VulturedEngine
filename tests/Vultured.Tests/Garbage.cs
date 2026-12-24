namespace Vultured.Tests;

/// <summary>Counts the managed bytes that the thread of a test allocates.</summary>
internal static class Garbage
{
    /// <summary>
    /// Where to count from. A thread allocates out of a block of up to 8 KB, and a collection that another test starts takes
    /// what is left of it, which the runtime then counts as allocated by this thread. Collecting first leaves no block to take,
    /// so code that allocates nothing counts as nothing whatever runs beside it.
    /// </summary>
    public static long Mark()
    {
        GC.Collect(0);
        return GC.GetAllocatedBytesForCurrentThread();
    }

    public static long Since(long mark) => GC.GetAllocatedBytesForCurrentThread() - mark;
}
