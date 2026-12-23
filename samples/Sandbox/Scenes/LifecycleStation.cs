using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// Lights three lamps half a second apart, launches the ball and waits for it to land on the pad, over and over: one async
/// method instead of a state machine. The pad flashes at each landing. Y switches between normal speed, slow motion and
/// pause, and the bar beside the pad keeps beating in real time.
/// </summary>
internal sealed class LaunchSequence : KeyScript
{
    private static readonly Vector3 Lit = new(0.3f, 2.2f, 0.5f);

    public float LampSeconds = 0.5f;
    public float LaunchSpeed = 7.5f;

    private Node _ball = null!;
    private Material _pad = null!;
    private Node _beat = null!;
    private bool _landed = true;

    public int Landings { get; private set; }

    /// <summary>Adds the pad, lamps, ball and gates below <paramref name="station"/>. The runtime makes their bodies, so this runs before it exists.</summary>
    public static void Build(Node station, SharedAssets shared, Func<Vector4, Material> paint)
    {
        var pad = Part("Launch pad", shared.Cube, new(0, 0.1f, 0), new(1.5f, 0.2f, 1.5f), new(0.3f, 0.34f, 0.4f, 1));
        pad.Components = pad.Components! with { Body = new BodySettings { Motion = BodyMotion.Static, Shape = BodyShape.Box } };
        for (var i = 0; i < 3; i++)
            Part($"Launch lamp {i + 1}", shared.Sphere, new(-0.5f + 0.5f * i, 0.27f, 0.6f), new(0.2f), new(0.12f, 0.2f, 0.14f, 1));
        Part("Real-time beat", shared.Cube, new(1.1f, 0.5f, 0), new(0.12f, 1, 0.12f), new(0.9f, 0.9f, 0.95f, 1));
        var ball = Part("Launch ball", shared.Sphere, new(0, 0.5f, 0), new(0.5f), new(0.95f, 0.85f, 0.3f, 1));
        ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere } };
        Gate("Low gate", 1.3f);
        Gate("High gate", 2.3f);

        void Gate(string name, float height)
        {
            var gate = Part(name, shared.Cube, new(0, height, 0), new(1.3f, 0.35f, 1.3f), Vector4.One);
            gate.MeshRenderer!.Material!.AlphaMode = AlphaMode.Blend;
            gate.Components = gate.Components! with
            {
                Body = new BodySettings { Motion = BodyMotion.Static, Shape = BodyShape.Box, IsTrigger = true },
            };
        }

        Node Part(string name, Mesh mesh, Vector3 position, Vector3 scale, Vector4 color)
        {
            var node = station.Add(new Node(name, mesh, paint(color)));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
            return node;
        }
    }

    public override async void Start()
    {
        _ball = Node.Find("Launch ball")!;
        _beat = Node.Find("Real-time beat")!;
        var padNode = Node.Find("Launch pad")!;
        _pad = padNode.MeshRenderer!.Material!;
        App.AddBehaviour<LandingPad>(padNode).Landed = Land;
        App.AddBehaviour<FallWatch>(_ball);

        while (true)
        {
            for (var lamp = 1; lamp <= 3; lamp++)
            {
                await App.Delay(LampSeconds);
                Lamp(lamp).EmissiveColor = Lit;
            }
            _landed = false;
            App.GetBody(_ball)!.LinearVelocity = new(0, LaunchSpeed, 0);
            await App.Until(() => _landed);
            for (var lamp = 1; lamp <= 3; lamp++) Lamp(lamp).EmissiveColor = Vector3.Zero;
        }
    }

    private Material Lamp(int number) => Node.Find($"Launch lamp {number}")!.MeshRenderer!.Material!;

    private void Land(Collision collision)
    {
        if (_landed || collision.Other != _ball) return;
        _landed = true;
        Landings++;
        _pad.EmissiveColor = new(0.9f, 0.45f, 0.1f);
        App.After(0.25, () => _pad.EmissiveColor = Vector3.Zero);
    }

    public override void Update(Time time)
    {
        if (!Pressed(Key.Y)) return;
        time.Scale = time.Scale switch { 1 => 0.25f, > 0 => 0, _ => 1 };
        Log.Info(FormattableString.Invariant($"Launch sequence: time scale {time.Scale}, {Landings} landings, {Count("Low gate")} low and {Count("High gate")} high entries."));
    }

    /// <summary>After every Update, so the bar shows the clock of this very frame.</summary>
    public override void LateUpdate(Time time)
    {
        var height = 0.3f + 0.7f * MathF.Abs(MathF.Sin((float)time.UnscaledTotal * MathF.PI));
        _beat.Transform.Scale = new(0.12f, height, 0.12f);
        _beat.Transform.Position = new(1.1f, height / 2, 0);
    }

    public override void Stop() => App.Time.Scale = 1;

    private int Count(string gate) => App.GetBehaviour<EntryGate>(Node.Find(gate)!)?.Entries ?? 0;
}

/// <summary>Hands the first contact of whatever lands on its node to another script.</summary>
internal sealed class LandingPad : Behaviour
{
    public Action<Collision>? Landed { get; set; }
    public override void OnCollisionEnter(Collision collision) => Landed?.Invoke(collision);
}

/// <summary>A trigger zone that counts what enters it and changes colour while something is inside. Each gate saves its own colours.</summary>
internal sealed class EntryGate : Behaviour
{
    public Vector3 Idle = new(0.2f, 0.5f, 0.9f);
    public Vector3 Occupied = new(1, 0.35f, 0.1f);

    private int _inside;

    public int Entries { get; private set; }

    public override void Start() => Paint();

    public override void OnTriggerEnter(Node other)
    {
        Entries++;
        _inside++;
        Paint();
    }

    public override void OnTriggerExit(Node other)
    {
        _inside--;
        Paint();
    }

    private void Paint()
    {
        var material = Node.MeshRenderer!.Material!;
        var color = _inside > 0 ? Occupied : Idle;
        material.BaseColor = new(color, 0.45f);
        material.EmissiveColor = _inside > 0 ? color : Vector3.Zero;
    }
}
