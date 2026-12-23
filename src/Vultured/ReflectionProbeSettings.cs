using System.Numerics;

namespace Vultured;

/// <summary>When a Reflection probe takes its picture.</summary>
public enum ReflectionProbeMode
{
    /// <summary>Once: the picture baked with the scene, or one captured when the scene loads without it.</summary>
    Baked,
    /// <summary>Again and again, at <see cref="ReflectionProbeSettings.UpdateRate"/>. The browser keeps the baked picture.</summary>
    Realtime,
}

/// <summary>Where a Reflection probe replaces the sky in reflections.</summary>
public enum ReflectionProbeShape
{
    /// <summary>A box of <see cref="ReflectionProbeSettings.Size"/>.</summary>
    Box,
    /// <summary>A sphere of <see cref="ReflectionProbeSettings.Radius"/>.</summary>
    Sphere,
}

/// <summary>
/// The Reflection probe component: a picture of the surroundings, taken from the node in all directions, that surfaces
/// inside its volume reflect in place of the sky. Two probes at most blend at a point, by <see cref="Priority"/> and then
/// the smaller volume first; the sky fills what they leave. Hide the node to switch the probe off.
/// </summary>
public sealed record ReflectionProbeSettings
{
    public const int MinResolution = 16, MaxResolution = 512;

    public ReflectionProbeMode Mode { get; init; }
    public ReflectionProbeShape Shape { get; init; }

    /// <summary>Edge lengths of the box in node units.</summary>
    public Vector3 Size { get; init; } = new(10);

    /// <summary>Radius of the sphere in node units.</summary>
    public float Radius { get; init; } = 5;

    /// <summary>Centre of the box or sphere from the node, in node units. The picture is always taken at the node.</summary>
    public Vector3 Offset { get; init; }

    /// <summary>Metres outside the volume over which the probe fades out. 0 stops at its surface.</summary>
    public float BlendDistance { get; init; } = 1;

    /// <summary>
    /// Whether reflections meet the walls of a box instead of an infinitely far picture. Fit the box to the room, and
    /// they stay in place as the camera moves.
    /// </summary>
    public bool BoxProjection { get; init; } = true;

    /// <summary>Edge lengths of the box the picture is projected on, in node units. Zero uses the influence volume.</summary>
    public Vector3 ProjectionSize { get; init; }

    /// <summary>Centre of the projection box from the node, in node units, while <see cref="ProjectionSize"/> is set.</summary>
    public Vector3 ProjectionOffset { get; init; }

    /// <summary>The highest priority counts first where volumes overlap; of equal ones, the smaller volume.</summary>
    public int Priority { get; init; }

    /// <summary>Brightness of the reflected picture.</summary>
    public float Intensity { get; init; } = 1;

    /// <summary>The node layers in the picture. The sky and the lights are always in it.</summary>
    public uint LayerMask { get; init; } = uint.MaxValue;

    /// <summary>Pixels along each of the picture's six faces: a power of two from 16 to 512.</summary>
    public int Resolution { get; init; } = 128;

    /// <summary>
    /// Pictures per second in <see cref="ReflectionProbeMode.Realtime"/>; 0 takes the next as soon as
    /// <see cref="SceneRendering.ReflectionProbeFaceBudget"/> allows.
    /// </summary>
    public float UpdateRate { get; init; }

    /// <summary>Metres from the node where the picture begins and ends.</summary>
    public float NearDistance { get; init; } = 0.05f;
    public float FarDistance { get; init; } = 500;

    public void Validate()
    {
        if (!Enum.IsDefined(Mode)) throw new ArgumentException("Choose a valid reflection probe mode.");
        if (!Enum.IsDefined(Shape)) throw new ArgumentException("Choose a valid reflection probe shape.");
        if (!float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0)
            throw new ArgumentException("The reflection probe box needs a positive size on every axis.");
        if (!float.IsFinite(Radius) || Radius <= 0) throw new ArgumentException("The reflection probe radius must be positive.");
        if (!float.IsFinite(Offset.LengthSquared()) || !float.IsFinite(ProjectionOffset.LengthSquared()))
            throw new ArgumentException("The reflection probe offsets must be finite.");
        if (ProjectionSize != Vector3.Zero && (!float.IsFinite(ProjectionSize.LengthSquared())
                || ProjectionSize.X <= 0 || ProjectionSize.Y <= 0 || ProjectionSize.Z <= 0))
            throw new ArgumentException("The projection box needs a positive size on every axis, or zero to use the influence volume.");
        if (!float.IsFinite(BlendDistance) || BlendDistance < 0) throw new ArgumentException("blendDistance must be 0 or more.");
        if (!float.IsFinite(Intensity) || Intensity < 0) throw new ArgumentException("intensity must be 0 or more.");
        if (!float.IsFinite(UpdateRate) || UpdateRate < 0) throw new ArgumentException("updateRate must be 0 or more.");
        if (Resolution is < MinResolution or > MaxResolution || !BitOperations.IsPow2(Resolution))
            throw new ArgumentException($"resolution must be a power of two from {MinResolution} to {MaxResolution}.");
        if (!(NearDistance >= 0.001f) || !(FarDistance > NearDistance) || !float.IsFinite(FarDistance))
            throw new ArgumentException("nearDistance must be at least 0.001 and farDistance beyond it.");
    }

    /// <summary>Whether <paramref name="other"/> takes a different picture from the same place.</summary>
    internal bool PicturesDiffer(ReflectionProbeSettings other) =>
        (Resolution, LayerMask, NearDistance, FarDistance) != (other.Resolution, other.LayerMask, other.NearDistance, other.FarDistance);
}
