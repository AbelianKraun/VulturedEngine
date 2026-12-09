namespace Vultured;

/// <summary>Resolves scene resource keys. A host can supply textures and imported models it already owns.</summary>
public sealed record SceneRuntimeResources
{
    public SceneLoading? Scenes { get; init; }
    public Func<string, NativeAsset>? LoadImported { get; init; }
    public Func<Guid, NativeAsset>? LoadImportedByGuid { get; init; }
    public InputBindings? InputBindings { get; init; }
    public Func<string, PcmData>? ReadPcm { get; init; }
    public Func<string, Stream>? OpenAsset { get; init; }
    public Func<string, bool, bool, Stream>? OpenTextureAsset { get; init; }
    public Func<string, string> AssetPath { get; init; } = Path.GetFullPath;
    public Func<string, Texture?>? ResolveTexture { get; init; }
    public Func<string, Texture?>? ResolveLinearTexture { get; init; }
    /// <summary>Reads the imported glTF an Animator names. Without it the runtime reads the file at <see cref="AssetPath"/>.</summary>
    public Func<string, ImportedModel>? ReadModel { get; init; }
    public Func<string, Material?>? ResolveMaterialAsset { get; init; }
    public Physics.CollisionMatrix? CollisionMatrix { get; init; }
}
