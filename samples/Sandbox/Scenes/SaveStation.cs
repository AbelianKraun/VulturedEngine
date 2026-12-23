using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// A tower of crates whose state a save slot keeps. J knocks it and counts the hit, 9 saves and 0 loads: the crates go
/// back where they were, still falling if they fell, and the counter goes back with them. The node and the crates carry a
/// Saveable component. <see cref="Hits"/> is an ordinary field, so the save holds it without code; the colour each hit
/// gave the crates is not, so the script writes it itself as <see cref="ISaveable"/>.
/// </summary>
internal sealed class SaveStation : KeyScript, ISaveable
{
    private const string Slot = "station";
    private static readonly Vector3 Knock = new(1.6f, 1.2f, -1.1f);

    public int Hits;

    private readonly List<Node> _crates = [];
    private int _tint;
    private Task<SaveInfo>? _work;

    public string Status => _work switch
    {
        { IsFaulted: true } => "failed",
        { IsCompletedSuccessfully: true, Result: var info } => $"{info.Scene ?? Slot} {info.PlayTime:m\\:ss}",
        null => "empty",
        _ => "working",
    };

    /// <summary>Adds the crates below <paramref name="station"/>. The runtime makes their bodies, so this runs before it exists.</summary>
    public static void Build(Node station, Mesh cube, Func<Material> material)
    {
        // The state of a node returns by its ID, so an ID that is the same in every run keeps saves valid after a restart.
        station.Id = new("5a7e0000-0000-0000-0000-000000000000");
        station.Components = new() { Saveable = new() };
        for (var i = 0; i < 6; i++)
        {
            var row = i < 3 ? 0 : i < 5 ? 1 : 2;
            var column = i - (row == 0 ? 0 : row == 1 ? 3 : 5);
            var crate = station.Add(new Node($"Saved crate {i + 1}", cube, material()) { Id = new($"5a7e0000-0000-0000-0000-00000000000{i + 1}") });
            crate.Transform.Position = new((column - (2 - row) * 0.5f) * 0.62f, 0.3f + row * 0.6f, 0);
            crate.Transform.Scale = new(0.58f);
            crate.Components = crate.Components! with
            {
                Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Box }, Saveable = new(),
            };
        }
    }

    public override void Start()
    {
        _crates.AddRange(Node.Children);
        Paint();
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.J))
        {
            Hits++;
            _tint = (_tint + 5) % 12;
            Paint();
            if (App.GetBody(_crates[Hits % _crates.Count]) is { } body) body.LinearVelocity = Knock * 2;
        }
        if (Pressed(Key.Number9)) _work = App.Saves.Save(Slot);
        if (Pressed(Key.Number0)) _work = App.Saves.Load(Slot);
    }

    public void WriteState(SaveSection state)
    {
        state.Set("tint", _tint);
        Log.Info($"Save station saves {Hits} hits, crate 2 at {Describe(_crates[1])}.");
    }

    public void ReadState(SaveSection state)
    {
        _tint = state.Get("tint", 0);
        Paint();
        Log.Info($"Save station restored {Hits} hits, crate 2 at {Describe(_crates[1])}.");
    }

    private static string Describe(Node node) => FormattableString.Invariant(
        $"{node.Transform.Position.X:0.00} {node.Transform.Position.Y:0.00} {node.Transform.Position.Z:0.00}");

    private void Paint()
    {
        for (var i = 0; i < _crates.Count; i++)
            _crates[i].MeshRenderer!.Material!.BaseColor = new(SharedAssets.HueToRgb((_tint + i * 0.4f) / 12 % 1), 1);
    }
}
