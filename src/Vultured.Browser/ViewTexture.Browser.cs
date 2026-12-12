namespace Vultured;

/// <summary>
/// A sampled, tone-mapped view output, as on desktop. Set it as a <see cref="View.Target"/> to render a camera into it,
/// then show it with <c>App.CreateViewMaterial</c> or <c>Canvas2D.DrawImage</c>. Create it with <c>App.CreateViewTexture</c>.
/// </summary>
public sealed class ViewTexture : IDisposable
{
    internal ViewTexture(int width, int height, string name)
    {
        Name = name;
        Image = new ViewImage(width, height);
    }

    public int Width => Image.Width;
    public int Height => Image.Height;
    internal string Name { get; }

    /// <summary>The texture the player renders the view into and that materials and Canvas2D sample; replaced by a resize.</summary>
    internal ViewImage Image { get; private set; }

    internal bool IsDisposed { get; private set; }

    /// <summary>Replaces the output with a black image of the new size.</summary>
    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (width == Width && height == Height) return;
        var next = new ViewImage(width, height);
        Image.Dispose();
        Image = next;
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Image.Dispose();
    }
}

/// <summary>The GPU image of a <see cref="ViewTexture"/>: one sRGB level that the player renders to and samples.</summary>
internal sealed class ViewImage(int width, int height) : Texture(Checked(width), Checked(height), 1, srgb: true)
{
    private static int Checked(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        return size;
    }
}
