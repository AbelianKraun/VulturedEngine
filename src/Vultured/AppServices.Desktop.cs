using System.Numerics;
using Vultured.Physics;
using Vultured.Physics.Soft;
using Vultured.Ui;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly Application _application;
    private readonly Func<PhysicsWorld> _physics;
    private readonly Func<Node, PhysicsBody?> _body;
    private readonly Func<Node, CharacterController?> _character;
    private readonly Func<Node, Ragdoll?> _ragdoll;
    private readonly Func<Node, Vehicle?> _vehicle;
    private readonly Func<Node, Widget?> _widget;
    private readonly Func<Node, VideoPlayer?> _video;
    private readonly Func<string, string> _assetPath;
    private readonly VideoService _videos;
    private readonly Dictionary<string, AudioSource> _effects = new(StringComparer.Ordinal);
    private Texture? _white;
    internal Func<Node, SoftObject?> ResolveSoft { get; init; } = null!;
    internal Func<SoftWorld> ResolveSoftWorld { get; init; } = null!;
    internal Action<Node, SoftObject, Vector4> AddDeformable { get; init; } = null!;
    internal Func<Node, bool> RemoveDeformable { get; init; } = null!;
    internal Dictionary<Node, Animator> Animators { get; init; } = [];

    internal AppServices(Application application, Scene scene, AssetManager assets, Func<PhysicsWorld> physics,
        Func<Node, PhysicsBody?> body, Func<Node, CharacterController?> character, Func<Node, Ragdoll?> ragdoll, Func<Node, Vehicle?> vehicle, Func<Node, Widget?> widget,
        Action<IDisposable> own, Func<string, string> assetPath, Func<ScriptSession> scripts, VideoService videos,
        Func<Node, VideoPlayer?> video, Func<string, Material?>? resolveMaterialAsset = null)
    {
        _scene = scene;
        Assets = assets;
        _own = own;
        _scripts = scripts;
        _application = application;
        Materials = new(resolveMaterialAsset);
        _videos = videos;
        _video = video;
        _physics = physics;
        _body = body;
        _character = character;
        _ragdoll = ragdoll;
        _vehicle = vehicle;
        _widget = widget;
        _assetPath = assetPath;
    }

    public MaterialAssets Materials { get; }
    private static PlatformNotSupportedException Unsupported() => new("This service requires the desktop player.");
    private Application Desktop => _application ?? throw Unsupported();

    public VideoService Videos => _videos ?? throw Unsupported();
    public AudioDevice Audio => Desktop.Audio;
    public Canvas2D Canvas => Desktop.Canvas;
    public Gui Gui => Desktop.Gui;
    public GraphicsDevice Graphics => Desktop.Device;
    public Renderer Renderer => Desktop.Renderer;
    public bool SupportsTessellation => _application?.Device.SupportsTessellation ?? false;
    /// <summary>Whether the renderer can shade ray-traced reflections and diffuse GI with scene materials.</summary>
    public bool SupportsRayMaterials => _application?.Device.SupportsRayMaterials ?? false;
    /// <summary>Whether this session uses fixed timing for reproducible captures.</summary>
    public bool IsDeterministic => _application?.IsDeterministic ?? false;

    public PhysicsWorld Physics => _physics();
    public PhysicsBody? GetBody(Node node) => _body(node);
    /// <summary>The mesh and material <paramref name="node"/> draws, or null when it has no Mesh Renderer component.</summary>
    public MeshRenderer? GetMeshRenderer(Node node) => node.MeshRenderer;

    /// <summary>
    /// A mesh this script can change at any time (<see cref="Mesh.SetGeometry"/>, <see cref="Mesh.Edit"/>,
    /// <see cref="Mesh.RecalculateNormals"/>), starting from a copy of <paramref name="data"/>, released with the scene.
    /// Pick <see cref="MeshUsage.Dynamic"/> for a mesh edited every frame or growing; a static one that keeps changing
    /// turns dynamic by itself. Draw it with <c>node.AddMeshRenderer(mesh, material)</c> or <c>GetMeshRenderer(node).Mesh = mesh</c>.
    /// </summary>
    public Mesh CreateMesh(MeshData data, MeshUsage usage = MeshUsage.Static) => Own(new Mesh(_application?.Device, data, usage));

    /// <inheritdoc cref="CreateMesh(MeshData, MeshUsage)"/>
    public Mesh CreateMesh(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, MeshUsage usage = MeshUsage.Static) =>
        CreateMesh(Mesh.ToData(vertices, indices), usage);

    /// <summary>
    /// Cooks the Convex mesh or Triangle mesh collider of <paramref name="node"/>'s Body component again from the mesh
    /// the node draws now. Cooking runs on this thread and grows with the triangle count (milliseconds for tens of
    /// thousands): call it after edits that matter to collisions, not every frame.
    /// </summary>
    public void RebuildMeshCollider(Node node)
    {
        var settings = node.Components?.Body ?? throw new ArgumentException($"Node '{node.Name}' has no Body component.", nameof(node));
        if (settings.Shape is not (BodyShape.ConvexMesh or BodyShape.TriangleMesh))
            throw new ArgumentException($"The body of '{node.Name}' is a {settings.Shape}, not a mesh collider.", nameof(node));
        var body = GetBody(node) ?? throw new InvalidOperationException($"Node '{node.Name}' has no running body.");
        var (scale, _, _) = PhysicsAuthoring.Pose(node);
        body.Colliders[0].Shape = PhysicsAuthoring.Shape(node, settings, scale, static item => item.MeshRenderer?.Mesh?.Source);
    }

    /// <summary>
    /// Writes the current geometry of <paramref name="mesh"/> to <c>Assets/</c><paramref name="assetPath"/> as a binary
    /// glTF, replacing any file there, and returns the Mesh Renderer key that loads it (<c>glb:</c><paramref name="assetPath"/><c>#0</c>).
    /// The editor lists it in the asset browser after Play stops.
    /// </summary>
    public string SaveMeshAsset(Mesh mesh, string assetPath)
    {
        var data = mesh.Source ?? throw new ArgumentException("This mesh has no CPU geometry to save.", nameof(mesh));
        var key = assetPath.Replace('\\', '/');
        if (Path.IsPathRooted(key) || key.Split('/').Any(segment => segment is "" or "." or "..") || key.Contains('#')
            || !key.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Expected a .glb path relative to Assets/, not '{assetPath}'.", nameof(assetPath));
        var file = AssetPath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, MeshGlb.Write(data, Path.GetFileNameWithoutExtension(key)));
        return $"glb:{key}#0";
    }
    /// <summary>The runtime textures of <paramref name="node"/>'s decal, or null when it has no Decal component.</summary>
    public Decal? GetDecal(Node node) => node.Runtime.Decal;
    /// <summary>The runtime image and video of <paramref name="node"/>'s projector, or null when it has no Projector component.</summary>
    public Projector? GetProjector(Node node) => node.Runtime.Projector;
    public Animator? GetAnimator(Node node) => Animators.GetValueOrDefault(node);
    public void SetAnimator(Node node, Animator? animator)
    {
        if (animator is null) Animators.Remove(node);
        else Animators[node] = animator;
    }

    public SoftWorld SoftPhysics => ResolveSoftWorld();
    public SoftObject? GetSoftObject(Node node) => ResolveSoft(node);
    public Cloth AddCloth(Node node, ClothSettings settings)
    {
        var cloth = settings.Create(node);
        AddDeformable(node, cloth, settings.Color);
        return cloth;
    }

    public SoftBody AddSoftBody(Node node, SoftBodySettings settings)
    {
        var body = settings.Create(node);
        AddDeformable(node, body, settings.Color);
        return body;
    }

    public bool RemoveSoftObject(Node node) => RemoveDeformable(node);
    /// <summary>
    /// The Water component of <paramref name="node"/> at runtime, or null when it has none: level, heights and splashes.
    /// Add, change or remove the component through <see cref="Node.Components"/>.
    /// </summary>
    public WaterBody? GetWater(Node node) => node.Runtime.Water;

    /// <summary>The visible water under <paramref name="position"/>: of those covering its XZ, the one whose surface is nearest its Y.</summary>
    public WaterBody? WaterAt(Vector3 position) => WaterBody.At(_scene.Root, position);

    /// <summary>
    /// Splashes the water under <paramref name="position"/> over <paramref name="radius"/> metres; a positive
    /// <paramref name="strength"/> in m/s kicks the surface up. False when no water lies there.
    /// </summary>
    public bool SplashWater(Vector3 position, float radius, float strength) =>
        WaterAt(position) is { } water && water.Splash(position, radius, strength);

    public CharacterController? GetCharacter(Node node) => _character(node);
    public Ragdoll? GetRagdoll(Node node) => _ragdoll(node);
    public VideoPlayer? GetVideo(Node node) => _video(node);

    /// <summary>The car the vehicle component built on <paramref name="node"/>; its <see cref="Vehicle.Description"/> is live.</summary>
    public Vehicle? GetVehicle(Node node) => _vehicle(node);
    public T? GetWidget<T>(Node node) where T : Widget => _widget(node) as T;
    internal SceneLoading? SceneLoader { get; set; }
    internal Func<string, Stream>? OpenAssetStream { get; set; }
    internal Func<string, bool, bool, Stream>? OpenTextureStream { get; set; }
    public SceneLoading Scenes => SceneLoader ?? throw new InvalidOperationException("This host has no scene catalog.");
    public Stream OpenAsset(string relativePath) => OpenAssetStream?.Invoke(relativePath) ?? File.OpenRead(AssetPath(relativePath));
    public string AssetPath(string relativePath) => _assetPath(relativePath);

    /// <summary>Loads a texture from the game assets. The caller owns the texture and must dispose it after detaching it.</summary>
    public Texture LoadTexture(string key, bool srgb = true, bool normal = false)
    {
        using var stream = OpenTextureStream?.Invoke(key, srgb && !normal, normal) ?? OpenAsset(key);
        return Texture.FromStream(Graphics, stream, srgb && !normal, key, key);
    }

    /// <summary>Changes the albedo of an existing surface material for every node that uses it.</summary>
    public void SetMaterialAlbedo(Material material, Texture texture) => material.SetAlbedo(texture);

    /// <summary>A plain PBR material of <paramref name="color"/>, or of <paramref name="albedo"/> tinted by it, released on exit.</summary>
    public Material CreateMaterial(Vector4 color, Texture? albedo = null, Texture? normalMap = null, Texture? heightMap = null)
    {
        albedo ??= _white ??= Own(Texture.SolidColor(Graphics, Vector4.One));
        return Own(Renderer.CreateMaterial(albedo, color, normalMap: normalMap, heightMap: heightMap));
    }

    public ViewTexture CreateViewTexture(int width, int height, string name = "Camera output") =>
        Own(Renderer.CreateViewTexture(width, height, name));

    public Material CreateViewMaterial(ViewTexture texture) => Own(Renderer.CreateViewMaterial(texture));

    /// <summary>
    /// Compiles a fullscreen GLSL pass, released on exit. Add it to <see cref="SceneRendering.CustomPostProcessing"/>
    /// of <see cref="Behaviour.Scene"/> to run it.
    /// </summary>
    public CustomPostPass CreateCustomPostPass(string shaderPath, ReadOnlySpan<ShaderParameter> parameters = default) =>
        Own(Renderer.CreateCustomPostPass(shaderPath, parameters));

    /// <summary>Plays <paramref name="sound"/> once, or in a loop, at <paramref name="position"/> or without attenuation when null.</summary>
    public AudioSource PlaySound(SoundBuffer sound, Vector3? position = null, float gain = 1, bool loop = false)
    {
        var source = Own(new AudioSource(Audio, sound) { Gain = gain, Loop = loop, Position = position });
        source.Play();
        return source;
    }

    /// <summary>A sound from PCM samples (see <see cref="ToneSynth"/>), released on exit.</summary>
    public SoundBuffer CreateSound(PcmData pcm) => Own(new SoundBuffer(Audio, pcm));

    private void PlayEffect(string key, float gain)
    {
        if (!_effects.TryGetValue(key, out var source))
        {
            var clip = (AudioAsset)Assets.LoadImported(key);
            source = Own(new AudioSource(Audio, CreateSound(clip.Pcm)));
            _effects.Add(key, source);
        }
        source.Gain = gain;
        source.Play();
    }
}
