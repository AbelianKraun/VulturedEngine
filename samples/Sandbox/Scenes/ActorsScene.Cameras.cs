using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Animation;

/// <summary>
/// The camera station behind the overview: a runner on a loop round two walls, filmed by three virtual cameras. T starts
/// it, B blends to the next camera and N sets off a blast. <see cref="CameraDirectorDemo"/> does all of it from script.
/// </summary>
internal sealed partial class ActorsScene
{
    private static readonly Vector3 CameraOrigin = new(0, 0, 14.6f);
    private SceneRuntime _runtime = null!;
    private CameraDirectorDemo _cameras = null!;

    private void BuildCameraStation()
    {
        // Runs only what is added to it below; the stations above keep their own physics.
        _runtime = Own(new SceneRuntime(App, Scene, null, null, isolatedWidgets: true, sharedScripts: new(Type.EmptyTypes)));
        var wall = Paint(new(0.37f, 0.43f, 0.49f, 1), roughness: 0.82f);
        var orange = Paint(new(0.90f, 0.38f, 0.07f, 1));
        var dark = Paint(new(0.13f, 0.21f, 0.28f, 1), metallic: 0.2f);
        Wall(new(-1.6f, 1.1f, 0), new(0.3f, 2.2f, 3));
        Wall(new(1.6f, 1.1f, 0), new(0.3f, 2.2f, 3));
        Add("Rail", Shared.Cube, dark, CameraOrigin + new Vector3(0, 0.02f, 4.6f), new(9, 0.04f, 0.12f));

        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.3f, height: 1.6f)));
        var runner = _runtime.App.Spawn(new Node("Runner"));
        var body = Add("Runner body", capsule, orange, new(0, 0.8f, 0));
        var visor = Add("Runner visor", Shared.Cube, dark, new(0, 1.25f, -0.24f), new(0.4f, 0.14f, 0.2f));
        runner.Transform.Position = CameraOrigin + new Vector3(CameraDirectorDemo.HalfWidth, 0, 0);
        runner.Add(body);
        runner.Add(visor);
        _cameras = _runtime.App.AddBehaviour<CameraDirectorDemo>(runner);
        _cameras.Center = CameraOrigin;

        void Wall(Vector3 position, Vector3 size)
        {
            var node = new Node("Wall", Shared.Cube, wall);
            node.Components = node.Components! with { Body = new() };
            node.Transform.Position = CameraOrigin + position;
            node.Transform.Scale = size;
            _runtime.App.Spawn(node);
        }
    }
}

/// <summary>
/// Example of the camera director from script: makes virtual cameras that follow this node, switches them by priority,
/// gives one pair its own blend, and shakes the picture with a source at the middle of the loop.
/// </summary>
internal sealed class CameraDirectorDemo : KeyScript
{
    public const float HalfWidth = 2.9f;
    private const float Speed = 2.4f, HalfLength = 2.4f, Corner = 1;
    private readonly List<VirtualCamera> _shots = [];
    private CameraShakeSource _blast = null!;
    private int _current;
    private float _way;
    private bool _wasBlending;

    public Vector3 Center { get; set; }

    /// <summary>Turning it off disables the virtual cameras, and the scene's free camera owns the view again.</summary>
    public bool Active
    {
        get => field;
        set
        {
            field = value;
            foreach (var shot in _shots) shot.Enabled = value;
        }
    }

    public string Shot => _shots.Count == 0 ? "" : _shots[_current].Node.Name;

