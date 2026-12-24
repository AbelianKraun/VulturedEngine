using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The rewind yard, away from the other stations: a ball knocks a tower over, and time runs back until it stands again.
/// <see cref="RewindYard"/> builds it when the comma is pressed.
/// </summary>
internal sealed partial class PhysicsScene
{
    private RewindYard _rewind = null!;

    private void BuildRewind() =>
        _rewind = _runtime.App.AddBehaviour<RewindYard>(Scene.Root.Add(new Node("Rewind")), yard =>
        {
            (yard.Cube, yard.Ball) = (Shared.Cube, Shared.Sphere);
            yard.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
        });

    private void DrawRewindLabels()
    {
        if (!_rewind.IsOpen) return;
        DrawWorldLabel($"TOWER  {_rewind.Standing} of {_rewind.Crates.Count} crates stand, {_rewind.Hits} thrown", RewindYard.Place + new Vector3(0.6f, 0.05f, 1.6f));
        DrawWorldLabel(_rewind.Status, RewindYard.Place + new Vector3(0.6f, 2.9f, 0));
        DrawWorldLabel("RUNNER AND GHOST", RewindYard.Place + new Vector3(4.6f, 0.05f, 2.2f));
        DrawWorldLabel("7  throw a ball    8  run time back    9  send a ghost    0  replay", RewindYard.Place + new Vector3(-2, 0.05f, 2.4f));
    }
}

/// <summary>
/// Time as a game mechanic. The comma opens the yard or goes back; there 7 throws a ball at the tower, 8 runs time back to
/// where the tower stood and lets the game go on from there, 9 sends a ghost along the last path of the runner, and 0 plays
/// the whole yard once more in slow motion. The number of balls thrown and the place of the runner are state of the script,
/// so it writes them itself as <see cref="IRecordable"/>.
/// </summary>
internal sealed class RewindYard : KeyScript, IRecordable
{
    public static readonly Vector3 Place = new(0, 0, -160);
    private const float RewindSpeed = 2;
    private const float LapSeconds = 3;
    /// <summary>Where the crates stand, in rows of 4, 3, 2 and 1.</summary>
    private static readonly Vector3[] Spots = [.. from row in Enumerable.Range(0, 4) from column in Enumerable.Range(0, 4 - row) select new Vector3(0, 0.3f + row * 0.6f, (column - (3 - row) * 0.5f) * 0.66f)];

    public Mesh Cube = null!, Ball = null!;
    public Func<Vector4, float, float, Material> Paint = null!;

    private Node? _yard;
    private Node _runner = null!;
    private Material _ghost = null!;
    private Replay? _replay;
    private float _lap;
    private (Vector3 Position, float Yaw, float Pitch) _view;

    public bool IsOpen => _yard is not null;
    public List<Node> Crates { get; } = [];
    public int Hits { get; private set; }
    public int Standing => Crates.Where(static (crate, index) => Vector3.Distance(crate.Transform.Position, Spots[index]) < 0.05f).Count();
    public string Status => App.Recorder.State == RecorderState.Rewinding
        ? FormattableString.Invariant($"<<  {App.Recorder.Cursor - App.Recorder.End:0.0} s")
        : FormattableString.Invariant($"{App.Recorder.Duration:0.0} s recorded, {App.Recorder.Bytes / 1024} KB");

    public override void Start()
    {
        App.Recorder.BeginReached += App.Recorder.Resume;
        App.Recorder.Resumed += WentBack;
    }

    public override void Stop()
    {
        App.Recorder.BeginReached -= App.Recorder.Resume;
        App.Recorder.Resumed -= WentBack;
    }

    private void WentBack(double seconds) => Log.Info(FormattableString.Invariant(
        $"Rewind demo: time went back {seconds:0.0} s, {Standing} of {Crates.Count} crates stand and {Hits} balls were thrown."));

    public void Record(RecordWriter state)
    {
        state.Write(Hits);
        state.Write(_lap);
    }

