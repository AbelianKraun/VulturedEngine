using System.Numerics;

namespace Vultured.Editor;

/// <summary>The texture of the tileset on show, as the editor's own copy to draw tiles with in its panels.</summary>
internal sealed class TilePalette(GraphicsDevice device, DebugUi ui) : IDisposable
{
    private string? _key;
    private Texture? _texture;

    public nint Image { get; private set; }
    public SpriteSheet? Sheet => _texture?.Sprites;

    /// <summary>Reads the image again the next time it is needed, because a file changed.</summary>
    public void Invalidate() => _key = null;

    /// <summary>Makes <paramref name="key"/> the texture on show. False when there is none to draw.</summary>
    public bool Show(string? key, ProjectAssets assets)
    {
        if (key is not { Length: > 0 }) return false;
        if (key == _key) return _texture is not null;
        _key = key;
        Texture? next = null;
        try
        {
            using var stream = ((TextureAsset)assets.LoadImported(key)).Open();
            var data = CookedTexture.ReadData(stream);
            next = new Texture(device, data.Width, data.Height, data.DecodeLevel(0), sampling: TextureSampling.PixelArt, name: "Tile palette") { Sprites = data.Sprites };
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Log.Warning($"The tile palette cannot show '{key}': {error.Message}"); }
        var previous = _texture;
        _texture = next;
        if (next is not null && Image == 0) Image = ui.RegisterTexture(next);
        else if (previous is not null || next is not null)
        {
            device.WaitIdle();
            if (next is not null) ui.ReplaceTexture(Image, next);
        }
        previous?.Dispose();
        return next is not null;
    }

    /// <summary>Texture coordinates of a region, from its upper left to its lower right. The whole texture when there is no such region.</summary>
    public (Vector2 Min, Vector2 Max) Coordinates(string? region) => Sheet is { } sheet && region is not null && sheet.Find(region) is { } found
        ? (new(found.X / (float)sheet.Width, found.Y / (float)sheet.Height), new((found.X + found.Width) / (float)sheet.Width, (found.Y + found.Height) / (float)sheet.Height))
        : (Vector2.Zero, Vector2.One);

    public void Dispose() => _texture?.Dispose();
}
