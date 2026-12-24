namespace Vultured;

/// <summary>
/// How soft a ground is: how deep feet, wheels and bodies sink into it and how long their marks last. A
/// <see cref="SurfaceType"/> has one in <see cref="SurfaceType.Marks"/>, and fallen snow the one in
/// <see cref="GroundMarkSettings.Snow"/>. A surface without one, such as rock, takes no marks.
/// </summary>
public sealed record SurfaceMarks
{
    /// <summary>The deepest <see cref="Depth"/> can be.</summary>
    public const float MaxDepth = 1;

    /// <summary>Deep, with high rims, and slow to fill unless it snows.</summary>
    public static SurfaceMarks Snow { get; } = new() { Depth = 0.14f, Rim = 0.3f, Darkening = 0.35f, Fill = 0.002f };
    /// <summary>Half as deep as snow, dark and lasting.</summary>
    public static SurfaceMarks Mud { get; } = new() { Depth = 0.07f, Rim = 0.35f, Darkening = 0.55f, Fill = 0.001f };
    /// <summary>Shallow, and it trickles back soonest.</summary>
    public static SurfaceMarks Sand { get; } = new() { Depth = 0.035f, Rim = 0.4f, Darkening = 0.25f, Fill = 0.004f };

    /// <summary>Metres something heavy sinks in. The ground is drawn this much higher, so that what presses it down rests on its collider.</summary>
    public float Depth { get; init; } = 0.07f;
    /// <summary>Height of the raised rim as a share of the depth of the mark, 0 to 1.</summary>
    public float Rim { get; init; } = 0.3f;
    /// <summary>How much darker the bottom of the deepest mark is, 0 to 1.</summary>
    public float Darkening { get; init; } = 0.4f;
    /// <summary>Metres of depth that fill back in each minute; 0 keeps marks for good.</summary>
    public float Fill { get; init; } = 0.002f;

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        if (!(Depth is >= 0 and <= MaxDepth)) throw new ArgumentException($"The depth of ground marks goes from 0 to {MaxDepth} m.");
        if (!(Rim is >= 0 and <= 1)) throw new ArgumentException("The rim of ground marks goes from 0 to 1.");
        if (!(Darkening is >= 0 and <= 1)) throw new ArgumentException("The darkening of ground marks goes from 0 to 1.");
        if (!(Fill >= 0) || !float.IsFinite(Fill)) throw new ArgumentException("Ground marks cannot fill in at a negative speed.");
    }
}
