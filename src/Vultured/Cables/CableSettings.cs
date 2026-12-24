using System.Numerics;

namespace Vultured;

/// <summary>How a Cable gets its shape.</summary>
public enum CableMode
{
    /// <summary>A chain that swings, collides and pulls the bodies at its ends.</summary>
    Simulated,
    /// <summary>
    /// The curve a cable of its length rests in. It follows its ends, collides with nothing, pulls nothing and costs no
    /// simulation: for wires and garlands.
    /// </summary>
    Static,
}

/// <summary>One end of a Cable.</summary>
public enum CableEnd { Start, End }

/// <summary>
/// The Cable component: a rope, wire or chain between two anchors. An anchor is a point of a node, which its body feels when
/// it has a dynamic one, or a point beside the cable's own node; a free end hangs. The node's Mesh Renderer draws the cable
/// as a tube with its material; without one the cable works and is not seen. Scripts reach it with <c>App.GetCable(node)</c>.
/// </summary>
public sealed record CableSettings
{
    public const int MaxSegments = 128;

    public CableMode Mode { get; init; }

    /// <summary>ID of the node that holds the start; null is the cable's own node. An end whose node is gone hangs free.</summary>
    public string? StartNode { get; init; }

    /// <summary>Where the start is, in the axes of the node that holds it.</summary>
    public Vector3 StartOffset { get; init; }

    /// <summary>Nothing holds the start.</summary>
    public bool StartFree { get; init; }

    /// <summary>ID of the node that holds the end; null holds it at <see cref="EndOffset"/> from the cable's own node.</summary>
    public string? EndNode { get; init; }

    /// <summary>Where the end is, in the axes of the cable's own node, when <see cref="EndNode"/> is null.</summary>
    public Vector3 EndOffset { get; init; } = new(3, 0, 0);

    /// <summary>Where the end is, in the axes of <see cref="EndNode"/>.</summary>
    public Vector3 EndNodeOffset { get; init; }

    /// <summary>Nothing holds the end.</summary>
    public bool EndFree { get; init; }

    /// <summary>Length without load in metres. 0 takes the distance between the ends and <see cref="Slack"/>.</summary>
    public float Length { get; init; }

    /// <summary>Share of the distance between the ends that a cable of <see cref="Length"/> 0 is longer than it.</summary>
    public float Slack { get; init; } = 0.1f;

    /// <summary>Links of the chain. Its joints collide, so a link should not be longer than what the cable lies on.</summary>
    public int Segments { get; init; } = 16;

    public float Radius { get; init; } = 0.03f;

    /// <summary>Kilograms per metre.</summary>
    public float MassPerMeter { get; init; } = 0.5f;

    /// <summary>
    /// Newtons that would stretch the cable to double its length. The default is a rope that hardly gives under a tonne; a few
    /// hundred is a rubber band.
    /// </summary>
    public float Stiffness { get; init; } = 200_000;

    /// <summary>How much the cable straightens itself: 0 is a rope, 1 a thick hose.</summary>
    public float BendStiffness { get; init; }

    /// <summary>Share of its speed the cable loses per second.</summary>
    public float Damping { get; init; } = 0.3f;

    /// <summary>
    /// Keeps the joints out of colliders. The bodies that hold the cable do not count, and one-way platforms and other cables
    /// neither.
    /// </summary>
    public bool Collide { get; init; } = true;

    /// <summary>Physics layers the cable collides with.</summary>
    public uint LayerMask { get; init; } = uint.MaxValue;

    public float Friction { get; init; } = 0.5f;

    /// <summary>Pull in newtons that breaks the cable where it is strongest. 0 never breaks.</summary>
    public float BreakTension { get; init; }

    /// <summary>Wind in m/s on this cable alone, along the world's axes. It adds to the scene's.</summary>
    public Vector3 Wind { get; init; }

    /// <summary>Share of the speed of the scene's wind that reaches the cable.</summary>
    public float WindInfluence { get; init; } = 1;

    /// <summary>Whether the scene's global wind blows the cable too, or only its Wind zones.</summary>
    public bool GlobalWind { get; init; }

    /// <summary>
    /// Simulates in the 2D physics world: the cable stays at its node's depth, collides with 2D colliders and pulls Rigid body
    /// 2D nodes.
    /// </summary>
    public bool In2D { get; init; }

    /// <summary>Sides of the tube.</summary>
    public int Sides { get; init; } = 8;

    /// <summary>Rings of the tube per link; more round the bends off.</summary>
    public int Smoothness { get; init; } = 2;

    /// <summary>Metres of cable one repeat of the material's textures covers. U goes once around.</summary>
    public float MetersPerV { get; init; } = 0.25f;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentException("Choose a valid cable mode.");
        if (!Finite(StartOffset) || !Finite(EndOffset) || !Finite(EndNodeOffset)) throw new ArgumentException("The cable's ends must be finite.");
        if (!(Length is >= 0 and <= 10_000) || !(Slack is >= 0 and <= 100)) throw new ArgumentException("The cable's length and slack must be finite and not negative.");
        if (Segments is < 1 or > MaxSegments) throw new ArgumentException($"A cable has 1 to {MaxSegments} segments.");
        if (!(Radius is > 0 and <= 100)) throw new ArgumentException("The cable's radius must be positive.");
        if (!(MassPerMeter is > 0 and <= 1e6f)) throw new ArgumentException("The cable's mass per metre must be positive.");
        if (!(Stiffness > 0) || !float.IsFinite(Stiffness)) throw new ArgumentException("The cable's stiffness must be positive.");
        if (!(BendStiffness is >= 0 and <= 1)) throw new ArgumentException("The cable's bend stiffness must be from 0 to 1.");
        if (!(Damping is >= 0 and <= 1000) || !(Friction is >= 0 and <= 1000)) throw new ArgumentException("The cable's damping and friction must be finite and not negative.");
        if (!(BreakTension >= 0) || !float.IsFinite(BreakTension)) throw new ArgumentException("The tension that breaks the cable must be finite and not negative.");
        if (!Finite(Wind) || !(WindInfluence is >= 0 and <= 100)) throw new ArgumentException("The cable's wind must be finite and its influence not negative.");
        if (Sides is < 3 or > 32) throw new ArgumentException("The cable's tube has 3 to 32 sides.");
        if (Smoothness is < 1 or > 8) throw new ArgumentException("The cable's tube has 1 to 8 rings per segment.");
        if (!(MetersPerV > 0) || !float.IsFinite(MetersPerV)) throw new ArgumentException("The metres per texture repeat must be positive.");
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.LengthSquared());
}
