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

    /// <param name="session">Takes the length of the frame and gives the one a recorded or replayed session has. Null when a replay is over, which pauses the game.</param>
    public bool Advance(float delta, Func<double, double?>? session = null)
    {
        if (!Running) return false;
        var gameStep = _gameStep;
        double seconds = _step ? StepSeconds : delta;
        (_step, _gameStep) = (false, null);
        if (session is null)
        {
            if (gameStep is { } gameSeconds) Time.AdvanceGame(gameSeconds);
            else Time.Advance(seconds);
            return true;
        }
        // A session knows only real time, in whole microseconds: one more than needed takes the fixed step.
        if (gameStep is { } step && Time.Scale > 0) seconds = step / (double)Time.Scale + 1e-6;
        if (session(seconds) is not { } recorded)
        {
            Paused = true;
            return false;
        }
        Time.Advance(recorded);
        return true;
    }
}
