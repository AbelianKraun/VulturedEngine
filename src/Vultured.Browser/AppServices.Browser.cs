using Vultured.Physics;
using Vultured.Player;
using Vultured.Ui;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly Func<string, Stream> _openAsset;
    private readonly Func<string, BuildAssetKind, Stream?> _openTexture;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, CharacterController> _characters = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, PhysicsBody> _bodies = new();

    private static TextureStreaming FindTextures() => new(null);

    internal AppServices(Scene scene, AssetManager assets, Action<IDisposable> own, Func<ScriptSession> scripts,
        AudioDevice audio, Canvas2D canvas, Gui gui, Func<string, Material?> resolveMaterialAsset, Func<string, Stream> openAsset,
        Func<string, BuildAssetKind, Stream?> openTexture)
    {
        Gui = gui;
        _scene = scene;
        Assets = assets;
        _own = own;
        _scripts = scripts;
        Audio = audio;
        Canvas = canvas;
        Materials = new(resolveMaterialAsset);
        _openAsset = openAsset;
        _openTexture = openTexture;
    }

    public SceneLoading Scenes { get; internal init; } = null!;
    public WebPhysics Physics { get; internal init; } = null!;
    public AudioDevice Audio { get; }
    public Canvas2D Canvas { get; }
    /// <summary>
    /// The session's retained GUI, as on desktop: add widgets to <c>Gui.Root</c>. It reads the mouse, wheel and keys before
    /// the scripts update and draws over their Canvas2D drawing.
    /// </summary>
    public Gui Gui { get; }
    /// <summary>The widgets the scene's Widget components created when it loaded, by node.</summary>
    internal Dictionary<Node, Widget> ComponentWidgets { get; } = [];
    public MaterialAssets Materials { get; }
    /// <summary>The scene's video players, as on desktop: open a video of the game package and play it on meshes and Canvas2D.</summary>
    public VideoService Videos { get; internal init; } = null!;
    /// <summary>The players the scene's Video components created when it loaded, by node.</summary>
    internal Dictionary<Node, VideoPlayer> ComponentVideos { get; } = [];
    /// <summary>The browser's one device, for desktop code such as <c>new Texture(App.Graphics, ...)</c>.</summary>
    public GraphicsDevice Graphics => GraphicsDevice.Browser;
    public System.Numerics.Vector2 ViewportSize { get; internal set; }

    internal Func<ITerrainGround?>? TerrainGround { get; init; }
    private ITerrainGround? FindGround() => TerrainGround?.Invoke();
    // Bodies stand where their nodes are here.
    private static void MoveBodies(Node node, float rise) { }
    /// <inheritdoc cref="SceneTerrain.Heightfield"/>
    public Heightfield? TerrainHeightfield => Terrain.Heightfield;

    /// <summary>The node's Character component as a walking controller, or null when it has none.</summary>
    public CharacterController? GetCharacter(Node node) => node.Components?.Character is null
        ? null : _characters.GetValue(node, target => new(target, Physics));

    /// <summary>Drops the controller, body and collider kept for a node that left the scene.</summary>
    internal void Forget(Node node)
    {
        if (_characters.TryGetValue(node, out var character)) character.Destroy();
        _characters.Remove(node);
        _bodies.Remove(node);
        Physics.Forget(node);
        Scene2D.Remove([node]);
    }

    /// <summary>The node's Body component, or null when it has none.</summary>
    public PhysicsBody? GetBody(Node node) => node.Components?.Body is null ? null : _bodies.GetValue(node, target => new(target));

    /// <summary>
    /// Pushes the characters within <paramref name="radius"/> metres of <paramref name="position"/> away from it, once, as
    /// on desktop: <paramref name="impulse"/> in N·s fades to nothing at the radius and a character takes it as 70 kg. It
    /// breaks the breakable objects on the layers of <paramref name="layerMask"/> and throws their pieces; the browser
    /// simulates no other bodies. With <paramref name="lineOfSight"/>, what is behind a static or kinematic collider is spared.
    /// </summary>
    /// <returns>How many characters and pieces were pushed.</returns>
    public int Explode(System.Numerics.Vector3 position, float radius, float impulse, uint layerMask = PhysicsLayers.All, bool lineOfSight = false)
    {
        if (!float.IsFinite(position.LengthSquared()) || !(radius > 0) || !float.IsFinite(radius) || !float.IsFinite(impulse))
            throw new ArgumentException("An explosion needs a finite position and impulse and a positive radius.");
        var pushed = LooseFragments.Explode(_scene.Breakables, Physics, position, radius, impulse, layerMask, lineOfSight);
        foreach (var node in WebPhysics.Nodes(_scene.Root))
            if (node.Components?.Character is not null && GetCharacter(node) is { IsDestroyed: false } character
                && character.Capsule.Explode(position, radius, impulse, lineOfSight)) pushed++;
        return pushed;
    }

    /// <summary>Null: the browser simulates no bodies, so none has a velocity to save.</summary>
    internal SavedMotion? ReadMotion(Node node) => ReadMotion2D(node);

    /// <summary>Drops the fall of a character that was <paramref name="moved"/>. A velocity saved on desktop has no effect here.</summary>
    internal void RestoreMotion(Node node, bool moved, SavedMotion? motion)
    {
        RestoreMotion2D(node, moved, motion);
        if (moved && GetCharacter(node) is { IsDestroyed: false } character) character.FootPosition = node.WorldMatrix.Translation;
    }

    /// <summary>The mesh and material <paramref name="node"/> draws, or null when it has no Mesh Renderer component.</summary>
    public MeshRenderer? GetMeshRenderer(Node node) => node.MeshRenderer;

    /// <summary>
    /// A mesh this script can change at any time (<see cref="Mesh.SetGeometry"/>, <see cref="Mesh.Edit"/>,
    /// <see cref="Mesh.RecalculateNormals"/>), starting from a copy of <paramref name="data"/>, released with the scene,
    /// as on desktop. Draw it with <c>node.AddMeshRenderer(mesh, material)</c> or <c>GetMeshRenderer(node).Mesh = mesh</c>.
    /// The browser uploads it when a frame first draws it and again in each frame that draws it after an edit, whatever
    /// its <paramref name="usage"/>.
    /// </summary>
    public Mesh CreateMesh(MeshData data, MeshUsage usage = MeshUsage.Static) => Own(new Mesh(GraphicsDevice.Browser, data, usage));

    /// <inheritdoc cref="CreateMesh(MeshData, MeshUsage)"/>
    public Mesh CreateMesh(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, MeshUsage usage = MeshUsage.Static) =>
        CreateMesh(Mesh.ToData(vertices, indices), usage);

    /// <summary>
    /// Takes the triangles <paramref name="node"/> draws now for the mesh colliders of its Body and Colliders
    /// components, as on desktop: until then the queries of <see cref="Physics"/> and the character controllers keep the
    /// triangles the collider had. The browser tests the source triangles of convex colliders too.
    /// </summary>
    public void RebuildMeshCollider(Node node)
    {
        var owner = CompoundShapes.BodyOf(node) ?? throw new ArgumentException($"Node '{node.Name}' has no Body component.", nameof(node));
        if (!CompoundShapes.Of(owner).Any(part => part.Node == node && part.Settings.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces))
            throw new ArgumentException($"The body of '{owner.Name}' has no mesh collider on '{node.Name}'.", nameof(node));
        if (!Physics.RebuildMeshCollider(node))
            throw new InvalidOperationException($"Node '{node.Name}' has no CPU mesh for its collider.");
    }

    /// <summary>
    /// The browser has no project folder to write a glTF into, so this always throws <see cref="NotSupportedException"/>.
    /// Save meshes from the desktop player or the editor.
    /// </summary>
    /// <exception cref="NotSupportedException">Always, in the browser.</exception>
    public string SaveMeshAsset(Mesh mesh, string assetPath) =>
        throw new NotSupportedException($"The browser has no file system: '{assetPath}' cannot be saved. Save meshes from the desktop player.");

    /// <summary>The browser player runs on the display's clock; fixed-step captures are desktop only.</summary>
    public bool IsDeterministic => false;
    public bool SupportsTessellation => false;
    public Stream OpenAsset(string relativePath) => _openAsset(relativePath);
    /// <summary>
    /// The game-package key of a project asset. The browser has no file system: the key opens the asset with
    /// <see cref="OpenAsset"/> or <c>Videos.Open</c>, so <c>App.Videos.Open(App.AssetPath(key))</c> works on desktop and web.
    /// </summary>
    public string AssetPath(string relativePath) => relativePath.Replace('\\', '/');

    /// <summary>The player created from a node's authored Video component.</summary>
    public VideoPlayer? GetVideo(Node node) =>
        ComponentVideos.TryGetValue(node, out var player) && !player.IsDisposed ? player : null;

    /// <summary>The widget a node's Widget component created, or null when it has none or it is not a <typeparamref name="T"/>.</summary>
    public T? GetWidget<T>(Node node) where T : Widget => ComponentWidgets.GetValueOrDefault(node) as T;

    /// <summary>A paintable texture released with the scene, as on desktop.</summary>
    public DynamicTexture CreateDynamicTexture(int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true, string? name = null) =>
        Own(new DynamicTexture(width, height, rgba, srgb, name));

    /// <summary>
    /// Loads an image of the game package, as on desktop: <paramref name="srgb"/> samples it as colour, and
    /// <paramref name="normal"/> as a normal map. The package is in memory once the game starts, so the texture is
    /// ready on return, with its <see cref="Texture.Width"/> and <see cref="Texture.Height"/>; the player uploads it
    /// when a pass first draws it. The caller owns the texture and disposes it after detaching it.
    /// </summary>
    /// <exception cref="FileNotFoundException">The image is not in the game package.</exception>
    /// <param name="sampling">Replaces the filter, wrap mode and mipmaps of the import settings; null keeps them.</param>
    public Texture LoadTexture(string key, bool srgb = true, bool normal = false, TextureSampling? sampling = null)
    {
        var kind = normal ? BuildAssetKind.Normal : srgb ? BuildAssetKind.Color : BuildAssetKind.Linear;
        using var stream = _openTexture(key, kind) ?? throw new FileNotFoundException(
            $"Texture '{key}' is not in the game package. Name it in a script string literal or a scene, or list it in build.extraAssets.", key);
        return Texture.FromPackage(key, kind, stream, sampling, () => _openTexture(key, kind));
    }

    /// <summary>
    /// A plain PBR material of <paramref name="color"/>, or of <paramref name="albedo"/> tinted by it, with an optional
    /// normal map and a height map that <see cref="Material.Displacement"/> draws as parallax, as on desktop. Register it
    /// with <see cref="MaterialAssets.Register"/> and assign it to nodes to draw it.
    /// </summary>
    public Material CreateMaterial(System.Numerics.Vector4 color, Texture? albedo = null, Texture? normalMap = null, Texture? heightMap = null) =>
        new(new SurfaceSettings { BaseColor = color }) { AlbedoTexture = albedo, NormalTexture = normalMap, HeightTexture = heightMap };

    /// <summary>
    /// A material whose colour and roughness come from <paramref name="graph"/>, over a base of <paramref name="color"/>
    /// and <paramref name="albedo"/>, as on desktop. The graph is checked here, with the desktop's exceptions; the web mesh
    /// shader evaluates its nodes instead of compiling them.
    /// </summary>
    /// <exception cref="ArgumentException">The graph has more than 64 nodes, a node reads a later one, an output names no
    /// node, or a value is not finite.</exception>
    public Material CreateGraphMaterial(SurfaceGraph graph, System.Numerics.Vector4 color, Texture? albedo = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        _ = graph.Pack();
        return new(new SurfaceSettings { Graph = graph, BaseColor = color }) { AlbedoTexture = albedo };
    }

    /// <summary>
    /// A material that draws with a shader asset of the game package, as on desktop, through the shader's WGSL twin. Name the
    /// shader in a string literal, or in build.extraAssets, so that the export packs it.
    /// </summary>
    public Material CreateShaderMaterial(string shader, System.Numerics.Vector4 color, Texture? albedo = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shader);
        if (!ShaderAsset.Is(shader)) throw new ArgumentException($"'{shader}' is not a shader asset: its name ends in {ShaderAsset.Extension}.", nameof(shader));
        if (Material.ResolveShader?.Invoke(shader) is null) throw new FileNotFoundException(
            $"Shader '{shader}' is not in the game package. Name it in a script string literal or a material, or list it in build.extraAssets.", shader);
        return new(new SurfaceSettings { Shader = shader, BaseColor = color }) { AlbedoTexture = albedo };
    }

    /// <summary>
    /// A sampled colour output of <paramref name="width"/> by <paramref name="height"/> pixels, released with the scene, as
    /// on desktop. Set it as a <see cref="View.Target"/> of a view in <see cref="Scene.Views"/> to render that camera into
    /// it each frame, and show it with <see cref="CreateViewMaterial"/> or <c>Canvas2D.DrawImage</c>.
    /// </summary>
    /// <param name="name">Debug name; the browser does not use it.</param>
    public ViewTexture CreateViewTexture(int width, int height, string name = "Camera output") => Own(new ViewTexture(width, height, name));

    /// <summary>
    /// An emissive monitor material that shows <paramref name="texture"/>, following its resizes, as on desktop: black
    /// base colour, roughness 1 and the view's picture as emission.
    /// </summary>
    public Material CreateViewMaterial(ViewTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return new(new SurfaceSettings { BaseColor = new(0, 0, 0, 1), EmissiveColor = System.Numerics.Vector3.One, Roughness = 1 })
        {
            ViewOutput = texture,
        };
    }

    /// <summary>Changes the albedo of a material for every node that uses it.</summary>
    public void SetMaterialAlbedo(Material material, Texture texture)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(texture);
        material.SetMap(MaterialProperties.Albedo, texture);
    }
}
