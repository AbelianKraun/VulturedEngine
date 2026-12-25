using System.Numerics;

namespace Vultured;

/// <summary>The outline of a Water component's surface, placed by the node transform.</summary>
public enum WaterShape
{
    /// <summary>Follows the camera out to the horizon. <see cref="WaterSettings.Size"/> is the square around the node where ripples run.</summary>
    Infinite,
    /// <summary>A rectangle of <see cref="WaterSettings.Size"/> on the node's local XZ plane.</summary>
    Rectangle,
    /// <summary>An ellipse inscribed in <see cref="WaterSettings.Size"/>; equal sides make a circle.</summary>
    Circle,
    /// <summary>The mesh of the node's Mesh Renderer, drawn as water instead of with its material.</summary>
    Mesh,
}

/// <summary>How a Water component's surface moves.</summary>
public enum WaterWaves
{
    /// <summary>Open-sea waves from <see cref="WaterSettings.Preset"/> and the wind.</summary>
    Ocean,
    /// <summary>A current: the flow map scrolls the normal map, as in a river.</summary>
    Flow,
    /// <summary>Calm water, as in a pool or a puddle. Only ripples move it.</summary>
    Still,
}

/// <summary>Displacement and shading models for <see cref="WaterWaves.Ocean"/> water.</summary>
public enum WaterPreset { Gerstner, Realistic, Stylized }

/// <summary>
/// The Water component: one surface for oceans, rivers, pools and puddles. The node's world Y is the water level, so
/// moving the node up fills a pool; its rotation and scale place the rectangle, circle or mesh.
/// </summary>
public sealed record WaterSettings
{
    public const float DefaultWindSpeed = 14;
    public const float DefaultWindDirection = 28;

    public WaterShape Shape { get; init; } = WaterShape.Rectangle;

    /// <summary>
    /// Width (local X) and length (local Z) in node units for <see cref="WaterShape.Rectangle"/> and
    /// <see cref="WaterShape.Circle"/>; for <see cref="WaterShape.Infinite"/>, the side of the ripple area around the node.
    /// </summary>
    public Vector2 Size { get; init; } = new(4, 4);

    public WaterWaves Waves { get; init; } = WaterWaves.Still;

    /// <summary>Ocean model, for <see cref="WaterWaves.Ocean"/>.</summary>
    public WaterPreset Preset { get; init; }

    /// <summary>Wind for the realistic ocean, 0–35 m/s.</summary>
    public float WindSpeed { get; init; } = DefaultWindSpeed;

    /// <summary>Wind direction for the realistic ocean, in degrees from +X towards +Z.</summary>
    public float WindDirectionDegrees { get; init; } = DefaultWindDirection;

    /// <summary>
    /// Takes the realistic ocean's wind from the scene's global wind, <see cref="Scene.Wind"/>, in steps of 0.5 m/s and 5°,
    /// in place of <see cref="WindSpeed"/> and <see cref="WindDirectionDegrees"/>. The waves restart at each step.
    /// </summary>
    public bool FollowWind { get; init; }

    /// <summary>Linear RG flow texture over the surface UVs (0.5 is still), for <see cref="WaterWaves.Flow"/>.</summary>
    public string? FlowMap { get; init; }

    /// <summary>
    /// Water without a <see cref="FlowMap"/> flows along the V of the surface's UVs: down a river whose mesh is a Spline path.
    /// It shows ripples of its own when it has no <see cref="NormalMap"/>, and <see cref="CurrentSpeed"/> carries what floats
    /// the same way instead of in one direction. For <see cref="WaterWaves.Flow"/> with <see cref="WaterShape.Mesh"/>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FlowAlong { get; init; }

    internal bool FlowsAlong => FlowAlong && Waves == WaterWaves.Flow && Shape == WaterShape.Mesh;

    /// <summary>Repeating linear normal map for flowing and still water. None leaves the surface flat.</summary>
    public string? NormalMap { get; init; }

    /// <summary>Flow cycles per second.</summary>
    public float FlowRate { get; init; } = 0.8f;

    /// <summary>Largest UV shift of the normal map in one flow cycle.</summary>
    public float FlowDistance { get; init; } = 0.42f;

    /// <summary>Normal-map repeats per surface UV unit.</summary>
    public float NormalTiling { get; init; } = 8;

    /// <summary>Linear colour seen through deep water: the tint of a pool or puddle.</summary>
    public Vector3 DeepColor { get; init; } = new(0.018f, 0.13f, 0.17f);

    /// <summary>Per-channel Beer–Lambert extinction per metre. Higher values make shallow water look deeper and murkier.</summary>
    public Vector3 Absorption { get; init; } = new(0.46f, 0.15f, 0.075f);

    /// <summary>Scene rain drops ripples on flowing and still water where nothing above shelters it.</summary>
    public bool RainRipples { get; init; } = true;

    /// <summary>
    /// Depth in metres over which flowing and still water thins out into the ground beneath it, measured from the scene
    /// depth, so the edge follows the level. 0 keeps a sharp waterline.
    /// </summary>
    public float ShoreBlend { get; init; }

