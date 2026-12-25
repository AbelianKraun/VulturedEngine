using Silk.NET.Input;
using Vultured;

/// <summary>F1 prints what the next frame draws: every pass with its time, its draw calls and its triangles.</summary>
internal sealed class FrameBreakdownScript : KeyScript
{
    public override void Update(Time time)
    {
        if (Pressed(Key.F1)) _ = Print();
    }

    private async Task Print()
    {
        var frame = await App.CaptureFrame();
        Log.Info($"Frame breakdown: {frame}");
        // A draw knows its nodes, so a game can find what costs it the most.
        var perNode = from draw in frame.Draws from node in draw.Nodes group draw by node;
        if (perNode.MaxBy(draws => draws.Sum(draw => draw.Triangles / draw.Nodes.Count)) is { } busiest)
            Log.Info($"Frame breakdown: {busiest.Key.Name} has the most triangles, in {busiest.Count()} draws.");
    }
}
