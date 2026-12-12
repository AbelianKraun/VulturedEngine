using System.Numerics;

namespace Vultured;

/// <summary>The liquid a Fluid component holds when it is added, before anything flows.</summary>
public enum FluidFill
{
    /// <summary>Starts empty; liquid comes from emission or from a script.</summary>
    None,
    /// <summary>Starts with <see cref="FluidSettings.Size"/> of liquid at rest, centred on the node.</summary>
    Box,
}

/// <summary>
/// The Fluid component: a body of liquid simulated as particles (Position Based Fluids). Particles live in world space,
/// so moving the node moves the emitter and the kill box, not the liquid already poured. Its runtime half is
/// <see cref="FluidVolume"/>, from <c>App.GetFluid(node)</c>; scene-wide stepping settings are <see cref="Scene.Fluids"/>.
/// </summary>
public sealed record FluidSettings
{
    /// <summary>The liquid present at start.</summary>
    public FluidFill Fill { get; init; } = FluidFill.Box;

    /// <summary>The box of liquid for <see cref="FluidFill.Box"/>, in node units, centred on the node.</summary>
    public Vector3 Size { get; init; } = Vector3.One;

    /// <summary>Particles per second poured from the node along its local −Z, as lights shine. 0 pours nothing.</summary>
    public float EmissionRate { get; init; }

    /// <summary>Radius in metres of the disc the stream leaves from.</summary>
    public float EmissionRadius { get; init; } = 0.1f;

    /// <summary>Speed in m/s at which poured particles leave the node.</summary>
    public float EmissionSpeed { get; init; } = 2;

    /// <summary>Most particles this volume holds; emission stops at the cap. <see cref="FluidSceneSettings.MaxParticles"/> caps the scene.</summary>
    public int MaxParticles { get; init; } = 8192;

    /// <summary>Particle radius in metres. Particles rest twice this apart, so it sets the resolution and the cost.</summary>
    public float ParticleRadius { get; init; } = 0.05f;

    /// <summary>Seconds a particle lives. 0 keeps it until it leaves <see cref="Bounds"/>.</summary>
    public float Lifetime { get; init; }

    /// <summary>Half-extents in node units of the box around the node outside which particles are removed.</summary>
    public Vector3 Bounds { get; init; } = new(10);

    /// <summary>XSPH viscosity, 0–1: how much each particle takes on its neighbours' velocity per step. Honey is high, water low.</summary>
    public float Viscosity { get; init; } = 0.01f;

    /// <summary>Strength of the artificial pressure term, 0–1: pulls the surface together and keeps particles from clumping.</summary>
    public float SurfaceTension { get; init; } = 0.1f;

    /// <summary>Vorticity confinement, 0 and up: puts back the swirl that damping takes out. 0 is off.</summary>
    public float Vorticity { get; init; }

    /// <summary>Scale of <see cref="FluidSceneSettings.Gravity"/> on this liquid.</summary>
    public float GravityScale { get; init; } = 1;

    /// <summary>Scale of the push the liquid gives dynamic rigid bodies, 0 and up: 1 is physical, 0 leaves bodies alone.</summary>
    public float Buoyancy { get; init; } = 1;

    /// <summary>Physics layers (one bit per <see cref="BodySettings.Layer"/>) whose bodies the liquid collides with.</summary>
    public uint CollisionLayers { get; init; } = uint.MaxValue;

    /// <summary>Linear tint the liquid absorbs towards with depth.</summary>
    public Vector3 Color { get; init; } = new(0.2f, 0.55f, 0.75f);

    /// <summary>Beer–Lambert extinction per metre of liquid; higher values make thin liquid look thick.</summary>
    public float Absorption { get; init; } = 1.5f;

    /// <summary>Index of refraction of the liquid, 1–3; water is 1.33.</summary>
    public float RefractionIndex { get; init; } = 1.33f;

    /// <summary>Microsurface roughness of the liquid surface, 0–1.</summary>
    public float Roughness { get; init; } = 0.05f;

