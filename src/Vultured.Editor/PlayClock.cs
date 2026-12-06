namespace Vultured.Editor;

internal sealed class PlayClock(float? fixedStep)
{
    public const float StepSeconds = 1f / 60f;
    public Time Time { get; } = new() { FixedStep = fixedStep };
    public bool Paused { get; private set; }
    private bool _step;

    public void TogglePause()
    {
        Paused = !Paused;
        _step = false;
    }

    public void Step()
    {
        if (Paused) _step = true;
    }

    public void CompleteFrame() => Time.CountFrame();

    public bool Advance(float delta)
    {
        if (Paused && !_step) return false;
        Time.Advance(_step ? StepSeconds : delta);
        _step = false;
        return true;
    }
}
