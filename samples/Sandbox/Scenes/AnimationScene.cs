using System.Numerics;
using Vultured;
using Vultured.Animation;
using Silk.NET.Input;

internal sealed class AnimationScene : DemoScene
{
    private readonly TweenManager _tweens = new();
    private readonly List<(EaseType Ease, Vector3 Position)> _labels = [];
    private readonly AnimationCurve _lightCurve = AnimationCurve.EaseInOut(0, 0.3f, 1.15f, 12);
    private Node _lamp = null!;
    private Material _lampMaterial = null!;
    private float _elapsed;
    private bool _paused;

    public override string Name => "animation";
    public override string Description => "Galleria di easing, sequenze e gruppi di tween, curva ping-pong su una luce.";

    protected override void OnLoad()
    {
        var cameraX = App.ShowStats ? -1.05f : 0f;
        PlaceCamera(new(cameraX, 8.4f, 10.8f), new(cameraX, 0.2f, 0));
        Scene.Camera.Projection = ProjectionMode.Orthographic;
        Scene.Camera.OrthographicSize = 4.5f;
        AddGround(new(0.25f, 0.33f, 0.45f, 1), checkered: false);
        var rows = new[]
        {
            Paint(new(0.10f, 0.63f, 0.83f, 1)),
            Paint(new(0.99f, 0.44f, 0.11f, 1)),
            Paint(new(0.31f, 0.76f, 0.43f, 1)),
        };
        var rail = Paint(new(0.08f, 0.14f, 0.23f, 1));
        var eases = Enum.GetValues<EaseType>();
        for (var i = 0; i < eases.Length; i++)
        {
            var row = i / 11;
            var x = (i % 11 - 5) * 0.96f;
            var z = -3f + row * 1.95f;
            var start = new Vector3(x, 0.33f, z);
            var cube = Add(eases[i].ToString(), Shared.Cube, rows[row], start, new(0.44f));
            Add("Start marker", Shared.Cube, rail, new(x, 0.065f, z), new(0.72f, 0.13f, 1.24f));
            _tweens.Run(Tween.Vector3(start, start + new Vector3(0, 0.95f, 0), 1.35f,
                p => cube.Transform.Position = p).SetEase(eases[i]).SetRepeat(-1, yoyo: true));
            _labels.Add((eases[i], new(x, 0.08f, z + 0.68f)));
        }

        var sequence = Add("Sequence", Shared.Cube, rows[1], new(-3.4f, 0.42f, 3.2f), new(0.55f));
        var group = Add("Group", Shared.Cube, rows[0], new(0, 0.42f, 3.2f), new(0.55f));
        var spin = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var groupStep = new TweenGroup()
            .With(Tween.Quaternion(Quaternion.Identity, spin, 1.30f, q => group.Transform.Rotation = q).SetEase(EaseType.SineInOut).SetRepeat(1, yoyo: true))
            .With(Tween.Vector3(new Vector3(0.55f), new(0.87f, 0.95f, 0.87f), 1.30f,
                s => group.Transform.Scale = s).SetEase(EaseType.SineInOut).SetRepeat(1, yoyo: true));
        _tweens.Run(new TweenSequence()
            .Then(Tween.Float(0.42f, 1.1f, 0.65f, y => sequence.Transform.Position = new(-3.4f, y, 3.2f)))
            .Wait(0.2f)
            .Then(Tween.Float(1.1f, 0.42f, 0.72f, y => sequence.Transform.Position = new(-3.4f, y, 3.2f)).SetEase(EaseType.BounceOut))
            .Wait(0.3f).SetRepeat(-1));
        _tweens.Run(new TweenSequence().Then(groupStep).SetRepeat(-1));

        _lampMaterial = Paint(new(0.1f, 0.16f, 0.2f, 1));
        _lamp = Add("Curve light", Shared.Sphere, _lampMaterial, new(3.4f, 0.66f, 3.2f), new(0.48f));
        _lightCurve.PostWrap = WrapMode.PingPong;
        Scene.PointLights.Add(new PointLight(_lamp.Transform.Position, Vector3.One, 3.4f));
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.P) _paused = !_paused;
    }

    public override void Update(float deltaSeconds)
    {
        if (!_paused)
        {
            _elapsed += deltaSeconds;
            _tweens.Update(deltaSeconds);
        }
        var light = new Vector3(0.15f, 0.65f, 1f) * _lightCurve.Evaluate(_elapsed);
        Scene.PointLights[0] = Scene.PointLights[0] with { Color = light };
        _lampMaterial.EmissiveColor = light * 0.36f;

        foreach (var (ease, position) in _labels) DrawWorldLabel(ease.ToString(), position, 12);
        DrawWorldLabel("Sequence", new(-3.4f, 0.12f, 3.95f));
        DrawWorldLabel("Parallel group", new(0, 0.12f, 3.95f));
        DrawWorldLabel("Ping-pong light", new(3.4f, 0.12f, 3.95f));
        DrawHint($"P  {(_paused ? "resume" : "pause")}    Ease presets, sequence, parallel group and curve-driven light");
    }
}
