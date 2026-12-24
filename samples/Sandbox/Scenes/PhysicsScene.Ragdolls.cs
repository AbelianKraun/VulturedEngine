using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The training ground, away from the other stations: balls knock two mannequins over, one of which gets up again, and make
/// a third one flinch. <see cref="KnockdownScript"/> builds it when Enter is pressed.
/// </summary>
internal sealed partial class PhysicsScene
{
    private const string Mannequin = "training mannequin";
    private static readonly ImportedModel MannequinModel = RagdollHumanoid.Create(new(0.86f, 0.62f, 0.24f, 1));
    private KnockdownScript _knockdown = null!;

    private void BuildRagdolls()
    {
        var look = Own(Model.Create(Device, Renderer, MannequinModel));
        _knockdown = _runtime.App.AddBehaviour<KnockdownScript>(Scene.Root.Add(new Node("Training ground")), ground =>
        {
            (ground.Cube, ground.Ball) = (Shared.Cube, Shared.Sphere);
            ground.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
            ground.Mannequin = () =>
            {
                var node = ModelHierarchy.CreateHierarchy(MannequinModel, Mannequin);
                AnimationScene.DressMannequin(node, look);
                node.Components = new() { Animator = new() { Asset = Mannequin, ClipIndex = 0 } };
                return node;
            };
        });
    }

    private void DrawRagdollLabels()
    {
        if (!_knockdown.IsOpen) return;
        foreach (var node in _knockdown.Mannequins)
        {
            var ragdoll = _runtime.App.GetCharacterRagdoll(node)!;
            DrawWorldLabel($"{node.Name.ToUpperInvariant()}  {ragdoll.State}", node.WorldMatrix.Translation with { Y = 0.05f } + new Vector3(0, 0, 1.3f));
        }
    }
}

/// <summary>
/// Example of the Ragdoll component from a script. Enter opens the ground or goes back; there 7 throws the balls again,
/// 8 punches every mannequin that stands in the face, 9 lets the first one fall or gets it up, and 0 shows the bodies.
/// </summary>
internal sealed class KnockdownScript : KeyScript
{
    public static readonly Vector3 Place = new(70, 0, -120);

    public Mesh Cube = null!, Ball = null!;
    public Func<Vector4, float, float, Material> Paint = null!;
    public Func<Node> Mannequin = null!;

    private readonly List<Node> _built = [];
    private readonly List<Node> _mannequins = [];
    private (Vector3 Position, float Yaw, float Pitch) _view;
    private bool _bodies;

    public bool IsOpen => _built.Count > 0;
    public IReadOnlyList<Node> Mannequins => _mannequins;

    public override void Update(Time time)
    {
        if (Pressed(Key.Enter))
        {
            if (IsOpen) Close();
            else Open();
        }
        if (!IsOpen) return;
        if (Pressed(Key.Number7)) Throw();
        if (Pressed(Key.Number8)) Punch();
        if (Pressed(Key.Number9))
        {
            var first = App.GetCharacterRagdoll(_mannequins[0])!;
            var got = first.State == RagdollState.Ragdoll ? first.GetUp() : first.Fall();
            Log.Info($"Ragdoll demo: Behaviour {(first.State == RagdollState.Ragdoll ? "let the first mannequin fall" : "got the first mannequin up")}: {got}.");
        }
        if (Pressed(Key.Number0)) _bodies = !_bodies;
        if (!_bodies) return;
        foreach (var node in _mannequins) App.GetCharacterRagdoll(node)!.Draw();
    }

    private void Open()
    {
        var floor = new Node("Floor", Cube, Paint(new(0.42f, 0.47f, 0.52f, 1), 0, 0.8f)) { Transform = { Scale = new(12, 0.2f, 9) } };
        floor.Components = floor.Components! with { Body = new() };
        Add(floor, new(0, -0.1f, 0));

        Stand("Falls", -2.6f, new());
        Stand("Gets up", 0, new() { GetUpAfter = 0.3f, GetUpTime = 0.8f });
        Stand("Flinches", 2.6f, new() { ReactionTime = 0.9f });

        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(3.4f, 2.9f, 5.6f);
        camera.LookAt(Place + new Vector3(0, 0.75f, -0.6f));
        Throw();
    }

    private void Stand(string name, float x, RagdollSettings settings)
    {
        var node = Mannequin();
        node.Name = name;
        node.Components = node.Components! with { CharacterRagdoll = settings with { Profile = "training" } };
        Add(node, new(x, 0, 0));
        _mannequins.Add(node);
        // All of them share one ragdoll. The wizard of the editor would have saved it with the project.
        if (App.Ragdolls.Get("training") is null)
        {
            var made = App.Ragdolls.Create(node, new() { Mass = 75 }, "training");
            Log.Info($"Ragdoll demo: Behaviour made {made.Bones.Length} bodies of {made.Bones.Sum(static bone => bone.Mass):0} kg from the model.");
        }
        var ragdoll = App.GetCharacterRagdoll(node)!;
        ragdoll.Struck += hit => Log.Info($"Ragdoll demo: {(hit.By is { } by ? by.Name : "A punch")} hit '{name}' on the {hit.Bone}{(hit.Fell ? " and knocked it over" : "")}.");
        ragdoll.StateChanged += _ => Log.Info($"Ragdoll demo: '{name}' is {ragdoll.State}.");
    }

    private void Throw()
    {
        Toss("Heavy ball", -2.6f, 0.36f, 14, 1.35f);
        Toss("Heavy ball", 0, 0.36f, 14, 1.35f);
        Toss("Light ball", 2.45f, 0.2f, 2, 1.5f);

        void Toss(string name, float x, float size, float mass, float height)
        {
            var ball = new Node(name, Ball, Paint(new(0.75f, 0.16f, 0.12f, 1), 0.1f, 0.4f)) { Transform = { Scale = new(size) } };
            ball.Components = ball.Components! with
            {
                Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Mass = mass, CollisionDetection = CollisionDetection.Continuous, AngularDamping = 1 },
            };
            Add(ball, new(x, height, 3.2f));
            App.GetBody(ball)!.LinearVelocity = new(0, 1, -11);
        }
    }

    /// <summary>Asks the skeleton where the head is, as a fist would, and hits it.</summary>
    private void Punch()
    {
        foreach (var node in _mannequins)
            if (App.GetCharacterRagdoll(node) is { State: not RagdollState.Ragdoll } ragdoll && ragdoll.GetBody("Head") is { } head)
                ragdoll.Hit("Head", new(9, 0, -9), head.CenterOfMass);
    }

    private void Close()
    {
        foreach (var node in _built) App.Destroy(node);
        _built.Clear();
        _mannequins.Clear();
        Log.Info("Ragdoll demo: Behaviour removed the ground.");
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
    }

    private void Add(Node node, Vector3 position)
    {
        node.Transform.Position = Place + position;
        _built.Add(node);
        App.Spawn(node);
    }
}
