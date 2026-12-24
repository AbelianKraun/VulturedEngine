namespace Vultured.Tests;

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
            var mark = Garbage.Mark();
            for (var i = 0; i < 20_000; i++) x = Math.Sqrt(x + i);
            Assert.Equal(0, Garbage.Since(mark));
            mark = Garbage.Mark();
            GC.KeepAlive(new object());
            Assert.True(Garbage.Since(mark) >= 24);
        }
        stop.Cancel();
        other.Join();
        Assert.True(x > 0);
    }
}
