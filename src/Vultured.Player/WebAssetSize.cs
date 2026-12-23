namespace Vultured.Player;

/// <summary>
/// Shrinks cooked textures for a browser download. Desktop cooking stores every mip level, so a web export keeps the
/// block-compressed levels the desktop build ships and drops the larger ones: colour maps above
/// <see cref="MaxColorSize"/>, normal, roughness and occlusion maps above <see cref="MaxDataSize"/>. Point-filtered images
/// and sprite sheets stay whole, because every texel shows, and so do colour tables, which only work at their own size. <see cref="AssetImportSettings.WebMaxSize"/> sets another limit for one asset.
/// </summary>
internal static class WebAssetSize
{
    public const int MaxColorSize = 512;
    public const int MaxDataSize = 256;

    /// <summary>The cooked native asset at <paramref name="path"/>, or a reduced copy written to <paramref name="scratch"/>.</summary>
    /// <param name="maxSize">The asset's <see cref="AssetImportSettings.WebMaxSize"/>.</param>
    public static string Reduce(string path, string scratch, int? maxSize = null)
    {
        if (maxSize == 0) return path;
        NativeAsset asset;
        using (var input = File.OpenRead(path)) asset = NativeAssetFile.Read(input);
        var reduced = maxSize is { } size ? Reduce(asset, size, size, explicitSize: true) : Reduce(asset, MaxColorSize, MaxDataSize);
        if (ReferenceEquals(reduced, asset)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(scratch)!);
        using (var output = File.Create(scratch)) NativeAssetFile.Write(output, reduced);
        return scratch;
    }

    public static NativeAsset Reduce(NativeAsset asset, int maxColor, int maxData, bool explicitSize = false) => asset switch
    {
        TextureAsset texture when !explicitSize && (texture.Sampling.Filter == TextureFilter.Point || texture.HasSprites) => asset,
        TextureAsset texture when !explicitSize && texture.Describe() is var size && ColorLut.Size(size.Width, size.Height) > 0 => asset,
        TextureAsset texture when CookedTexture.Limit(texture.Ktx2, maxColor, maxData, resample: explicitSize) is var bytes && !ReferenceEquals(bytes, texture.Ktx2) =>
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
