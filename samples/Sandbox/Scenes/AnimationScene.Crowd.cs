using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    /// <summary>Behind the camera of the other views, so nobody there is posed until C turns to it. The rows run back towards the valley.</summary>
    private static readonly Vector3 Parade = new(0, 0, 80);
    private readonly List<Node> _crowd = [];
    private Node _target = null!;
    private CrowdScript _crowdScript = null!;
    private RangeScript _range = null!;

    /// <summary>Rows of walking recruits that take fewer poses the farther they stand, and one in front to shoot at.</summary>
    private ImportedModel AddParade()
    {
        var data = RagdollHumanoid.Create(new(0.9f, 0.9f, 0.88f, 1));
        var model = Own(Model.Create(Device, Renderer, data));
        Add("Parade ground", Shared.Cube, NoInk(Paint(new(0.34f, 0.37f, 0.4f, 1), roughness: 0.9f)), Parade + new Vector3(0, -0.1f, -22), new(30, 0.2f, 62));
        for (var row = 0; row < 12; row++)
            for (var column = 0; column < 7; column++)
                _crowd.Add(Recruit($"Recruit {row}.{column}", new((column - 3) * 1.8f + row % 2 * 0.6f, 0, -4 - row * 3.6f), (row * 7 + column) * 0.37f % 1.2f));
        _target = Recruit("Target", new(-1.5f, 0, 0.4f), 0);
        return data;

        Node Recruit(string name, Vector3 place, float start)
        {
            var node = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "recruit"));
            node.Name = name;
            node.Transform.Position = Parade + place;
            node.Components = new() { Animator = new AnimatorSettings { Asset = "recruit", ClipIndex = 1, StartTime = start } };
            DressMannequin(node, model);
            return node;
        }
    }

    private void AddParadeScripts()
    {
        _crowdScript = _runtime!.App.AddBehaviour<CrowdScript>(_crowd[0], script =>
        {
            script.Crowd = _crowd;
            script.Full = NoInk(Paint(new(0.2f, 0.75f, 0.3f, 1)));
            script.Slow = NoInk(Paint(new(0.95f, 0.75f, 0.12f, 1)));
            script.Slowest = NoInk(Paint(new(0.9f, 0.25f, 0.15f, 1)));
        });
        _range = _runtime.App.AddBehaviour<RangeScript>(_target);
    }

    private void DrawParadeLabels()
    {
        var animation = Scene.Animation;
        DrawWorldLabel($"{animation.Animators} animators: {animation.Posed} poses this frame, {animation.Reduced} at a lower rate, {animation.Culled} not seen", Parade + new Vector3(0, 3.4f, -4));
        if (_range.Last is { } hit) DrawWorldLabel($"{hit.Name}: {hit.Group}", hit.Point + new Vector3(0, 0.25f, 0), 20);
        DrawWorldLabel("Click the target", _target.Transform.Position + new Vector3(0, 2.35f, 0));
        DrawHint($"C  Back to the valley    O  Update rates {(_crowdScript.Saving ? "ON" : "OFF")}    I  Hitboxes {(_range.Outlines ? "ON" : "OFF")}    " +
            "Green: every frame    Yellow: 15 poses/s    Red: 5 poses/s, held");
    }
}

/// <summary>
/// Example of update rates from a script: gives a whole crowd fewer poses by distance, and paints each one by what it does.
/// O switches the rates off and on.
/// </summary>
internal sealed class CrowdScript : KeyScript
{
    private static readonly AnimatorUpdateRate[] Rates = [new(16, 15), new(32, 5)];
    private float _report = 1;

    public IReadOnlyList<Node> Crowd = [];
    public Material Full = null!;
    public Material Slow = null!;
    public Material Slowest = null!;

    public bool Saving { get; private set; }

    public override void Start() => Save(true);

    private void Save(bool on)
    {
        Saving = on;
        foreach (var node in Crowd)
        {
            var animator = App.GetAnimator(node)!;
            animator.UpdateRates = on ? Rates : [];
        }
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.O))
        {
            Save(!Saving);
            _report = 0.5f;
        }
        foreach (var node in Crowd)
        {
            var animator = App.GetAnimator(node)!;
            // A figure of a few pixels may as well jump from pose to pose.
            animator.HoldPose = animator.ViewDistance >= Rates[1].Distance;
            var paint = animator.UpdateState != AnimatorUpdate.Reduced ? Full : animator.HoldPose ? Slowest : Slow;
            if (node.Find("Mannequin") is { } body) Paint(body, paint);
        }
        if (!Crowd.Any(node => App.GetAnimator(node)!.Visible) || _report <= 0 || (_report -= time.Delta) > 0) return;
        Log.Info($"Animation demo: {Crowd.Count(node => App.GetAnimator(node)!.UpdateState == AnimatorUpdate.Reduced)} of {Crowd.Count} recruits at a lower rate");
    }

    /// <summary>The first part of the body is its armour.</summary>
    private static bool Paint(Node node, Material paint)
    {
        if (node.MeshRenderer is { } renderer)
        {
            renderer.Material = paint;
            return true;
        }
        foreach (var child in node.Children)
            if (Paint(child, paint)) return true;
        return false;
    }
}

/// <summary>
/// Example of hitboxes from a script: makes them from the skeleton, calls the lower legs a weak spot, and says which bone a
/// click on the character hits. I draws the hitboxes.
/// </summary>
internal sealed class RangeScript : KeyScript
{
    private bool _held;

    public HitboxHit? Last { get; private set; }
    public bool Outlines { get; private set; }

    public override void Start()
    {
        App.Hitboxes.Fit(Node);
        foreach (var shin in new[] { "LowerLeg.L", "LowerLeg.R" })
            App.Hitboxes.Set(Node, App.Hitboxes.Get(Node, shin)! with { Group = "Weak spot" });
    }

    /// <summary>The bones are where this frame draws them by now, so the shot hits what the player saw.</summary>
    public override void LateUpdate(Time time)
    {
        if (Pressed(Key.I)) Outlines = !Outlines;
        if (Outlines) App.Hitboxes.Draw();
        if (Last is { } mark)
        {
            DebugDraw.Sphere(mark.Point, 0.05f, new(1, 1, 1, 1));
            DebugDraw.Line(mark.Point, mark.Point + mark.Normal * 0.35f, new(1, 1, 1, 1));
        }
        var held = Input.Mice.Count > 0 && Input.Mice[0].IsButtonPressed(MouseButton.Left);
        var clicked = held && !_held;
        _held = held;
        if (!clicked || Vector3.Distance(Scene.MainCamera.Position, Node.WorldMatrix.Translation) > 20) return;
        var ray = Scene.MainCamera.ScreenPointToRay(Input.Mice[0].Position, App.Canvas.Size);
        Last = App.Hitboxes.Raycast(ray, 100, out var hit) ? hit : null;
        Log.Info(Last is null ? "Animation demo: the shot missed" : $"Animation demo: the shot hit {hit.Name} on the {hit.Node.Name}, group {hit.Group}");
    }
}
