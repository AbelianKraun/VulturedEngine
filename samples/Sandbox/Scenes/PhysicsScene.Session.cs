using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The bowling lane, away from the other stations: a round of play is recorded and replayed to the same end.
/// <see cref="SessionLane"/> builds it when the period is pressed, and by itself in a scene that a session started over.
/// </summary>
internal sealed partial class PhysicsScene
{
    private SessionLane _session = null!;

    private void BuildSession() =>
        _session = _runtime.App.AddBehaviour<SessionLane>(Scene.Root.Add(new Node("Session") { Id = SessionLane.ScriptId }), lane =>
        {
            (lane.Cube, lane.Ball) = (Shared.Cube, Shared.Sphere);
            lane.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
        });

    private void DrawSessionLabels()
    {
        if (!_session.IsOpen) return;
        DrawWorldLabel($"{_session.Fallen} of {_session.Pins.Count} pins are down", SessionLane.Place + new Vector3(3.4f, 2.2f, -1.4f));
        DrawWorldLabel(_session.Keys.Status, SessionLane.Place + new Vector3(0, 3, -1.4f));
        DrawWorldLabel("Arrows  roll the ball    Space  hop to a random side", SessionLane.Place + new Vector3(0, 0.05f, 2.1f));
        DrawWorldLabel("7  start over and record    8  stop    9  replay", SessionLane.Place + new Vector3(0, 0.05f, 2.7f));
    }
}

/// <summary>
/// A lane to bowl on. The arrows roll the ball and Space makes it hop to a side drawn from <see cref="AppServices.Random"/>,
/// which a replay draws again. The counted hops are state of the script, so it writes them as <see cref="IRecordable"/> and
/// the checksums of a session cover them.
/// </summary>
internal sealed class SessionLane : KeyScript, IRecordable
{
    public static readonly Vector3 Place = new(40, 0, -160);
    /// <summary>The lane and this script have the same IDs each time, so the checksums find them after the scene started over.</summary>
    private static readonly Guid LaneId = new("5e551000-0000-0000-0000-000000000001");
    public static readonly Guid ScriptId = new("5e551000-0000-0000-0000-000000000002");
    private static readonly Vector3[] Spots = [.. from row in Enumerable.Range(0, 4) from column in Enumerable.Range(0, row + 1) select new Vector3(2.2f + row * 0.7f, 0.45f, (column - row * 0.5f) * 0.7f)];

    public Mesh Cube = null!, Ball = null!;
    public Func<Vector4, float, float, Material> Paint = null!;

    private Node? _lane;
    private Node _ball = null!;
    private int _hops;
    private (Vector3 Position, float Yaw, float Pitch) _view;

    public bool IsOpen => _lane is not null;
    public SessionKeys Keys { get; private set; } = null!;
    public List<Node> Pins { get; } = [];
    public int Fallen => Pins.Count(static pin => Vector3.Transform(Vector3.UnitY, pin.Transform.Rotation).Y < 0.8f || pin.Transform.Position.Y < 0);

    public override void Start()
    {
        if (App.Session.State != PlaySessionState.Idle) Open();
    }

    public void Record(RecordWriter state) => state.Write(_hops);
    public void Restore(RecordReader state) => _hops = state.ReadInt();

    public override void Update(Time time)
    {
        if (Pressed(Key.Period) && App.Session.State == PlaySessionState.Idle)
        {
            if (IsOpen) Close();
            else Open();
        }
        if (!IsOpen || !Pressed(Key.Space) || _ball.Transform.Position.Y > 0.5f) return;
        _hops++;
        App.GetBody(_ball)!.ApplyImpulse(new(8, 14, App.Random.NextSingle() * 16 - 8));
    }

    public override void FixedUpdate(Time time)
    {
        if (!IsOpen) return;
        var keyboard = Input.Keyboards[0];
        float Down(Key key) => keyboard.IsKeyPressed(key) ? 1 : 0;
        App.GetBody(_ball)!.ApplyImpulse(new Vector3(Down(Key.Right) - Down(Key.Left), 0, Down(Key.Down) - Down(Key.Up)) * 60 * time.Delta);
    }

    private void Open()
    {
        _lane = new Node("Bowling lane") { Id = LaneId };
        _lane.Transform.Position = Place;
        var floor = Part("Lane", new(0, -0.1f, 0), new(12, 0.2f, 4), Cube, Paint(new(0.62f, 0.44f, 0.27f, 1), 0, 0.45f));
        floor.Components = floor.Components! with { Body = new() };
        foreach (var spot in Spots)
        {
            var pin = Part($"Pin {Pins.Count + 1}", spot, new(0.28f, 0.9f, 0.28f), Cube, Paint(new(0.93f, 0.92f, 0.88f, 1), 0, 0.35f));
            pin.Components = pin.Components! with { Body = new() { Motion = BodyMotion.Dynamic, Mass = 1.5f } };
            Pins.Add(pin);
        }
        _ball = Part("Bowling ball", new(-4.5f, 0.35f, 0), new(0.7f), Ball, Paint(new(0.10f, 0.22f, 0.55f, 1), 0.3f, 0.2f));
        _ball.Components = _ball.Components! with { Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Mass = 6, AngularDamping = 0.4f } };
        App.Spawn(_lane);
        Keys = App.AddBehaviour<SessionKeys>(Node, keys => keys.Check = [_lane, Node]);

        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(-3.4f, 4.4f, 7.4f);
        camera.LookAt(Place + new Vector3(-0.2f, 0.7f, 0));
        Log.Info($"Session demo: Behaviour built a lane with {Pins.Count} pins.");
    }

    private Node Part(string name, Vector3 position, Vector3 scale, Mesh mesh, Material material)
    {
        var node = _lane!.Add(new Node(name, mesh, material));
        (node.Transform.Position, node.Transform.Scale) = (position, scale);
        return node;
    }

    private void Close()
    {
        App.RemoveBehaviour(Keys);
        App.Destroy(_lane!);
        _lane = null;
        Pins.Clear();
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
        Log.Info("Session demo: Behaviour removed the lane.");
    }
}
