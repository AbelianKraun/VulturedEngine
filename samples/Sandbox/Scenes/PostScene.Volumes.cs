using System.Globalization;
using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The post volume house behind the yard: a sunlit courtyard and a dark hall, each with a Post volume, and a camera that
/// walks from one into the other while automatic exposure adapts. <see cref="PostVolumeDemo"/> builds it and owns its keys.
/// </summary>
internal sealed partial class PostScene
{
    private PostVolumeDemo _walk = null!;

    private void AddPostVolumeHouse() =>
        _walk = _runtime.App.AddBehaviour<PostVolumeDemo>(Scene.Root.Add(new Node("Post volume house") 
        {
            // The front faces the sun.
            Transform = { Position = new(0, 0, 56), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) },
        }));

    private void LeavePostVolumeHouse()
    {
        if (_walk.IsShown) _walk.Show(false);
        FollowStations();
    }
}

/// <summary>
/// Post volumes and automatic exposure from script. A box volume over the courtyard turns automatic exposure on and the
/// yard's lens effects off; a second one with a higher priority grades the hall cold, with lift and gain, a colour table
/// drawn in code, a vignette and blue fog. X starts and leaves the walk, J fades the hall's volume out and in through its
/// weight, K switches automatic exposure, L takes the colour table away and back.
/// </summary>
internal sealed class PostVolumeDemo : KeyScript
{
    // Metres from the doorway, positive outside, and when the camera is there.
    private const float Outside = 13, Inside = -4.5f, Pause = 1, Walk = 2.5f;

    private PostVolume _courtyard = null!, _hall = null!;
    private Texture _teal = null!;
    private Mesh _cube = null!, _sphere = null!;
    private (Vector3 Position, Vector3 Target) _before;
    private float _seconds, _weight = 1;
    private bool _arrived;

    /// <summary>Whether the main camera is on the walk.</summary>
    public bool IsShown { get; private set; }

    public string Status { get; private set; } = "";

