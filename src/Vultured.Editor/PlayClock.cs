namespace Vultured.Editor;

internal sealed class PlayClock(float? fixedStep)
{
    public const float StepSeconds = 1f / 60f;
    public Time Time { get; } = new() { FixedStep = fixedStep };
    public bool Paused { get; private set; }
    /// <summary>Whether <see cref="Advance"/> moves the game on next.</summary>
    public bool Running => !Paused || _step;
    private bool _step;
    private float? _gameStep;

    public void TogglePause()
    {
        Paused = !Paused;
        (_step, _gameStep) = (false, null);
    }

    public void Step()
    {
        if (Paused) (_step, _gameStep) = (true, null);
    }

    /// <summary>
    /// Runs one frame that lasts <paramref name="gameSeconds"/> whatever the time scale. With the time left until the next
    /// fixed step, physics and FixedUpdate run once.
    /// </summary>
    public void Step(float gameSeconds)
    {
        if (Paused) (_step, _gameStep) = (true, gameSeconds);
    }

    public void CompleteFrame() => Time.CountFrame();

    public bool Advance(float delta)
    {
        if (!Running) return false;
        if (_gameStep is { } gameSeconds) Time.AdvanceGame(gameSeconds);
        else Time.Advance(_step ? StepSeconds : delta);
        (_step, _gameStep) = (false, null);
        return true;
    }
}
