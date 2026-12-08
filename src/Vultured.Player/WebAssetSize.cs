namespace Vultured.Player;

/// <summary>
/// Shrinks cooked textures for a browser download. Desktop cooking stores every mip level, so a web export keeps the
/// block-compressed levels the desktop build ships and drops the larger ones: colour maps above
/// <see cref="MaxColorSize"/>, normal, roughness and occlusion maps above <see cref="MaxDataSize"/>.
/// </summary>
internal static class WebAssetSize
{
    public const int MaxColorSize = 512;
    public const int MaxDataSize = 256;

    /// <summary>The cooked native asset at <paramref name="path"/>, or a reduced copy written to <paramref name="scratch"/>.</summary>
    public static string Reduce(string path, string scratch, int maxColor = MaxColorSize, int maxData = MaxDataSize)
    {
        NativeAsset asset;
        using (var input = File.OpenRead(path)) asset = NativeAssetFile.Read(input);
        var reduced = Reduce(asset, maxColor, maxData);
        if (ReferenceEquals(reduced, asset)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(scratch)!);
        using (var output = File.Create(scratch)) NativeAssetFile.Write(output, reduced);
        return scratch;
    }

    public static NativeAsset Reduce(NativeAsset asset, int maxColor, int maxData) => asset switch
    {
        TextureAsset texture when CookedTexture.Limit(texture.Ktx2, maxColor, maxData) is var bytes && !ReferenceEquals(bytes, texture.Ktx2) =>
            new TextureAsset(bytes),
        ModelAsset model when model.Model.Images.Any(image => CookedTexture.IsKtx2(image.Content)) => new ModelAsset(model.Model with
        {
            Images = [.. model.Model.Images.Select(image => image with
            {
                Content = CookedTexture.IsKtx2(image.Content) ? CookedTexture.Limit(image.Content, maxColor, maxData) : image.Content,
            })],
        }),
        _ => asset,
    };
}
