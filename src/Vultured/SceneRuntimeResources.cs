namespace Vultured;

/// <summary>Resolves scene resource keys. A host can supply textures and model instances it already owns.</summary>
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
    public Func<Node, ModelInstance?>? ResolveModel { get; init; }
    public Func<string, Material?>? ResolveMaterialAsset { get; init; }
    public Physics.CollisionMatrix? CollisionMatrix { get; init; }
}
