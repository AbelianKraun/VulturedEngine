using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The 2D groundwork bay behind the yard: a small brick stage with a sprite, seen square-on by an orthographic camera and
/// lit by a point light. <see cref="PixelArtDemo"/> builds it and owns its keys.
/// </summary>
internal sealed partial class PostScene
{
    private PixelArtDemo _bay = null!;
    private bool _stationShown, _pathBeforeStation;

    private void AddPixelArtBay() =>
        _bay = _runtime.App.AddBehaviour<PixelArtDemo>(Scene.Root.Add(new Node("Pixel art bay") { Transform = { Position = new(0, 1.8f, 24) } }));

    /// <summary>The camera path waits while the bay or the post volume house has the camera, and goes on after it.</summary>
    private void FollowStations()
    {
        var shown = _bay.IsShown || _walk.IsShown;
        if (shown == _stationShown) return;
        _stationShown = shown;
        if (shown) (_pathBeforeStation, _cameraToggle.Checked) = (_cameraToggle.Checked, false);
        else _cameraToggle.Checked = _pathBeforeStation;
        Renderer.ResetScreenSpaceHistory();
    }

    /// <summary>Takes the camera back before something else moves it.</summary>
    private void LeavePixelArtBay()
    {
        if (_bay.IsShown) _bay.Show(false);
        FollowStations();
    }
}

/// <summary>
/// Pixel art in a lit scene, from script: textures drawn in code with <see cref="TextureFilter.Point"/>, an orthographic
/// <see cref="Scene.MainCamera"/> under a point light, and <see cref="ToneMapping.Neutral"/> so that the emissive palette
/// reaches the screen in its authored colours. G enters and leaves the 2D view, H switches the sprite between point and
/// linear filtering, T switches tone mapping.
/// </summary>
internal sealed class PixelArtDemo : KeyScript
{
    private const int Size = 16;

    // One letter per texel; see Color for the palette.
    private static readonly string[] Slime =
    [
        "................",
        "................",
        ".....kkkkkk.....",
        "...kkgggggGkk...",
        "..kggwwggggGGk..",
        "..kgwwggggggGk..",
        ".kggwgggggggGGk.",
        ".kgggkkggkkgGGk.",
        ".kgggwkggwkgGGk.",
        ".kgggkkggkkgGGk.",
        ".kggpggggggpGGk.",
        ".kgggggkkgggGGk.",
        ".kGgggggggGGGGk.",
        "..kGGGGGGGGGGk..",
        "...kkkkkkkkkk...",
        "................",
    ];

    /// <summary>sRGB bytes of the palette strip, as an artist picks them.</summary>
    private static readonly (byte R, byte G, byte B)[] Palette =
        [(230, 57, 70), (244, 162, 97), (233, 196, 106), (42, 157, 143), (69, 123, 157), (200, 200, 200)];

    private readonly List<Texture> _sprites = [];
    private Texture _bricks = null!;
    private Mesh _tile = null!, _wall = null!;
    private Material _slime = null!;
    private (Vector3 Position, Vector3 Target, float Exposure, float Bloom, bool Fxaa, bool DepthOfField, bool MotionBlur, ToneMapping ToneMapping) _before;

    /// <summary>Whether the main camera shows the bay.</summary>
    public bool IsShown { get; private set; }

    public override void Start()
    {
        _tile = Mesh.Create(App.Graphics, MeshData.Plane());
        _wall = Mesh.Create(App.Graphics, MeshData.Plane(size: 8, uvRepeat: 8));
        _bricks = Draw((x, y) => (y % 8 == 0 || (x + y / 8 * 8) % 16 == 0) ? Color('m') : Color((x * 7 + y * 3) % 5 == 0 ? 'B' : 'b'),
            new TextureSampling(TextureFilter.Point));
        Quad("Bricks", _wall, App.CreateMaterial(Vector4.One, _bricks), Vector3.Zero, 1);

        foreach (var sampling in (TextureSampling[])[TextureSampling.PixelArt, new(Wrap: TextureWrap.Clamp)])
            _sprites.Add(Draw((x, y) => Color(Slime[y][x]), sampling));
        _slime = App.CreateMaterial(Vector4.One, _sprites[0]);
        _slime.AlphaMode = AlphaMode.Mask;
        Quad("Slime", _tile, _slime, new(-1.2f, 0.15f, 0.4f), 1.8f);

        // Toon shading of black adds no light of its own, so each tile shows exactly its emission.
        for (var i = 0; i < Palette.Length; i++)
        {
            var (r, g, b) = Palette[i];
            var swatch = App.CreateMaterial(new(0, 0, 0, 1));
            swatch.ShadingModel = ShadingModel.Toon;
            swatch.ToonSpecularStrength = swatch.ToonRimStrength = 0;
            swatch.EmissiveColor = new(Linear(r), Linear(g), Linear(b));
            Quad($"Swatch {i}", _tile, swatch, new(0.55f + i % 2 * 0.55f, 0.65f - i / 2 * 0.55f, 0.4f), 0.5f);
        }

        var lamp = Node.Add(new Node("Lamp") { Components = new() { PointLight = new() { Color = new(1, 0.72f, 0.4f), Intensity = 7, Range = 6 } } });
        lamp.Transform.Position = new(-2.2f, 1.1f, 1.3f);
        // Steam that fades where it meets the wall, by the depth of the orthographic view.
        Scene.Emitters.Add(new ParticleEmitter(60, seed: 21)
        {
            Position = Node.Transform.Position + new Vector3(1.4f, -1.6f, 0.05f), Rate = 14, LifetimeMin = 2, LifetimeMax = 3,
            ConeAngle = 0.12f, SpeedMin = 0.5f, SpeedMax = 0.8f, Gravity = default, StartSize = 0.4f, EndSize = 1.2f, SoftnessDistance = 0.5f,
            StartColor = new(0.8f, 0.85f, 0.95f, 0.6f), EndColor = new(0.8f, 0.85f, 0.95f, 0), Blend = ParticleBlend.Alpha,
        });
    }

