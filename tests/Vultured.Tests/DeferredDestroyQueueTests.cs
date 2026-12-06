using Vultured;

namespace Vultured.Tests;

public class DeferredDestroyQueueTests
{
    [Fact]
    public void Action_RunsOnlyAfterLatencyFramesHaveBegun()
    {
        var queue = new DeferredDestroyQueue(2);
        var ran = 0;
        queue.Defer(() => ran++);

        queue.Advance();
        Assert.Equal(0, ran);
        queue.Advance();
        Assert.Equal(1, ran);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void Action_QueuedLater_WaitsItsOwnLatency()
    {
        var queue = new DeferredDestroyQueue(2);
        var order = new List<string>();
        queue.Defer(() => order.Add("a"));
        queue.Advance();
        queue.Defer(() => order.Add("b"));
        queue.Advance();
        Assert.Equal(["a"], order);
        queue.Advance();
        Assert.Equal(["a", "b"], order);
    }

    [Fact]
    public void Flush_RunsEverythingInOrder()
    {
        var queue = new DeferredDestroyQueue(3);
        var order = new List<int>();
        for (var i = 0; i < 3; i++) { var n = i; queue.Defer(() => order.Add(n)); }

        queue.Flush();

        Assert.Equal([0, 1, 2], order);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void Flush_AlsoRunsWhatTheActionsDeferInTurn()
    {
        var queue = new DeferredDestroyQueue(3);
        var ran = false;
        queue.Defer(() => queue.Defer(() => ran = true));

        queue.Flush();

        Assert.True(ran);
        Assert.Equal(0, queue.PendingCount);
    }

    [Fact]
    public void FailingAction_DoesNotStopTheOthers()
    {
        var previous = Log.Sink;
        Log.Sink = (_, _) => { };
        try
        {
            var queue = new DeferredDestroyQueue(1);
            var ran = false;
            queue.Defer(() => throw new InvalidOperationException());
            queue.Defer(() => ran = true);
            queue.Advance();
            Assert.True(ran);
        }
        finally { Log.Sink = previous; }
    }
}
