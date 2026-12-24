namespace Vultured;

/// <summary>What a <see cref="WorldCanvas"/> is drawn into and its material samples, with mip levels as on desktop.</summary>
internal sealed class CanvasTexture(int width, int height)
    : Texture(width, height, FullMipLevels(width, height), srgb: true, new TextureSampling(Wrap: TextureWrap.Clamp));
