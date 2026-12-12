using Vultured.Physics;
using Vultured.Player;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly Func<string, Stream> _openAsset;
    private readonly Func<string, BuildAssetKind, Stream?> _openTexture;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, CharacterController> _characters = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, PhysicsBody> _bodies = new();

    internal AppServices(Scene scene, AssetManager assets, Action<IDisposable> own, Func<ScriptSession> scripts,
        AudioDevice audio, Canvas2D canvas, Func<string, Material?> resolveMaterialAsset, Func<string, Stream> openAsset,
        Func<string, BuildAssetKind, Stream?> openTexture)
    {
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
    public MaterialAssets Materials { get; }
    /// <summary>The scene's video players, as on desktop: open a video of the game package and play it on meshes and Canvas2D.</summary>
    public VideoService Videos { get; internal init; } = null!;
    /// <summary>The players the scene's Video components created when it loaded, by node.</summary>
    internal Dictionary<Node, VideoPlayer> ComponentVideos { get; } = [];
    /// <summary>The browser's one device, for desktop code such as <c>new Texture(App.Graphics, ...)</c>.</summary>
    public GraphicsDevice Graphics => GraphicsDevice.Browser;
    public System.Numerics.Vector2 ViewportSize { get; internal set; }

    /// <summary>The node's Character component as a walking controller, or null when it has none.</summary>
    public CharacterController? GetCharacter(Node node) => node.Components?.Character is null
        ? null : _characters.GetValue(node, target => new(target, Physics));

    /// <summary>The node's Body component, or null when it has none.</summary>
    public PhysicsBody? GetBody(Node node) => node.Components?.Body is null ? null : _bodies.GetValue(node, target => new(target));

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
    public Texture LoadTexture(string key, bool srgb = true, bool normal = false)
    {
        var kind = normal ? BuildAssetKind.Normal : srgb ? BuildAssetKind.Color : BuildAssetKind.Linear;
        using var stream = _openTexture(key, kind) ?? throw new FileNotFoundException(
            $"Texture '{key}' is not in the game package. Name it in a script string literal or a scene, or list it in build.extraAssets.", key);
        return Texture.FromPackage(key, kind, stream);
    }

    /// <summary>
    /// A plain PBR material of <paramref name="color"/>, or of <paramref name="albedo"/> tinted by it, with an optional
    /// normal map, as on desktop. The browser has no parallax or displacement, so <paramref name="heightMap"/> is kept
    /// but not drawn. Register it with <see cref="MaterialAssets.Register"/> and assign it to nodes to draw it.
    /// </summary>
    public Material CreateMaterial(System.Numerics.Vector4 color, Texture? albedo = null, Texture? normalMap = null, Texture? heightMap = null) =>
        new(new SurfaceSettings { BaseColor = color }) { AlbedoTexture = albedo, NormalTexture = normalMap, HeightTexture = heightMap };

    /// <summary>Changes the albedo of a material for every node that uses it.</summary>
    public void SetMaterialAlbedo(Material material, Texture texture)
    {
        ArgumentNullException.ThrowIfNull(material);
        material.AlbedoTexture = texture ?? throw new ArgumentNullException(nameof(texture));
    }
}
