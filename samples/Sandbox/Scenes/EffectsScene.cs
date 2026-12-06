using System.Numerics;
using Vultured;

/// <summary>
/// Particles and flames: an additive spark fountain, alpha smoke and a campfire whose raymarched flame drives a
/// flickering point light. With <c>--look-at-sun</c> the camera aims near the sun past a row of slats, for god rays and
/// the lens flare.
/// </summary>
internal sealed class EffectsScene : DemoScene
{
    public override string Name => "effects";
    public override string Description =>
        "Effetti: scintille additive, fumo, falò con fiamma volumetrica e luce; con --look-at-sun god rays e lens flare.";

    protected override void OnLoad()
    {
        var start = new Vector3(3.2f, 2.2f, 4.2f);
        var towardSun = Vector3.Normalize(-Scene.Lighting.SunDirection);
        var sideways = Vector3.Normalize(Vector3.Cross(towardSun, Vector3.UnitY));
        // Aim off to one side and below the sun so it sits in the upper right of the picture, not on the flare's axis.
        PlaceCamera(start, Options.LookAtSun
            ? start + towardSun * 100f - sideways * 35f - Vector3.UnitY * 30f
            : new Vector3(-0.5f, 0.6f, -1.2f));
        AddGround();

        var red = Paint(new Vector4(0.9f, 0.15f, 0.1f, 1), roughness: 0.25f);
        if (Options.LookAtSun)
        {
            // Slats between the camera and the sun: their gaps let shafts through.
            for (var i = -3; i <= 3; i++)
                Add("Slat", Shared.Cube, red, start + towardSun * 6f + sideways * (i * 0.7f - 0.4f), new Vector3(0.2f, 12f, 0.2f));
        }

        // A few props so the fire and sparks light something.
        Add("Red sphere", Shared.Sphere, red, new Vector3(-0.2f, 0.5f, -0.4f));
        Add("Stone", Shared.Cube, Paint(new Vector4(0.6f, 0.6f, 0.62f, 1), roughness: 0.8f), new Vector3(-1.2f, 0.4f, -2.2f), new Vector3(0.8f));

        AddParticleEmitters();
        AddCampfire();
    }

    private void AddParticleEmitters()
    {
        // Additive sparks: HDR colours above 1 make them glow and feed the bloom.
        Scene.Emitters.Add(new ParticleEmitter(maxParticles: 2000, seed: 1)
        {
            Position = new Vector3(-3f, 0.05f, -0.8f),
            Rate = 220,
            LifetimeMin = 0.8f,
            LifetimeMax = 1.5f,
            Direction = Vector3.UnitY,
            ConeAngle = 0.4f,
            SpeedMin = 3f,
            SpeedMax = 5.5f,
            Gravity = new Vector3(0, -9.8f, 0),
            StartSize = 0.14f,
            EndSize = 0.03f,
            StartColor = new Vector4(14f, 5f, 1f, 1f),
            EndColor = new Vector4(2f, 0.2f, 0f, 0f),
            Blend = ParticleBlend.Additive,
        });

        // Alpha smoke: grey puffs that widen and fade as they rise.
        Scene.Emitters.Add(new ParticleEmitter(maxParticles: 300, seed: 2)
        {
            Position = new Vector3(1f, 0.1f, -3.4f),
            Rate = 14,
            LifetimeMin = 3f,
            LifetimeMax = 5f,
            Direction = Vector3.UnitY,
            ConeAngle = 0.18f,
            SpeedMin = 0.8f,
            SpeedMax = 1.4f,
            Gravity = new Vector3(0.15f, 0.2f, 0),
            Drag = 0.3f,
            SpinMax = 0.6f,
            StartSize = 0.5f,
            EndSize = 2.4f,
            StartColor = new Vector4(0.35f, 0.35f, 0.38f, 0.55f),
            EndColor = new Vector4(0.7f, 0.7f, 0.72f, 0f),
            Blend = ParticleBlend.Alpha,
        });
    }

    private void AddCampfire()
    {
        var campfire = new Vector3(1.2f, 0f, -1.1f);
        var wood = Paint(new Vector4(0.22f, 0.12f, 0.06f, 1), roughness: 0.9f);
        var log = Own(Mesh.Create(Device, MeshData.Cylinder()));
        foreach (var yaw in (ReadOnlySpan<float>)[0.4f, 2.0f, 3.6f])
        {
            var node = Add("Log", log, wood, campfire + new Vector3(0, 0.07f, 0), new Vector3(0.12f, 0.7f, 0.12f));
            node.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0, MathF.PI / 2);
        }

        var flame = new VolumetricFlame { Position = campfire + new Vector3(0, 0.1f, 0), Radius = 0.4f, Height = 1.9f, Seed = 3f };
        Scene.Flames.Add(flame);
        flame.LightIndex = Scene.PointLights.Count;
        Scene.PointLights.Add(flame.CreateLight());
    }
}