    public void Restore(RecordReader state)
    {
        Hits = state.ReadInt();
        _lap = state.ReadFloat();
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.Comma))
        {
            if (IsOpen) Close();
            else Open();
        }
        if (!IsOpen) return;
        // While time is held, only what does not depend on it goes on.
        _lap = (_lap + time.Delta / LapSeconds) % 1;
        if (time.Delta > 0) _runner.Transform.Position = Path(_lap);
        if (Pressed(Key.Number7)) Throw();
        if (Pressed(Key.Number8))
        {
            Log.Info($"Rewind demo: {Standing} of {Crates.Count} crates stand after {Hits} balls, Behaviour turns time back.");
            App.Recorder.Rewind(RewindSpeed);
        }
        if (Pressed(Key.Number9)) SendGhost();
        if (Pressed(Key.Number0) && App.Recorder.Duration > 0)
        {
            var again = App.Replay(App.Recorder.Capture(), new() { Mode = ReplayMode.WholeScene, Speed = 0.5f });
            again.Ended += () => Log.Info(FormattableString.Invariant($"Rewind demo: the replay of {again.Duration:0.0} s ended."));
        }
    }

    /// <summary>Two hops on every round.</summary>
    private static Vector3 Path(float lap)
    {
        var angle = lap * MathF.Tau;
        return new(4.6f + 1.5f * MathF.Cos(angle), 0.3f + 0.9f * MathF.Abs(MathF.Sin(angle)), 1.2f * MathF.Sin(angle));
    }

    private void SendGhost()
    {
        if (App.Recorder.Duration < 0.5) return;
        _replay?.Stop();
        var path = App.Recorder.Capture(nodes: _runner);
        _replay = App.Replay(path, new() { Material = _ghost, Loop = true });
        Log.Info(FormattableString.Invariant($"Rewind demo: a ghost repeats {path.Duration:0.0} s of the runner, {path.Bytes / 1024.0:0.0} KB."));
    }

    private void Open()
    {
        _yard = new Node("Rewind yard");
        _yard.Transform.Position = Place;
        var floor = Part("Floor", new(1.6f, -0.1f, 0), new(14, 0.2f, 6), Cube, Paint(new(0.42f, 0.47f, 0.52f, 1), 0, 0.8f));
        floor.Components = floor.Components! with { Body = new() };
        foreach (var spot in Spots)
        {
            var crate = Part($"Tower crate {Crates.Count + 1}", spot, new(0.6f), Cube, Paint(new(SharedAssets.HueToRgb(0.06f + Crates.Count * 0.02f) * 0.8f, 1), 0, 0.6f));
            crate.Components = crate.Components! with { Body = new() { Motion = BodyMotion.Dynamic, Mass = 4 } };
            Crates.Add(crate);
        }
        _runner = Part("Runner", Path(0), new(0.55f), Ball, Paint(new(0.05f, 0.60f, 0.55f, 1), 0.2f, 0.3f));
        _ghost = Paint(new(0.55f, 0.85f, 1, 0.35f), 0, 0.2f);
        _ghost.AlphaMode = AlphaMode.Blend;
        (_lap, Hits) = (0, 0);
        App.Spawn(_yard);

        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(-3.4f, 3.6f, 7.2f);
        camera.LookAt(Place + new Vector3(1.8f, 0.8f, 0));
        App.Recorder.Start(_yard, Node);
        Log.Info($"Rewind demo: Behaviour built a tower of {Crates.Count} crates and records it.");
    }

    private Node Part(string name, Vector3 position, Vector3 scale, Mesh mesh, Material material)
    {
        var node = _yard!.Add(new Node(name, mesh, material));
        (node.Transform.Position, node.Transform.Scale) = (position, scale);
        return node;
    }

    private void Throw()
    {
        Hits++;
        var ball = new Node("Ball", Ball, Paint(new(0.10f, 0.10f, 0.12f, 1), 0.8f, 0.3f)) { Transform = { Position = new(-4, 1, 0.1f), Scale = new(0.6f) } };
        ball.Components = ball.Components! with { Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Mass = 25, AngularDamping = 0.5f } };
        App.Spawn(ball, _yard);
        App.GetBody(ball)!.LinearVelocity = new(11, 1.5f, 0);
        Log.Info($"Rewind demo: Behaviour threw ball {Hits} at {Standing} standing crates.");
    }

    private void Close()
    {
        _replay?.Stop();
        App.Recorder.Stop();
        App.Destroy(_yard!);
        _yard = null;
        Crates.Clear();
        Log.Info("Rewind demo: Behaviour removed the yard.");
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
    }
}
