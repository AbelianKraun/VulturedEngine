using System.Numerics;
using Vultured.Animation;

namespace Vultured;

/// <summary>Bones that swing: every bone called <see cref="Root"/>, with all the bones below it.</summary>
public sealed record SpringChainSettings
{
    /// <summary>
    /// The first bone that swings, by name. * stands for any text and ? for one letter, and then each topmost bone that
    /// fits starts a chain: "Hair*" takes every strand. Below a chain, the root of another one starts its settings there.
    /// </summary>
    public string Root { get; init; } = "";
    /// <summary>Names or patterns of bones below the root that stay as animated, with what is below them.</summary>
    public string[]? Exclude { get; init; }
    /// <summary>How fast the chain springs back to the animated pose, in swings per second. 0 hangs loose.</summary>
    public float Stiffness { get; init; } = 2.5f;
    /// <summary>How soon the swinging stops: 0 goes on for long, 1 comes back once without passing the pose.</summary>
    public float Damping { get; init; } = 0.3f;
    /// <summary>How hard the air holds the chain, in shares of the speed lost per second. Wind takes hold through it.</summary>
    public float Drag { get; init; } = 1;
    /// <summary>Pull along <see cref="GravityDirection"/> in m/s², on top of the hang the animated pose already has.</summary>
    public float Gravity { get; init; } = 2;
    /// <summary>Where gravity pulls, in the world. The length does not matter.</summary>
    public Vector3 GravityDirection { get; init; } = new(0, -1, 0);
    /// <summary>How much of the node's movement the chain lags behind: 0 travels along with it, 1 feels all of it.</summary>
    public float MoveInertia { get; init; } = 1;
    /// <summary>How much of the node's turning the chain lags behind, as <see cref="MoveInertia"/>.</summary>
    public float TurnInertia { get; init; } = 1;
    /// <summary>The furthest a bone bends from the animated pose relative to the bone above it, in degrees. 180 has no limit.</summary>
    public float MaxAngle { get; init; } = 180;
    /// <summary>How much longer or shorter a bone may get, as a share of its length. 0 keeps the lengths.</summary>
    public float Stretch { get; init; }
    /// <summary>How far the bones keep from the colliders, in metres.</summary>
    public float Radius { get; init; } = 0.02f;
    /// <summary>Length of the last bone in metres, which the model does not tell. 0 takes that of the bone above it.</summary>
    public float EndLength { get; init; }
    /// <summary>Stays out of the component's colliders and above its ground.</summary>
    public bool Collides { get; init; } = true;
    /// <summary>Share of <see cref="Stiffness"/> from the root (time 0) to the last bone (time 1). No keys are 1 everywhere.</summary>
    public Keyframe[]? StiffnessCurve { get; init; }
    /// <summary>Share of <see cref="Damping"/> along the chain, as <see cref="StiffnessCurve"/>.</summary>
    public Keyframe[]? DampingCurve { get; init; }
    /// <summary>Share of <see cref="Drag"/> along the chain, as <see cref="StiffnessCurve"/>.</summary>
    public Keyframe[]? DragCurve { get; init; }
    /// <summary>Share of <see cref="Gravity"/> along the chain, as <see cref="StiffnessCurve"/>.</summary>
    public Keyframe[]? GravityCurve { get; init; }
    /// <summary>Share of <see cref="Radius"/> along the chain, as <see cref="StiffnessCurve"/>.</summary>
    public Keyframe[]? RadiusCurve { get; init; }

    internal IEnumerable<(string Name, Keyframe[]? Keys)> Curves =>
        [("stiffness", StiffnessCurve), ("damping", DampingCurve), ("drag", DragCurve), ("gravity", GravityCurve), ("radius", RadiusCurve)];
}

public enum SpringColliderShape
{
    /// <summary>A ball around the bone.</summary>
    Sphere,
    /// <summary>A rounded bar from the bone to <see cref="SpringColliderSettings.EndBone"/> or <see cref="SpringColliderSettings.EndOffset"/>.</summary>
    Capsule,
}

/// <summary>A volume on a bone that spring chains stay out of. Lengths are metres of the model at scale 1.</summary>
public sealed record SpringColliderSettings
{
    /// <summary>The bone that carries the collider. Empty is the component's own node.</summary>
    public string Bone { get; init; } = "";
    public SpringColliderShape Shape { get; init; }
    public float Radius { get; init; } = 0.1f;
    /// <summary>Centre of the sphere, or start of the capsule, from the bone and along the bone's axes.</summary>
    public Vector3 Offset { get; init; }
    /// <summary>The bone at the other end of the capsule, such as the elbow for an upper arm. Null is <see cref="Bone"/>.</summary>
    public string? EndBone { get; init; }
    /// <summary>End of the capsule, from <see cref="EndBone"/> and along that bone's axes.</summary>
    public Vector3 EndOffset { get; init; }
}

