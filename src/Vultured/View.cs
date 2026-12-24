using System.Numerics;
#if !VULTURED_BROWSER
using Silk.NET.Vulkan;

#endif
namespace Vultured;

/// <summary>Normalized rectangle with a top-left origin, relative to the output of a view.</summary>
public readonly record struct ViewportRect
{
    public static ViewportRect Full => new(0, 0, 1, 1);

    public float X { get; init; }
    public float Y { get; init; }
    public float Width { get; init; }
    public float Height { get; init; }

    public ViewportRect(float x, float y, float width, float height)
    {
        if (!(x >= 0 && y >= 0 && width > 0 && height > 0 && x + width <= 1 && y + height <= 1))
            throw new ArgumentOutOfRangeException(nameof(width), "The viewport must lie inside the normalized output.");
        (X, Y, Width, Height) = (x, y, width, height);
    }

    /// <summary>Whether a point in target-relative 0..1 coordinates lies inside.</summary>
    public bool Contains(Vector2 normalizedTargetPoint) =>
        normalizedTargetPoint.X >= X && normalizedTargetPoint.X <= X + Width
        && normalizedTargetPoint.Y >= Y && normalizedTargetPoint.Y <= Y + Height;

    /// <summary>The rectangle in pixels of a target of the given size, as x, y, width, height.</summary>
    public Vector4 ToPixels(Vector2 targetSize) => new(X * targetSize.X, Y * targetSize.Y, Width * targetSize.X, Height * targetSize.Y);

    public void Deconstruct(out float x, out float y, out float width, out float height) =>
        (x, y, width, height) = (X, Y, Width, Height);

    /// <summary>The rectangle in whole pixels of a target of the given size, each edge rounded to the nearest pixel.</summary>
    internal (int Left, int Top, int Width, int Height) PixelArea(int targetWidth, int targetHeight)
    {
        static int Edge(float value, int size) => (int)Math.Round(value * (double)size);
        var left = Edge(X, targetWidth);
        var top = Edge(Y, targetHeight);
        return (left, top, Edge(X + Width, targetWidth) - left, Edge(Y + Height, targetHeight) - top);
    }

#if !VULTURED_BROWSER
    internal Rect2D Resolve(Extent2D extent)
    {
        var (left, top, width, height) = PixelArea((int)extent.Width, (int)extent.Height);
        return new Rect2D(new Offset2D(left, top), new Extent2D((uint)width, (uint)height));
    }
#endif
}

/// <summary>Renders a camera into a region of the window or a sampled offscreen output.</summary>
public sealed class View(Camera camera)
{
    public Node? Owner { get; set; }
    public Camera Camera { get; set; } = camera;
    internal bool CaptureMirrors { get; set; }
    internal bool ShowDebugLines { get; set; } = true;
    internal bool ShowCanvas { get; set; }
#if !VULTURED_BROWSER
    internal void CopyTo(View copy, ViewTexture target)
    {
        copy.Camera = Camera;
        copy.Viewport = Viewport;
        copy.Target = target;
        copy.PostProcessing = PostProcessing;
        copy.Exposure = Exposure;
        copy.BloomStrength = BloomStrength;
        copy.GodRayStrength = GodRayStrength;
        copy.LensFlareStrength = LensFlareStrength;
        copy.DebugView = DebugView;
        copy.ExposureMeter = ExposureMeter;
        copy.LayerMask = LayerMask;
        copy.Order = Order;
        copy.CaptureMirrors = false;
        copy.ShowCanvas = false;
    }
#endif
    public ViewportRect Viewport { get; set; } = ViewportRect.Full;
    /// <summary>The texture the view renders into; null draws into the window. The browser player draws only target views besides its main camera.</summary>
    public ViewTexture? Target { get; set; }
    /// <summary>Replaces the scene's settings, and what Post volumes make of them, for this view; so do the values below.</summary>
    public PostProcessSettings? PostProcessing { get; set; }
    public float? Exposure { get; set; }
    public float? BloomStrength { get; set; }
    public float? GodRayStrength { get; set; }
    public float? LensFlareStrength { get; set; }
    /// <summary>What this view shows in place of the lit picture; null follows <see cref="SceneRendering.DebugView"/>.</summary>
    public DebugView? DebugView { get; set; }
    /// <summary>What automatic exposure measured for this view. A view of the main camera uses <see cref="Scene.ExposureMeter"/>.</summary>
    public ExposureMeter ExposureMeter { get; private set; } = new();
    public uint LayerMask { get; set; } = uint.MaxValue;
    /// <summary>Positions in <see cref="Scene.SortingLayers"/> of the sprites and tiles this view leaves out: the editor's hidden layers. Null draws all of them.</summary>
    internal IReadOnlySet<int>? HiddenSortingLayers { get; set; }
    /// <summary>Lower values draw first. Ties follow registration order.</summary>
    public int Order { get; set; }
}
