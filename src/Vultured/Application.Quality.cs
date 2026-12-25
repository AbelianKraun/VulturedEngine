namespace Vultured;

public abstract partial class Application
{
    /// <summary>Frames that say nothing about the picture's cost, so the automatic quality leaves them out: a scene is loading.</summary>
    internal virtual bool HoldsQuality => false;

    /// <summary>Gives the automatic quality the time of the last frame. A run that must repeat keeps its quality.</summary>
    private void AdvanceQuality(double seconds)
    {
        if (_options.Deterministic || Session.Tape is not null) return;
        PlayerOptions.Graphics.Advance(new((float)seconds, 0, Renderer.Timings.LastGpuFrame / 1000), HoldsQuality);
    }
}