    /// <summary>
    /// Height in metres above the level up to which the ground around a rectangle, circle or mesh of flowing or still
    /// water is soaked: darker and glossier, fading out upwards. 0 leaves the ground as it is.
    /// </summary>
    public float WetShore { get; init; }

    /// <summary>
    /// Flowing and still water mirror the scene with screen-space rays when the scene's screen-space reflections are on,
    /// and the sky where the rays leave the screen. Off, they reflect only the sky.
    /// </summary>
    public bool ScreenReflections { get; init; }

    /// <summary>Microsurface roughness of flowing and still water, 0.02–1: low values mirror, high values blur the reflection.</summary>
    public float Roughness { get; init; } = 0.16f;

    /// <summary>
    /// Dynamic bodies float on the surface, waves included, and are slowed and carried by the water. Off, they fall
    /// through it. Bodies float as deep as their mass over their volume says, or their
    /// <see cref="BodySettings.BuoyancyDensity"/>. The browser simulates no dynamic bodies.
    /// </summary>
    public bool Buoyancy { get; init; } = true;

    /// <summary>Kilograms per cubic metre: 1000 for fresh water, 1025 for the sea. Denser water lifts bodies higher.</summary>
    public float Density { get; init; } = 1000;

    /// <summary>Share of the speed relative to the current that a floating body loses per second, whatever it weighs.</summary>
    public float LinearDrag { get; init; } = 1;

    /// <summary>Share of its spin that a floating body loses per second.</summary>
    public float AngularDrag { get; init; } = 1;

    /// <summary>Speed in m/s at which the water carries what floats in it, whatever its waves look like.</summary>
    public float CurrentSpeed { get; init; }

    /// <summary>Where the current goes, in degrees from the node's local +X towards its +Z.</summary>
    public float CurrentDirectionDegrees { get; init; }

    /// <summary>What a camera sees and hears under this water, and the light patterns the surface throws.</summary>
    public UnderwaterSettings Underwater { get; init; } = new();

    public void Validate()
    {
        if (!Enum.IsDefined(Shape) || !Enum.IsDefined(Waves) || !Enum.IsDefined(Preset))
            throw new ArgumentException("Choose a valid water shape, wave model and ocean preset.");
        if (!float.IsFinite(Size.X) || !float.IsFinite(Size.Y) || Size.X < 0.01f || Size.Y < 0.01f || Size.X > 100_000 || Size.Y > 100_000)
            throw new ArgumentException("Water size must be between 0.01 and 100000 on each side.");
        if (!float.IsFinite(WindSpeed) || WindSpeed is < 0 or > 35 || !float.IsFinite(WindDirectionDegrees))
            throw new ArgumentException("Wind speed must be 0–35 m/s and the direction finite.");
        if (!float.IsFinite(FlowRate) || FlowRate < 0 || !float.IsFinite(FlowDistance) || FlowDistance < 0 ||
            !float.IsFinite(NormalTiling) || NormalTiling <= 0)
            throw new ArgumentException("Flow rate and distance must be finite and nonnegative, and tiling positive.");
        if (!float.IsFinite(DeepColor.LengthSquared()) || !float.IsFinite(Absorption.LengthSquared()) ||
            Vector3.Min(DeepColor, Vector3.Zero) != Vector3.Zero || Vector3.Min(Absorption, Vector3.Zero) != Vector3.Zero)
            throw new ArgumentException("Water colour and absorption must be finite and nonnegative.");
        if (!float.IsFinite(ShoreBlend) || ShoreBlend is < 0 or > 10 || !float.IsFinite(WetShore) || WetShore is < 0 or > 10)
            throw new ArgumentException("Shore blend and wet shore must be 0–10 metres.");
        if (!float.IsFinite(Roughness) || Roughness is < 0.02f or > 1)
            throw new ArgumentException("Water roughness must be 0.02–1.");
        if (!float.IsFinite(Density) || Density <= 0 || !float.IsFinite(LinearDrag) || LinearDrag < 0 || !float.IsFinite(AngularDrag) || AngularDrag < 0)
            throw new ArgumentException("Water density must be positive and its drag not negative.");
        if (!float.IsFinite(CurrentSpeed) || !float.IsFinite(CurrentDirectionDegrees))
            throw new ArgumentException("The current's speed and direction must be finite.");
        if (Underwater is null) throw new ArgumentException("Water needs underwater settings.");
        Underwater.Validate();
    }
}

/// <summary>
/// Drops a ripple every <see cref="Interval"/> seconds at the node's position, on the water named by
/// <see cref="WaterNode"/> or, when that is null, on the water under the node.
/// </summary>
public sealed record RippleSettings
{
    public string? WaterNode { get; init; }
    public float Interval { get; init; } = 1;
    public float Radius { get; init; } = 0.5f;
    public float Strength { get; init; } = 2;

    public void Validate()
    {
        if (!float.IsFinite(Interval) || Interval < 0.05f || !float.IsFinite(Radius) || Radius <= 0 || !float.IsFinite(Strength))
            throw new ArgumentException("A ripple requires a finite strength, positive radius, and an interval of at least 0.05 seconds.");
    }
}