    public override void Start()
    {
        var self = Node.Id.ToString();
        Film("Orbit", new()
        {
            Body = VirtualCameraBody.ThirdPerson, FollowNode = self, FollowOffset = new(0, 1.35f, 0), Space = VirtualCameraSpace.TargetHeading,
            Distance = 3.2f, Pitch = -0.2f, Shoulder = 0.35f, HeadingDamping = 1.2f, Damping = new(0.3f),
        });
        Film("Crane", new()
        {
            FieldOfView = 0.7f, LookAtNode = self, LookAtOffset = new(0, 0.9f, 0), DeadZone = new(0.15f, 0.15f), SoftZone = new(0.5f, 0.5f), AimDamping = 0.8f,
        }).Node.Transform.Position = Center + new Vector3(-5.5f, 4.5f, 5);
        Film("Dolly", new()
        {
            Body = VirtualCameraBody.Dolly, DollyStart = Center + new Vector3(-4.5f, 0.9f, 4.6f), DollyEnd = Center + new Vector3(4.5f, 0.9f, 4.6f),
            DollyToTarget = true, FollowNode = self, LookAtNode = self, LookAtOffset = new(0, 1, 0), FieldOfView = 0.9f,
        });
        App.Cameras.Settings = App.Cameras.Settings with { BlendSeconds = 1.2f };
        App.Cameras.SetBlend(_shots[0].Node, _shots[1].Node, 0.8f, EaseType.CubicInOut);

        var blast = Scene.Root.Add(new Node("Blast") { Components = new() { CameraShakeSource = new() { Strength = 0.9f, InnerRadius = 4, Radius = 25, Seconds = 0.8f } } });
        blast.Transform.Position = Center;
        _blast = App.GetShakeSource(blast)!;

        VirtualCamera Film(string name, VirtualCameraSettings settings)
        {
            var camera = App.GetVirtualCamera(Scene.CreateVirtualCamera(name, Center, settings with { Enabled = Active, Priority = _shots.Count == 0 ? 20 : 10 }))!;
            _shots.Add(camera);
            return camera;
        }
    }

    public override void Update(Time time)
    {
        Run(time.Delta);
        if (Pressed(Key.B) && Active)
        {
            _shots[_current].Priority = 10;
            _current = (_current + 1) % _shots.Count;
            _shots[_current].Priority = 20;
        }
        if (Pressed(Key.N)) _blast.Emit();
    }

    public override void LateUpdate(Time time)
    {
        var director = App.Cameras;
        if (director.IsBlending != _wasBlending && director.Live is { } live)
        {
            _wasBlending = director.IsBlending;
            Log.Info(FormattableString.Invariant($"Camera director demo: {(_wasBlending ? "blending to" : "live on")} {live.Node.Name}."));
        }
        if (director.Trauma > 0.5f && !_shaken) Log.Info(FormattableString.Invariant($"Camera director demo: trauma {director.Trauma:0.00} from the blast."));
        _shaken = director.Trauma > 0;
    }

    private bool _shaken;

    /// <summary>Runs round a rectangle with rounded corners at constant speed.</summary>
    private void Run(float seconds)
    {
        const float width = 2 * (HalfWidth - Corner), length = 2 * (HalfLength - Corner), bend = MathF.PI / 2 * Corner;
        _way = (_way + Speed * seconds) % (2 * (width + length) + 4 * bend);
        var way = _way;
        var (at, heading) = (new Vector2(HalfWidth, length / 2), 0f);
        for (var side = 0; ; side++)
        {
            var straight = side % 2 == 0 ? length : width;
            var ahead = Ahead(heading);
            if (way <= straight)
            {
                at += ahead * way;
                break;
            }
            at += ahead * straight;
            way -= straight;
            var left = new Vector2(ahead.Y, -ahead.X);
            if (way <= bend)
            {
                var turn = way / Corner;
                at += ahead * MathF.Sin(turn) * Corner + left * (1 - MathF.Cos(turn)) * Corner;
                heading -= turn;
                break;
            }
            at += (ahead + left) * Corner;
            way -= bend;
            heading -= MathF.PI / 2;
        }
        Node.Transform.Position = Center + new Vector3(at.X, 0, at.Y);
        Node.Transform.Rotation = Camera.Orientation(heading, 0);

        static Vector2 Ahead(float heading) => new(MathF.Sin(heading), -MathF.Cos(heading));
    }
}
