namespace Vultured.Physics;

/// <summary>
/// Turns variable frame times into a whole number of fixed simulation steps. The time left over after the
/// steps is <see cref="Alpha"/>, how far the next step has progressed, for interpolating poses.
/// </summary>
public sealed class FixedTimestep
{
    // A frame time that is an exact multiple of the step must not lose a step to float rounding (about 1e-9 s).
    private const double Epsilon = 1e-6;

    private double _accumulator;

    public FixedTimestep(float stepSeconds = 1f / 60f, int maxStepsPerFrame = 8)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(stepSeconds, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxStepsPerFrame, 1);
        StepSeconds = stepSeconds;
        MaxStepsPerFrame = maxStepsPerFrame;
    }

    public float StepSeconds { get; }

    /// <summary>Steps allowed for one frame; the time beyond that is dropped so a long stall cannot snowball.</summary>
    public int MaxStepsPerFrame { get; }

    /// <summary>Fraction of a step (0 up to but excluding 1) accumulated since the last step.</summary>
    public float Alpha => (float)(_accumulator / StepSeconds);

    /// <summary>Adds the frame time and returns how many fixed steps to run for it.</summary>
    public int Advance(float frameSeconds)
    {
        if (!(frameSeconds > 0f)) return 0;
        _accumulator += frameSeconds;
        var steps = (int)Math.Floor((_accumulator + Epsilon) / StepSeconds);
        if (steps > MaxStepsPerFrame)
        {
            _accumulator = 0;
            steps = MaxStepsPerFrame;
        }
        else
        {
            _accumulator = Math.Max(0, _accumulator - steps * (double)StepSeconds);
        }
        return steps;
    }

    public void Reset() => _accumulator = 0;
}
