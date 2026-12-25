using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    // Beside the ground of the runner.
    private static readonly Vector3 Troupe = new(-110, 0, 80);
    private const float LaneWidth = 2.3f;
    private TroupeScript _troupe = null!;

    /// <summary>
    /// Three people of different build in lanes. The walking mannequin's clips were made for the one in the middle; the short
    /// one and the tall one, which have no clip of their own, play the same ones from the animation library.
    /// </summary>
    private (string Key, ImportedModel Model)[] AddHumanoidStation(ImportedModel mannequin)
    {
        var floor = Add("Troupe floor", Shared.Cube, NoInk(Paint(new(0.19f, 0.22f, 0.27f, 1))), Troupe + new Vector3(0, -0.1f, -1), new(22, 0.2f, 16));
        floor.MeshRenderer!.Material!.Roughness = 0.9f;
        var line = NoInk(Paint(new(0.55f, 0.6f, 0.66f, 1)));
        // One line per metre shows how much ground each of them covers.
        for (var metre = 0; metre <= TroupeScript.LaneLength; metre++)
            Add("Metre", Shared.Cube, line, Troupe + new Vector3(0, 0.003f, TroupeScript.LaneStart + metre), new(3 * LaneWidth, 0.008f, 0.03f));

        (string Key, ImportedModel Model)[] cast = [("stout", HumanoidFigure.Stout.Create()), ("stroller", mannequin), ("lanky", HumanoidFigure.Lanky.Create())];
        var troupe = Scene.Root.Add(new Node("Troupe"));
        troupe.Transform.Position = Troupe;
        for (var index = 0; index < cast.Length; index++)
        {
            var (key, data) = cast[index];
            var person = troupe.Add(ModelHierarchy.CreateHierarchy(data, key));
            person.Name = key == "stroller" ? "Mannequin" : data.Name;
            person.Transform.Position = new((index - 1) * LaneWidth, 0, TroupeScript.LaneStart);
            person.Components = new()
            {
                // The clip of the model named before the '#', whoever plays it.
                Animator = new AnimatorSettings { Asset = key, Clip = "stroller#Stroll", RootMotion = RootMotionMode.Node },
            };
            DressMannequin(person, Own(Model.Create(Device, Renderer, data)));
        }
        return cast;
    }

    private void AddTroupeScript() => _troupe = _runtime!.App.AddBehaviour<TroupeScript>(Scene.Root.Find("Troupe")!);

    private void DrawTroupeLabels()
    {
        for (var index = 0; index < _troupe.People.Count; index++)
        {
            var (person, _, speed) = _troupe.People[index];
            DrawWorldLabel($"{person.Name}: {speed:0.0} m/s", Troupe + new Vector3((index - 1) * LaneWidth, 2.55f, person.Transform.Position.Z));
        }
        DrawHint($"U  Clip {_troupe.Shown}    L  Reference {(_troupe.Resting ? "pose at rest" : "T-pose")}    C  Closer");
    }
}

/// <summary>
/// Plays each clip of the library on three people at once. U goes to the next clip, the last of which this script makes for the
/// tall one and registers; L takes the T-pose out of the avatars and puts it back, which shows what the reference pose is for.
/// </summary>
internal sealed class TroupeScript : KeyScript
{
    public const float LaneStart = -3;
    public const float LaneLength = 4;
    private static readonly string[] Clips = ["stroller#Stroll", "stroller#Run", "stroller#Wave", "Moves#Bow"];

    private readonly List<(Node Node, Animator Animator, float Speed)> _people = [];
    private int _clip;
    private float _shownFor;

    public IReadOnlyList<(Node Node, Animator Animator, float Speed)> People => _people;
    public string Shown => Clips[_clip];
    public bool Resting { get; private set; }

    public override void Start()
    {
        foreach (var person in Node.Children) _people.Add((person, App.GetAnimator(person)!, 0));
        var tall = HumanoidFigure.Lanky.Create();
        App.AnimationLibrary.Register("Moves", tall with { Animations = [Bow(tall)] });
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.U))
        {
            _clip = (_clip + 1) % Clips.Length;
            _shownFor = 0;
            // The first time a character plays a clip of another one, it is worked out for its skeleton.
            foreach (var (_, animator, _) in _people) animator.Play(Shown, fade: 0.3f);
        }
        if (Pressed(Key.L))
        {
            Resting = !Resting;
            foreach (var (_, animator, _) in _people)
                animator.Avatar = Resting ? HumanoidAvatar.Create(animator.Model.Data!).WithRestPose() : null;
            Log.Info($"Animation demo: the avatars take {(Resting ? "the pose at rest" : "a T-pose")} as the reference");
        }
        for (var index = 0; index < _people.Count; index++)
        {
            var (person, animator, speed) = _people[index];
            // Root motion walks each of them by the length of its legs.
            var travel = animator.RootMotion.Translation.Z / MathF.Max(time.Delta, 1e-4f);
            _people[index] = (person, animator, float.Lerp(speed, travel, 1 - MathF.Exp(-time.Delta * 8)));
            var place = person.Transform.Position;
            if (place.Z > LaneStart + LaneLength) person.Transform.Position = place with { Z = place.Z - LaneLength };
        }
        var before = _shownFor;
        _shownFor += time.Delta;
        if (before < 1 && _shownFor >= 1)
            Log.Info(FormattableString.Invariant($"Animation demo: {Shown} moves {string.Join(", ", _people.Select(static person => FormattableString.Invariant($"{person.Node.Name} {person.Speed:0.0} m/s")))}"));
    }

    public override void Stop() => App.AnimationLibrary.Unregister("Moves");

    /// <summary>A bow with the arms out, for the bones of the tall figure.</summary>
    private static AnimationClip Bow(ImportedModel model)
    {
        float[] times = [0, 0.6f, 1.2f, 1.8f];
        return new("Bow",
        [
            Turn("spine_01", Vector3.UnitX, 0.55f), Turn("spine_02", Vector3.UnitX, 0.45f), Turn("neck_01", Vector3.UnitX, 0.3f),
            Turn("upperarm_l", Vector3.UnitZ, 0.6f), Turn("upperarm_r", Vector3.UnitZ, -0.6f),
        ]);

        RotationChannel Turn(string bone, Vector3 axis, float angle)
        {
            var node = Enumerable.Range(0, model.Nodes.Count).First(index => model.Nodes[index].Name == bone);
            var bent = model.Nodes[node].Rotation;
            // The axis is one of the figure, not of the bone.
            var above = Quaternion.Identity;
            for (var parent = model.Nodes[node].Parent; parent >= 0; parent = model.Nodes[parent].Parent) above = model.Nodes[parent].Rotation * above;
            bent = Quaternion.CreateFromAxisAngle(Vector3.Transform(axis, Quaternion.Inverse(above)), angle) * bent;
            return new(node, AnimationInterpolation.Linear, times, [model.Nodes[node].Rotation, bent, bent, model.Nodes[node].Rotation]);
        }
    }
}