    /// <summary>How much white foam fast, thin liquid shows, 0–1.</summary>
    public float Foam { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Fill)) throw new ArgumentException("Choose a valid fluid fill.");
        if (!Finite(Size) || Size.X < 0 || Size.Y < 0 || Size.Z < 0 || Size.X * Size.Y * Size.Z > 1_000)
            throw new ArgumentException("Fluid size must be nonnegative and at most 1000 cubic units.");
        if (!float.IsFinite(EmissionRate) || EmissionRate is < 0 or > 100_000 || !float.IsFinite(EmissionRadius) || EmissionRadius is < 0 or > 10
            || !float.IsFinite(EmissionSpeed) || EmissionSpeed is < 0 or > 100)
            throw new ArgumentException("Fluid emission needs a rate of 0–100000 per second, a radius of 0–10 m and a speed of 0–100 m/s.");
        if (MaxParticles is < 1 or > FluidVolume.ParticleLimit)
            throw new ArgumentException($"A fluid holds 1–{FluidVolume.ParticleLimit} particles.");
        if (!float.IsFinite(ParticleRadius) || ParticleRadius is < 0.005f or > 1)
            throw new ArgumentException("Fluid particle radius must be 0.005–1 m.");
        if (!float.IsFinite(Lifetime) || Lifetime < 0) throw new ArgumentException("Fluid lifetime must be finite and nonnegative.");
        if (!Finite(Bounds) || Bounds.X <= 0 || Bounds.Y <= 0 || Bounds.Z <= 0)
            throw new ArgumentException("Fluid bounds must be positive half-extents.");
        if (!float.IsFinite(Viscosity) || Viscosity is < 0 or > 1 || !float.IsFinite(SurfaceTension) || SurfaceTension is < 0 or > 1
            || !float.IsFinite(Vorticity) || Vorticity is < 0 or > 100)
            throw new ArgumentException("Fluid viscosity and surface tension must be 0–1, and vorticity 0–100.");
        if (!float.IsFinite(GravityScale) || MathF.Abs(GravityScale) > 100 || !float.IsFinite(Buoyancy) || Buoyancy is < 0 or > 100)
            throw new ArgumentException("Fluid gravity scale must be within ±100, and buoyancy 0–100.");
        if (!Finite(Color) || Vector3.Min(Color, Vector3.Zero) != Vector3.Zero || !float.IsFinite(Absorption) || Absorption < 0)
            throw new ArgumentException("Fluid colour and absorption must be finite and nonnegative.");
        if (!float.IsFinite(RefractionIndex) || RefractionIndex is < 1 or > 3 || !float.IsFinite(Roughness) || Roughness is < 0 or > 1
            || !float.IsFinite(Foam) || Foam is < 0 or > 1)
            throw new ArgumentException("Fluid refraction index must be 1–3, and roughness and foam 0–1.");
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

/// <summary>How a scene steps its Fluid components: <see cref="Scene.Fluids"/>.</summary>
public sealed record FluidSceneSettings
{
    /// <summary>Off, liquid stays where it is in Play mode.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Solver steps per 1/60 s. More keep fast or deep liquid incompressible at a proportional cost.</summary>
    public int Substeps { get; init; } = 1;

    /// <summary>Density constraint iterations per step. More make the liquid stiffer.</summary>
    public int Iterations { get; init; } = 4;

    /// <summary>Acceleration in m/s² on every liquid, scaled by <see cref="FluidSettings.GravityScale"/>.</summary>
    public Vector3 Gravity { get; init; } = new(0, -9.81f, 0);

    /// <summary>Most particles across every Fluid component of the scene; volumes earlier in the hierarchy are served first.</summary>
    public int MaxParticles { get; init; } = 65536;

    /// <summary>
    /// Width in particle radii of the screen-space filter that smooths the drawn liquid surface. 0 shows the particles as
    /// spheres; higher values melt them into a smoother surface and round off small splashes.
    /// </summary>
    public float SmoothingRadius { get; init; } = 3;

    /// <summary>Smoothing passes (each one horizontal and one vertical) over the drawn surface, 1–4. Each pass costs about the same.</summary>
    public int SmoothingIterations { get; init; } = 2;

    public void Validate()
    {
        if (Substeps is < 1 or > 8 || Iterations is < 1 or > 20)
            throw new ArgumentException("Fluids need 1–8 substeps and 1–20 iterations.");
        if (!float.IsFinite(Gravity.X) || !float.IsFinite(Gravity.Y) || !float.IsFinite(Gravity.Z) || Gravity.Length() > 1000)
            throw new ArgumentException("Fluid gravity must be finite and at most 1000 m/s².");
        if (MaxParticles is < 0 or > FluidVolume.ParticleLimit * 4)
            throw new ArgumentException($"The scene fluid cap must be 0–{FluidVolume.ParticleLimit * 4} particles.");
        if (!float.IsFinite(SmoothingRadius) || SmoothingRadius is < 0 or > 8 || SmoothingIterations is < 1 or > 4)
            throw new ArgumentException("Fluid smoothing needs a radius of 0–8 particle radii and 1–4 iterations.");
    }
}
