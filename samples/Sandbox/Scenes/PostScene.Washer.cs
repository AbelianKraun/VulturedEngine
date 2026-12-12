using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The pressure-washer bay at the yard's left edge: a lance sprays a flat fan of velocity-stretched streaks at a panel,
/// with spray bouncing off along the line it hits and a soft round mist. <see cref="PressureWasherDemo"/> owns the emitters.
/// </summary>
internal sealed partial class PostScene
{
    private static readonly Vector3 WasherNozzle = new(-6.2f, 1.15f, 1.2f);
    private static readonly Vector3 WasherTarget = new(-8.94f, 0.95f, 1.2f);

    private void AddPressureWasher()
    {
        var steel = Paint(new(0.55f, 0.57f, 0.6f, 1), metallic: 0.9f, roughness: 0.3f);
        var yellow = Paint(new(0.95f, 0.72f, 0.08f, 1), roughness: 0.45f);
        Add("Wash panel", Shared.Cube, Paint(new(0.08f, 0.11f, 0.16f, 1), metallic: 0.2f, roughness: 0.4f), new(-9.0f, 1.0f, 1.2f), new(0.12f, 2.0f, 3.0f));
        var aim = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(WasherTarget.Y - WasherNozzle.Y, WasherTarget.X - WasherNozzle.X) - MathF.PI);
        var lance = Add("Washer lance", Shared.Cube, steel, WasherNozzle + new Vector3(0.45f, 0.033f, 0), new(0.9f, 0.025f, 0.025f));
        lance.Transform.Rotation = aim;
        var gun = Add("Washer gun", Shared.Cube, yellow, WasherNozzle + new Vector3(1.0f, 0.04f, 0), new(0.26f, 0.1f, 0.07f));
        gun.Transform.Rotation = aim;
        Add("Washer stand", Shared.Cube, steel, WasherNozzle + new Vector3(1.0f, -0.55f, 0), new(0.04f, 1.1f, 0.04f));

        _runtime.App.AddBehaviour<PressureWasherDemo>(Scene.Root.Add(new Node("Pressure washer"))).Configure(WasherNozzle, WasherTarget);
    }

    /// <summary>Looks across the bay from above the lance, with the lens effects off so the streaks stay sharp.</summary>
    private void ShowPressureWasher()
    {
        _cameraToggle.Checked = false;
        Settings.DepthOfField = false;
        Settings.MotionBlur = false;
        PlaceCamera(new(-5.4f, 3.4f, 3.9f), new(-7.9f, 0.7f, 1.0f));
        Renderer.ResetScreenSpaceHistory();
    }
}

/// <summary>
/// A pressure washer from script, through <see cref="Scene.Emitters"/>: a <see cref="EmitterShape.Fan"/> jet drawn as
/// streaks with <see cref="ParticleEmitter.VelocityStretch"/>, spray that bounces off a random point of the line it hits
/// each frame, and a round mist for contrast. N switches the fan between narrow and wide, V turns the streaks off and on.
/// </summary>
internal sealed class PressureWasherDemo : KeyScript
{
    private const float JetSpeed = 24, NarrowFan = 0.12f, WideFan = 0.38f, Stretch = 0.012f;
    private ParticleEmitter _jet = null!, _spray = null!, _mist = null!;
    private readonly Random _random = new(5);
    private Vector3 _target;
    private float _distance;

    /// <summary>Adds the emitters to the scene: the jet from <paramref name="nozzle"/> to the panel at <paramref name="target"/>.</summary>
    public void Configure(Vector3 nozzle, Vector3 target)
    {
        var direction = Vector3.Normalize(target - nozzle);
        var distance = _distance = Vector3.Distance(nozzle, target);
        _target = target;
        _jet = new ParticleEmitter(900, seed: 11)
        {
            Position = nozzle, Direction = direction, Rate = 4200, Shape = EmitterShape.Fan, FanAngle = NarrowFan, FanThickness = 0.01f,
            FanAxis = Vector3.UnitZ, SpeedMin = JetSpeed * 0.93f, SpeedMax = JetSpeed * 1.05f, Gravity = new(0, -2, 0),
            // Each streak lives until it reaches the panel.
            LifetimeMin = distance / (JetSpeed * 1.05f), LifetimeMax = distance / (JetSpeed * 0.93f),
            StartSize = 0.014f, EndSize = 0.03f, StartColor = new(0.85f, 0.93f, 1, 0.75f), EndColor = new(0.8f, 0.9f, 1, 0.35f),
            VelocityStretch = Stretch, MaxStretch = 0.35f, SoftnessDistance = 0.02f,
        };
        _spray = new ParticleEmitter(700, seed: 12)
        {
            Direction = new(1, 0.25f, 0), Rate = 1400, Shape = EmitterShape.Fan, FanAngle = 1.1f, FanThickness = 0.45f, FanAxis = Vector3.UnitZ,
            SpeedMin = 1.5f, SpeedMax = 4, Gravity = new(0, -9.81f, 0), Drag = 1.2f, LifetimeMin = 0.25f, LifetimeMax = 0.5f,
            StartSize = 0.018f, EndSize = 0.012f, StartColor = new(0.9f, 0.95f, 1, 0.6f), EndColor = new(0.9f, 0.95f, 1, 0),
            VelocityStretch = 0.03f, MaxStretch = 0.12f, SoftnessDistance = 0.02f,
        };
        _mist = new ParticleEmitter(160, seed: 13)
        {
            Position = target + new Vector3(0.1f, 0, 0), Direction = Vector3.UnitX, Rate = 60, ConeAngle = 1.2f, SpeedMin = 0.2f, SpeedMax = 0.6f,
            Gravity = new(0, 0.1f, 0), Drag = 1.5f, LifetimeMin = 0.8f, LifetimeMax = 1.4f, StartSize = 0.15f, EndSize = 0.5f,
            StartColor = new(0.9f, 0.95f, 1, 0.16f), EndColor = new(0.9f, 0.95f, 1, 0), SpinMax = 0.5f,
        };
        Scene.Emitters.AddRange([_jet, _spray, _mist]);
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.N))
        {
            _jet.FanAngle = _jet.FanAngle == NarrowFan ? WideFan : NarrowFan;
            Log.Info(FormattableString.Invariant($"Pressure washer demo: Behaviour set the fan half-angle to {_jet.FanAngle:0.00} rad."));
        }
        if (Pressed(Key.V))
        {
            _jet.VelocityStretch = _spray.VelocityStretch = _jet.VelocityStretch > 0 ? 0 : Stretch;
            Log.Info(FormattableString.Invariant($"Pressure washer demo: Behaviour set the velocity stretch to {_jet.VelocityStretch:0.000} s."));
        }
        // The spray leaves from a random point of the line the fan draws on the panel, a new one every frame.
        var halfLine = _distance * MathF.Tan(_jet.FanAngle);
        _spray.Position = _target + new Vector3(0.08f, 0, (_random.NextSingle() * 2 - 1) * halfLine);
    }

    public override void Stop()
    {
        foreach (var emitter in (ReadOnlySpan<ParticleEmitter>)[_jet, _spray, _mist]) Scene.Emitters.Remove(emitter);
    }
}