    public override void Start()
    {
        Build();
        var courtyard = Scene.CreatePostVolume("Courtyard volume", At(new(0, 5, 2)), new()
        {
            Shape = PostVolumeShape.Box, Size = new(24, 14, 34), BlendDistance = 1,
            AutoExposure = true, MinEv = -5, MaxEv = 4, AdaptationSpeedUp = 4, AdaptationSpeedDown = 1.2f,
            ExposureCompensation = 0.8f, DepthOfField = false, MotionBlur = false, Saturation = 1.12f, Temperature = 0.12f, BloomStrength = 0.06f,
        });
        var hall = Scene.CreatePostVolume("Hall volume", At(new(0, 2, -5)), new()
        {
            Shape = PostVolumeShape.Box, Size = new(8, 4, 9), BlendDistance = 2, Priority = 1,
            ExposureCompensation = -0.7f, Saturation = 0.75f, Temperature = -0.3f, Contrast = 1.08f,
            Lift = new(0, 0.01f, 0.035f), Gain = new(0.96f, 1, 1.04f), LutStrength = 0.8f, Vignette = 0.55f,
            FogDensity = 0.01f, FogColor = new(0.45f, 0.65f, 1),
        });
        (_courtyard, _hall) = (App.GetPostVolume(courtyard)!, App.GetPostVolume(hall)!);

        // Shadows lean to teal and highlights to amber.
        var pixels = ColorLut.Create(color =>
        {
            var light = Vector3.Dot(color, new(0.2126f, 0.7152f, 0.0722f));
            return color + Vector3.Lerp(new(-0.06f, 0.02f, 0.04f), new(0.07f, 0.02f, -0.06f), light);
        }, size: 16);
        _teal = new Texture(App.Graphics, 256, 16, pixels, sampling: new(Wrap: TextureWrap.Clamp));
        _hall.LutTexture = _teal;
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.X)) Show(!IsShown);
        if (!IsShown) return;
        if (Pressed(Key.J)) _weight = 1 - _weight;
        if (Pressed(Key.K))
        {
            _courtyard.Settings = _courtyard.Settings with { AutoExposure = _courtyard.Settings.AutoExposure != true };
            Log.Info($"Post volume demo: Behaviour set automatic exposure to {_courtyard.Settings.AutoExposure}.");
        }
        if (Pressed(Key.L)) _hall.LutTexture = _hall.LutTexture is null ? _teal : null;
        var weight = _hall.Settings.Weight;
        if (weight != _weight)
        {
            weight += Math.Clamp(_weight - weight, -time.Delta, time.Delta);
            _hall.Settings = _hall.Settings with { Weight = weight };
            if (weight == _weight) Log.Info(string.Create(CultureInfo.InvariantCulture, $"Post volume demo: Behaviour faded the hall to weight {weight:F0}."));
        }

        _seconds += time.Delta;
        var step = Math.Clamp((_seconds - Pause) / Walk, 0, 1);
        step = step * step * (3 - 2 * step);
        var eye = At(new(0, 1.7f, float.Lerp(Outside, Inside, step)));
        Scene.MainCamera.Position = eye;
        Scene.MainCamera.LookAt(At(new(0, 1.65f, float.Lerp(Outside, Inside, step) - 1)));

        var look = App.GetBlendedPost();
        var meter = Scene.ExposureMeter;
        Status = string.Create(CultureInfo.InvariantCulture, $"Hall weight {_hall.WeightAt(eye):F2}    saturation {look.PostProcessing.Saturation:F2}    fog {look.FogDensity:F3}    picture {meter.Ev:+0.0;-0.0} EV    exposure {meter.Stops:+0.0;-0.0} stops");
        if (_arrived || step < 1) return;
        _arrived = true;
        Log.Info($"Post volume demo: in the hall. {Status}");
    }

    /// <summary>The world position of a point of the house, whose doorway is at the origin and whose front faces +Z.</summary>
    private Vector3 At(Vector3 local) => Vector3.Transform(local, Node.WorldMatrix);

    /// <summary>Puts the camera at the start of the walk, or back where it was.</summary>
    public void Show(bool walk)
    {
        IsShown = walk;
        var camera = Scene.MainCamera;
        if (walk)
        {
            _before = (camera.Position, camera.Position + camera.Forward);
            _seconds = 0;
            _arrived = false;
        }
        else
        {
            camera.Position = _before.Position;
            camera.LookAt(_before.Target);
        }
        // A cut: the eye does not carry the exposure of the last place over.
        Scene.ExposureMeter.Reset();
        Log.Info($"Post volume demo: {(walk ? "walking into the hall" : "back in the yard")}.");
    }

    public override void Stop()
    {
        _teal.Dispose();
        _cube.Dispose();
        _sphere.Dispose();
    }

    private void Build()
    {
        _cube = Mesh.Create(App.Graphics, MeshData.Cube());
        _sphere = Mesh.Create(App.Graphics, MeshData.Sphere());
        var plaster = Paint(new(0.86f, 0.8f, 0.7f, 1));
        var sand = Paint(new(0.72f, 0.6f, 0.44f, 1));
        var dark = Paint(new(0.035f, 0.037f, 0.045f, 1));
        var clay = Paint(new(0.75f, 0.28f, 0.14f, 1));
        var leaf = Paint(new(0.16f, 0.4f, 0.14f, 1));

        Block("Courtyard floor", sand, new(0, 0.02f, 9.5f), new(22, 0.04f, 18));
        // The front wall leaves a doorway 2.4 m wide and 3 m high.
        foreach (var side in (float[])[-1, 1])
        {
            Block("Front wall", plaster, new(side * 4.6f, 2.2f, 0.2f), new(6.8f, 4.4f, 0.4f));
            Block("Courtyard wall", plaster, new(side * 8.2f, 1.2f, 7), new(0.4f, 2.4f, 13.2f));
            Block("Pot", clay, new(side * 2.4f, 0.45f, 1.6f), new(0.8f, 0.9f, 0.8f));
            Ball("Bush", leaf, new(side * 2.4f, 1.35f, 1.6f), 1.2f);
            Block("Side wall", dark, new(side * 4.1f, 2, -5), new(0.2f, 4, 10));
            for (var i = 0; i < 3; i++) Block("Pillar", dark, new(side * 2.7f, 2, -2.2f - i * 2.6f), new(0.5f, 4, 0.5f));
        }
        Block("Lintel", plaster, new(0, 3.7f, 0.2f), new(2.4f, 1.4f, 0.4f));
        Block("Hall floor", dark, new(0, 0.02f, -5), new(8.4f, 0.04f, 10));
        Block("Roof", dark, new(0, 4.1f, -5), new(8.4f, 0.2f, 10));
        Block("Back wall", dark, new(0, 2, -10), new(8.4f, 4, 0.2f));

        // Everyday colours at the end of the hall show what the grade does to them.
        (Vector4 Color, float X)[] exhibits = [(new(0.7f, 0.1f, 0.08f, 1), -1.5f), (new(0.75f, 0.7f, 0.6f, 1), 0), (new(0.1f, 0.25f, 0.65f, 1), 1.5f)];
        foreach (var (color, x) in exhibits)
        {
            Block("Plinth", dark, new(x, 0.5f, -8.2f), new(0.7f, 1, 0.7f));
            Ball("Exhibit", Paint(color), new(x, 1.45f, -8.2f), 0.8f);
        }
        var lamp = Node.Add(new Node("Hall lamp") { Components = new() { PointLight = new() { Color = new(1, 0.8f, 0.55f), Intensity = 0.5f, Range = 7 } } });
        lamp.Transform.Position = new(0, 3.2f, -6.6f);
    }

    private Material Paint(Vector4 color)
    {
        var material = App.CreateMaterial(color);
        material.Roughness = 0.75f;
        return material;
    }

    private void Block(string name, Material material, Vector3 position, Vector3 size) =>
        Node.Add(new Node(name, _cube, material) { Transform = { Position = position, Scale = size } });

    private void Ball(string name, Material material, Vector3 position, float size) =>
        Node.Add(new Node(name, _sphere, material) { Transform = { Position = position, Scale = new(size) } });
}
