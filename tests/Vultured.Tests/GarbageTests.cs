using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Vultured.Tests;

/// <summary>One of these unloads an assembly to make a table of the whole process small, so they run alone.</summary>
[Collection(ProcessMemoryCollection.Name)]
public class GarbageTests
{
    [Fact]
    public void Nothing_counts_as_nothing_while_another_thread_collects_and_one_small_object_counts()
    {
        using var stop = new CancellationTokenSource();
        var other = new Thread(() => { while (!stop.IsCancellationRequested) GC.Collect(0); });
        other.Start();
        var x = 1.0;
        for (var round = 0; round < 50; round++)
        {
            Assert.Equal(0, Garbage.Of(() =>
            {
                for (var i = 0; i < 20_000; i++) x = Math.Sqrt(x + i);
            }));
            Assert.True(Garbage.Of(() => GC.KeepAlive(new object())) >= 24);
        }
        stop.Cancel();
        other.Join();
        Assert.True(x > 0);
    }

    [Fact]
    public void Casts_count_as_nothing_when_the_runtime_makes_room_for_them()
    {
        object[] arrays = [.. typeof(object).Assembly.GetTypes().Where(type => type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }).Take(1000)
            .Select(type => Array.CreateInstance(type, 0))];
        var runs = 0;
        // An assembly may take more than one collection to go.
        for (var attempt = 0; attempt < 20 && runs < 2; attempt++)
        {
            UnloadAnAssembly();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            runs = 0;
            Assert.Equal(0, Garbage.Of(() =>
            {
                runs++;
                foreach (var array in arrays) _ = array is IEnumerable<object> && array is IList<Exception> && array is IReadOnlyList<IFormattable>;
            }));
        }
        Assert.True(runs > 1, "The table of casts did not grow, so this test shows nothing.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UnloadAnAssembly()
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        _ = context.LoadFromAssemblyPath(typeof(GarbageTests).Assembly.Location).GetType(typeof(GarbageTests).FullName!);
        context.Unload();
    }
}