/// <summary>
/// The Spring bones component: chains of bones, such as hair, a tail, straps or a cape, that swing after the animation and
/// its constraints have posed the model. Put it on the node of the Animator, or above it. Without an Animator the chains
/// are nodes below the component. Scripts reach it with <c>App.GetSpringBones(node)</c>.
/// </summary>
public sealed record SpringBonesSettings
{
    /// <summary>How much of the swing shows, from 0, which keeps the animated pose, to 1.</summary>
    public float Weight { get; init; } = 1;
    public SpringChainSettings[]? Chains { get; init; }
    public SpringColliderSettings[]? Colliders { get; init; }
    /// <summary>Keeps the chains above a floor at <see cref="GroundHeight"/>.</summary>
    public bool Ground { get; init; }
    /// <summary>Height of the floor over the component's node, in metres.</summary>
    public float GroundHeight { get; init; }
    /// <summary>Wind on this component alone, in m/s along the world's axes. It adds to the scene's.</summary>
    public Vector3 Wind { get; init; }
    /// <summary>How much of the scene's wind reaches the chains: 1 is all of it.</summary>
    public float WindInfluence { get; init; } = 1;
    /// <summary>Also feels the global wind, and not only the Wind zones the node is in.</summary>
    public bool GlobalWind { get; init; }
    /// <summary>A move of the node longer than this in one frame, in metres, starts the chains over at rest. 0 never does.</summary>
    public float TeleportDistance { get; init; } = 3;

    internal bool IsEmpty => Chains is not { Length: > 0 };

    /// <exception cref="ArgumentException">A setting is missing or out of range.</exception>
    public void Validate()
    {
        Check(Weight is >= 0 and <= 1, "The spring bones weight goes from 0 to 1.");
        Check(float.IsFinite(GroundHeight), "The ground height must be finite.");
        Check(float.IsFinite(Wind.LengthSquared()) && float.IsFinite(WindInfluence), "The wind must be finite.");
        Check(NotNegative(TeleportDistance), "The teleport distance must not be negative.");
        foreach (var chain in Chains ?? [])
        {
            Check(chain is not null, "A spring chain is missing.");
            Check(!string.IsNullOrWhiteSpace(chain!.Root), "Each spring chain needs a root bone.");
            var name = $"Spring chain '{chain.Root}'";
            Check(chain.Stiffness is >= 0 and <= 30, $"{name}: stiffness goes from 0 to 30 swings per second.");
            Check(chain.Damping is >= 0 and <= 10, $"{name}: damping goes from 0 to 10.");
            Check(NotNegative(chain.Drag), $"{name}: drag must not be negative.");
            Check(float.IsFinite(chain.Gravity), $"{name}: gravity must be finite.");
            Check(chain.GravityDirection.LengthSquared() is > 1e-12f and < float.PositiveInfinity, $"{name}: give gravity a direction.");
            Check(chain.MoveInertia is >= 0 and <= 1 && chain.TurnInertia is >= 0 and <= 1, $"{name}: inertia goes from 0 to 1.");
            Check(chain.MaxAngle is >= 0 and <= 180, $"{name}: the angle limit goes from 0 to 180 degrees.");
            Check(chain.Stretch is >= 0 and <= 1, $"{name}: stretch goes from 0 to 1.");
            Check(NotNegative(chain.Radius) && NotNegative(chain.EndLength), $"{name}: lengths must not be negative.");
            foreach (var (curve, keys) in chain.Curves)
                Check(keys is null || keys.All(key => float.IsFinite(key.Value) && key.Time is >= 0 and <= 1),
                    $"{name}: the {curve} curve needs finite values at times from 0, the root, to 1, the last bone.");
        }
        foreach (var collider in Colliders ?? [])
        {
            Check(collider is not null && Enum.IsDefined(collider.Shape), "Choose a valid spring collider shape.");
            Check(collider!.Radius > 0 && float.IsFinite(collider.Radius), "A spring collider needs a positive radius.");
            Check(float.IsFinite(collider.Offset.LengthSquared()) && float.IsFinite(collider.EndOffset.LengthSquared()), "Spring collider offsets must be finite.");
        }

        static bool NotNegative(float value) => value >= 0 && float.IsFinite(value);

        static void Check(bool valid, string problem)
        {
            if (!valid) throw new ArgumentException(problem);
        }
    }
}
