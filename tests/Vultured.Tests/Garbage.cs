using System.Reflection;

namespace Vultured.Tests;

/// <summary>Counts the managed bytes that the thread of a test allocates.</summary>
internal static class Garbage
{
    /// <summary>
    /// The table where the runtime keeps the results of casts, one for the whole process. The thread whose cast finds no room in it
    /// allocates one twice as large, of 24 bytes an entry, and a script assembly that unloads makes it start small again.
    /// </summary>
    private static readonly FieldInfo CastTable =
        typeof(object).Assembly.GetType("System.Runtime.CompilerServices.CastHelpers")?.GetField("s_table", BindingFlags.Static | BindingFlags.NonPublic)
        ?? throw new MissingFieldException("This runtime keeps its table of casts elsewhere. Find it, or a table that grows counts as garbage of a test.");

    /// <summary>
    /// The bytes that <paramref name="action"/> allocates on this thread. It runs again only when it allocated while the
    /// runtime replaced its table of casts, which may be all that was counted.
    /// </summary>
    public static long Of(Action action)
    {
        while (true)
        {
            var table = CastTable.GetValue(null);
            // A thread allocates out of a block of up to 8 KB, and a collection that another test starts takes what is left of it,
            // which the runtime then counts as allocated by this thread. Collecting first leaves no block to take.
            GC.Collect(0);
            var before = GC.GetAllocatedBytesForCurrentThread();
            action();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated == 0 || ReferenceEquals(table, CastTable.GetValue(null))) return allocated;
        }
    }
}