    public override void Update(Time time)
    {
        var post = Scene.Rendering.PostProcessing;
        if (Pressed(Key.G)) Show(!IsShown);
        if (Pressed(Key.H))
        {
            var next = _slime.Albedo == _sprites[0] ? _sprites[1] : _sprites[0];
            App.SetMaterialAlbedo(_slime, next);
            Log.Info($"Pixel art demo: Behaviour set the sprite filter to {next.Sampling.Filter}.");
        }
        if (Pressed(Key.T))
        {
            post.ToneMapping = post.ToneMapping == ToneMapping.Neutral ? ToneMapping.Aces : ToneMapping.Neutral;
            Log.Info($"Pixel art demo: Behaviour set tone mapping to {post.ToneMapping}.");
        }
    }

    /// <summary>The orthographic view with the image settings that leave authored colours alone, or the yard as it was.</summary>
    public void Show(bool flat)
    {
        IsShown = flat;
        var camera = Scene.MainCamera;
        var rendering = Scene.Rendering;
        var post = rendering.PostProcessing;
        if (flat)
        {
            _before = (camera.Position, camera.Position + camera.Forward, rendering.Exposure, rendering.BloomStrength,
                post.Fxaa, post.DepthOfField, post.MotionBlur, post.ToneMapping);
            camera.Projection = ProjectionMode.Orthographic;
            camera.OrthographicSize = 1.8f;
            camera.Position = Node.Transform.Position + new Vector3(0, 0, 8);
            camera.LookAt(Node.Transform.Position);
            (rendering.Exposure, rendering.BloomStrength) = (1, 0);
            // The lens effects are for perspective views.
            (post.Fxaa, post.DepthOfField, post.MotionBlur, post.ToneMapping) = (false, false, false, ToneMapping.Neutral);
        }
        else
        {
            camera.Projection = ProjectionMode.Perspective;
            camera.Position = _before.Position;
            camera.LookAt(_before.Target);
            (rendering.Exposure, rendering.BloomStrength) = (_before.Exposure, _before.Bloom);
            (post.Fxaa, post.DepthOfField, post.MotionBlur, post.ToneMapping) = (_before.Fxaa, _before.DepthOfField, _before.MotionBlur, _before.ToneMapping);
        }
        Log.Info($"Pixel art demo: {camera.Projection} view, {post.ToneMapping} tone mapping, {_slime.Albedo.Sampling.Filter} filter.");
    }

    public override void Stop()
    {
        foreach (var texture in _sprites) texture.Dispose();
        _bricks.Dispose();
        _tile.Dispose();
        _wall.Dispose();
    }

    /// <summary>A plane turned to face +Z.</summary>
    private void Quad(string name, Mesh mesh, Material material, Vector3 position, float scale)
    {
        material.Roughness = 0.8f;
        var node = Node.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        node.Transform.Scale = new(scale);
    }

    private Texture Draw(Func<int, int, (byte R, byte G, byte B, byte A)> texel, TextureSampling sampling)
    {
        var pixels = new byte[Size * Size * 4];
        for (var i = 0; i < Size * Size; i++)
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = texel(i % Size, i / Size);
        return new Texture(App.Graphics, Size, Size, pixels, sampling: sampling);
    }

    private static (byte, byte, byte, byte) Color(char letter) => letter switch
    {
        'k' => (24, 20, 37, 255), 'g' => (99, 199, 77, 255), 'G' => (62, 137, 72, 255), 'w' => (255, 255, 255, 255),
        'p' => (246, 117, 122, 255), 'm' => (58, 68, 102, 255), 'b' => (139, 155, 180, 255), 'B' => (110, 126, 156, 255), _ => default,
    };

    private static float Linear(byte value) =>
        value <= 10 ? value / 255f / 12.92f : MathF.Pow((value / 255f + 0.055f) / 1.055f, 2.4f);
}
