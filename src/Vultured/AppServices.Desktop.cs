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
    private Texture? _white;
    internal Func<Node, SoftObject?> ResolveSoft { get; init; } = null!;
    internal Func<SoftWorld> ResolveSoftWorld { get; init; } = null!;
    internal Action<Node, SoftObject, Vector4> AddDeformable { get; init; } = null!;
    internal Func<Node, bool> RemoveDeformable { get; init; } = null!;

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
        Profiler = application?.Renderer.Timings ?? new();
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
    public AudioDevice Audio => AudioOverride ?? Desktop.Audio;
    /// <summary>The output of a scene that runs without an application.</summary>
    internal AudioDevice? AudioOverride { get; init; }
    public Canvas2D Canvas => Desktop.Canvas;
    public Gui Gui => Desktop.Gui;
    public GraphicsDevice Graphics => Desktop.Device;
    /// <summary>Current ground surface, including any erosion applied to the source heightmap.</summary>
    public Heightfield? TerrainHeightfield => Desktop.Renderer.Terrain?.Heightfield;
    private ITerrainGround? FindGround() => _application?.Renderer.Terrain;

    /// <summary>Takes the static bodies of a placed object along when the ground under it moves. Dynamic ones ride on the ground themselves.</summary>
    private void MoveBodies(Node node, float rise)
    {
        if (node.Components?.Body is not null && _body(node) is { IsStatic: true } body) body.SetPose(body.Position + System.Numerics.Vector3.UnitY * rise, body.Rotation);
        foreach (var child in node.Children) MoveBodies(child, rise);
    }
    public Renderer Renderer => Desktop.Renderer;
    private void RequestFrame(Action<FrameReport> taken) => Desktop.Renderer.CaptureFrame(taken);
    /// <summary>Frame timings and independent GPU pass captures for this application.</summary>
    public FrameTimings Profiler { get; }
    public bool SupportsTessellation => _application?.Device.SupportsTessellation ?? false;
    /// <summary>Whether the renderer can shade ray-traced reflections and diffuse GI with scene materials.</summary>
    public bool SupportsRayMaterials => _application?.Device.SupportsRayMaterials ?? false;
    /// <summary>Whether this session uses fixed timing for reproducible captures, or is recorded or replayed by <see cref="Session"/>.</summary>
    public bool IsDeterministic => _application is { } application && (application.IsDeterministic || application.Session.Tape is not null);
    private TextureStreaming FindTextures() => _application?.Device.Streaming.Api ?? new(null);

    public PhysicsWorld Physics => _physics();
    public PhysicsBody? GetBody(Node node) => _body(node);

    /// <inheritdoc cref="PhysicsWorld.Explode"/>
    public int Explode(Vector3 position, float radius, float impulse, uint layerMask = PhysicsLayers.All, bool lineOfSight = false) =>
        Physics.Explode(position, radius, impulse, layerMask, lineOfSight);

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
    /// Cooks the mesh colliders of <paramref name="node"/>'s Body and Colliders components again from the mesh the node
    /// draws now. Cooking runs on this thread and grows with the triangle count (milliseconds for tens of
    /// thousands): call it after edits that matter to collisions, not every frame.
    /// </summary>
    public void RebuildMeshCollider(Node node)
    {
        var owner = CompoundShapes.BodyOf(node) ?? throw new ArgumentException($"Node '{node.Name}' has no Body component.", nameof(node));
        var parts = CompoundShapes.Of(owner).Where(part => part.Node == node
            && part.Settings.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces).ToArray();
        if (parts.Length == 0) throw new ArgumentException($"The body of '{owner.Name}' has no mesh collider on '{node.Name}'.", nameof(node));
        var body = GetBody(owner) ?? throw new InvalidOperationException($"Node '{owner.Name}' has no running body.");
        foreach (var part in parts)
        {
            if (body.Colliders.FirstOrDefault(collider => collider.Node == node && collider.Part == part.Index) is not { } collider) continue;
            if (CompoundShapes.TryPose(node, part.ToBody, body.ShapeScale, out var pose) is { } problem) throw new InvalidOperationException(problem);
            collider.Shape = PhysicsAuthoring.Shape(node, part.Settings, pose.Scale, body.World);
        }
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
    /// <summary>The runtime image and video of <paramref name="node"/>'s projector, or null when it has no Projector component.</summary>
    public Projector? GetProjector(Node node) => node.Runtime.Projector;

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

    public CharacterController? GetCharacter(Node node) => _character(node);
    public Ragdoll? GetRagdoll(Node node) => _ragdoll(node);
    public VideoPlayer? GetVideo(Node node) => _video(node);

    /// <summary>The car the vehicle component built on <paramref name="node"/>; its <see cref="Vehicle.Description"/> is live.</summary>
    public Vehicle? GetVehicle(Node node) => _vehicle(node);

    private PhysicsBody? DrivenBody(Node node) => (GetBody(node) ?? GetVehicle(node)?.Body) is { IsDestroyed: false } body ? body : null;

    internal SavedMotion? ReadMotion(Node node) => DrivenBody(node) is { IsDynamic: true, IsKinematic: false } body
        ? new(body.LinearVelocity, body.AngularVelocity) : ReadMotion2D(node);

    /// <summary>Moves the node's body, vehicle or character to where the node is now when it <paramref name="moved"/>, and sets its velocity.</summary>
    internal void RestoreMotion(Node node, bool moved, SavedMotion? motion)
    {
        RestoreMotion2D(node, moved, motion);
        var body = DrivenBody(node);
        if (moved && System.Numerics.Matrix4x4.Decompose(node.WorldMatrix, out _, out var rotation, out var position))
        {
            if (GetCharacter(node) is { IsDestroyed: false } character) character.FootPosition = position;
            body?.SetPose(position, rotation);
        }
        if (motion is not { } saved || body is not { IsDynamic: true, IsKinematic: false }) return;
        body.LinearVelocity = saved.Linear;
        body.AngularVelocity = saved.Angular;
    }

    public T? GetWidget<T>(Node node) where T : Widget => _widget(node) as T;
    internal SceneLoading? SceneLoader { get; set; }
    internal Func<string, Stream>? OpenAssetStream { get; set; }
    internal Func<string, (string Path, Func<string>? Read)>? ShaderSource { get; init; }
    /// <summary>Finds a texture and gives what opens it again and again, the same file each time, or null when there is none.</summary>
    internal Func<string, bool, bool, Func<Stream>?>? OpenTextureStream { get; set; }
    public SceneLoading Scenes => SceneLoader ?? throw new InvalidOperationException("This host has no scene catalog.");
    public Stream OpenAsset(string relativePath) => OpenAssetStream?.Invoke(relativePath) ?? File.OpenRead(AssetPath(relativePath));
    public string AssetPath(string relativePath) => _assetPath(relativePath);

    /// <summary>Loads a texture from the game assets. The caller owns the texture and must dispose it after detaching it.</summary>
    /// <param name="sampling">Replaces the filter, wrap mode and mipmaps of the import settings; null keeps them.</param>
    public Texture LoadTexture(string key, bool srgb = true, bool normal = false, TextureSampling? sampling = null)
    {
        var open = OpenTextureStream?.Invoke(key, srgb && !normal, normal);
        using var stream = open?.Invoke() ?? OpenAsset(key);
        return Texture.FromStream(Graphics, stream, srgb && !normal, key, key, sampling: sampling, reopen: open);
    }

    /// <summary>A paintable texture released on exit; the same call works in the browser player.</summary>
    public DynamicTexture CreateDynamicTexture(int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true, string? name = null) =>
        Own(new DynamicTexture(Graphics, width, height, rgba, srgb, name));

    /// <summary>Changes the albedo of an existing surface material for every node that uses it.</summary>
    public void SetMaterialAlbedo(Material material, Texture texture) => material.SetAlbedo(texture);

    /// <summary>A plain PBR material of <paramref name="color"/>, or of <paramref name="albedo"/> tinted by it, released on exit.</summary>
    public Material CreateMaterial(Vector4 color, Texture? albedo = null, Texture? normalMap = null, Texture? heightMap = null) =>
        Own(NewMaterial(color, albedo, normalMap, heightMap));

    /// <summary>As <see cref="CreateMaterial"/>, for a caller that disposes the material itself.</summary>
    internal Material NewMaterial(Vector4 color, Texture? albedo = null, Texture? normalMap = null, Texture? heightMap = null)
    {
        albedo ??= _white ??= Own(Texture.SolidColor(Graphics, Vector4.One));
        return Renderer.CreateMaterial(albedo, color, normalMap: normalMap, heightMap: heightMap);
    }

    public ViewTexture CreateViewTexture(int width, int height, string name = "Camera output") =>
        Own(Renderer.CreateViewTexture(width, height, name));

    /// <summary>Creates a graph material owned by this app session.</summary>
    public Material CreateGraphMaterial(SurfaceGraph graph, Vector4 color, Texture? albedo = null)
    {
        return Own(Desktop.Renderer.CreateGraphMaterial(graph, albedo, color));
    }

    /// <summary>
    /// Creates a material that draws with a shader asset of the project, a <c>.shader.glsl</c> under <c>Assets/</c>, owned
    /// by this app session. Set the values its file declares through <see cref="Material.Parameters"/>. A shader that does
    /// not compile draws an error pattern and is listed in the editor's Problems.
    /// </summary>
    public Material CreateShaderMaterial(string shader, Vector4 color, Texture? albedo = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shader);
        if (!ShaderAsset.Is(shader)) throw new ArgumentException($"'{shader}' is not a shader asset: its name ends in {ShaderAsset.Extension}.", nameof(shader));
        var (path, read) = ShaderSource?.Invoke(shader) ?? (AssetPath(shader), null);
        return Own(Desktop.Renderer.CreateShaderMaterial(path, read, albedo, color));
    }

    public Material CreateViewMaterial(ViewTexture texture) => Own(Renderer.CreateViewMaterial(texture));

    /// <summary>
    /// Compiles a fullscreen GLSL pass, released on exit. Add it to <see cref="SceneRendering.CustomPostProcessing"/>
    /// of <see cref="Behaviour.Scene"/> to run it.
    /// </summary>
    public CustomPostPass CreateCustomPostPass(string shaderPath, ReadOnlySpan<ShaderParameter> parameters = default) =>
        Own(Renderer.CreateCustomPostPass(shaderPath, parameters));
}
