namespace Vultured;

/// <summary>Resolves scene resource keys. A host can supply textures and imported models it already owns.</summary>
public sealed record SceneRuntimeResources
{
    public SceneLoading? Scenes { get; init; }
    public Func<string, NativeAsset>? LoadImported { get; init; }
    public Func<Guid, NativeAsset>? LoadImportedByGuid { get; init; }
    public InputBindings? InputBindings { get; init; }
    /// <summary>The session's input actions, which the host updates. Without them the runtime makes its own, with no actions until a script adds some.</summary>
    public InputActions? Input { get; init; }
    /// <summary>The session's window, which the host updates. Without it the runtime drives the application's window and keeps nothing in the settings.</summary>
    internal GameWindow? Window { get; init; }
    /// <summary>The session's player options and settings menu. Without them the runtime uses the application's options and makes a menu.</summary>
    internal PlayerOptions? Options { get; init; }
    internal SettingsMenu? SettingsMenu { get; init; }
    /// <summary>The session's language and texts. Without it the runtime has none of its own until a script adds some.</summary>
    internal Localization? Localization { get; init; }
    /// <summary>The session's pictures and clips, which go on over scene changes. Without it the runtime keeps its own.</summary>
    internal Captures? Captures { get; init; }
    /// <summary>The session's photo mode. Without it the runtime makes one.</summary>
    internal PhotoMode? PhotoMode { get; init; }
    /// <summary>The problems the session's scripts report. Without it the runtime keeps its own list.</summary>
    public ProblemReports? Problems { get; init; }
    public Func<string, PcmData>? ReadPcm { get; init; }
    /// <summary>Opens a sound file to play it while it is decoded. Without it the runtime streams the file at <see cref="AssetPath"/>.</summary>
    internal Func<string, AudioStream>? OpenAudioStream { get; init; }
    public Func<string, Stream>? OpenAsset { get; init; }
    internal Func<string, TerrainStamp>? ReadStamp { get; init; }
    /// <summary>Where a shader asset is: the file to watch, or how to read it from a package. Without it, the file at <see cref="AssetPath"/>.</summary>
    internal Func<string, (string Path, Func<string>? Read)>? ShaderSource { get; init; }
    /// <summary>
    /// Opens a texture by key, colour space and whether it holds normals. A seekable stream of a KTX2 file lets the texture
    /// stream: then it is called again, from other threads, and has to open the same file.
    /// </summary>
    public Func<string, bool, bool, Stream>? OpenTextureAsset { get; init; }
    /// <summary>Finds a texture as <see cref="OpenTextureAsset"/> does, once, and gives what opens the file it found each time.</summary>
    internal Func<string, bool, bool, Func<Stream>?>? TextureOpener { get; init; }
    public Func<string, string> AssetPath { get; init; } = Path.GetFullPath;
    public Func<string, Texture?>? ResolveTexture { get; init; }
    public Func<string, Texture?>? ResolveLinearTexture { get; init; }
    /// <summary>Reads the imported glTF an Animator names. Without it the runtime reads the file at <see cref="AssetPath"/>.</summary>
    public Func<string, ImportedModel>? ReadModel { get; init; }
    public Func<string, Material?>? ResolveMaterialAsset { get; init; }
    /// <summary>The material of a Mesh Renderer key: a built-in one, a part of a model or a material asset.</summary>
    internal Func<string, Material?>? ResolveMaterialKey { get; init; }
    /// <summary>Reads the prefab at a path under Assets/ for <c>App.Prefabs</c>, with its meshes and materials resolved.</summary>
    public Func<string, Node>? ReadPrefab { get; init; }
    /// <summary>Resolves the asset keys of nodes about to become live. Called with the whole scene first, then with each subtree a script adds.</summary>
    public Action<IReadOnlyList<Node>>? BindNodes { get; init; }
    /// <summary>Releases what <see cref="BindNodes"/> made for these nodes alone.</summary>
    public Action<IReadOnlyList<Node>>? ReleaseNodes { get; init; }
    /// <summary>The camera shakes of the session. Without it the runtime keeps its own.</summary>
    internal CameraShakes? Shakes { get; init; }
    public Physics.CollisionMatrix? CollisionMatrix { get; init; }
    /// <summary>Finds the convex hulls of a mesh for <see cref="BodyShape.ConvexPieces"/>. Without it they are made when a body needs them.</summary>
    public Func<MeshData, ConvexDecompositionSettings?, IReadOnlyList<MeshData>>? SplitConvex { get; init; }
    /// <summary>The session's saves. Without it the runtime keeps its own, in the user's data folder under the window title.</summary>
    internal SaveHost? Saves { get; init; }
}
