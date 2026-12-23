using System.Numerics;

namespace Vultured;

/// <summary>
/// The Camera 2D component, for a node with an orthographic Camera that looks along -Z: it follows a node in the XY plane,
/// keeps the view inside a level and maps pixel art to whole screen pixels. Scripts reach it with <c>App.GetCamera2D(node)</c>.
/// </summary>
public sealed record Camera2DSettings
{
    /// <summary>The largest side of the reference resolution.</summary>
    public const int MaxReference = 8192;

    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Shows every pixel of the art as the same whole number of screen pixels, and moves the view and the sprites in steps of
    /// one art pixel. The largest scale at which the reference resolution fits is used, and the rest of the screen shows
    /// more of the world. It takes the place of the camera's orthographic size.
    /// </summary>
    public bool PixelPerfect { get; init; }
    /// <summary>The picture the game is drawn for, in art pixels.</summary>
    public int ReferenceWidth { get; init; } = 320;
    public int ReferenceHeight { get; init; } = 180;
    /// <summary>Art pixels that make one world unit: the same value as the sprites have.</summary>
    public float PixelsPerUnit { get; init; } = 16;
    /// <summary>
    /// Draws the scene at one pixel per art pixel and enlarges the picture, so rotated and scaled sprites, particles and
    /// lights show the same pixels as the art. Without it they show at the screen's resolution.
    /// </summary>
    public bool Upscale { get; init; }

    /// <summary>The ID of the node to follow. Without one a script or an animation moves the camera's node.</summary>
    public string? TargetNode { get; init; }
    /// <summary>World units from the target's origin to the point the camera keeps in the centre.</summary>
    public Vector2 Offset { get; init; }
    /// <summary>Width and height in world units of the box around the centre in which the target moves without the camera.</summary>
    public Vector2 DeadZone { get; init; }
    /// <summary>Seconds of the target's motion the camera looks ahead, on each axis.</summary>
    public Vector2 LookAhead { get; init; }
    /// <summary>The farthest the camera looks ahead, in world units.</summary>
    public float LookAheadLimit { get; init; } = 3;
    /// <summary>Seconds the look-ahead takes to swing round when the target turns.</summary>
    public float LookAheadSmoothing { get; init; } = 0.4f;
    /// <summary>About the seconds the camera takes to reach the target. Zero follows at once.</summary>
    public float Smoothing { get; init; } = 0.15f;

    /// <summary>Keeps the view between <see cref="BoundsMin"/> and <see cref="BoundsMax"/>. A view larger than that is centred on them.</summary>
    public bool Confine { get; init; }
    /// <summary>The lower left corner of the level in world units.</summary>
    public Vector2 BoundsMin { get; init; } = new(-10, -5);
    /// <summary>The upper right corner of the level in world units.</summary>
    public Vector2 BoundsMax { get; init; } = new(10, 5);

    /// <exception cref="ArgumentException">A value is out of range; the message says which.</exception>
    internal void Validate()
    {
        if (ReferenceWidth is < 1 or > MaxReference || ReferenceHeight is < 1 or > MaxReference)
            throw new ArgumentException($"The reference resolution goes from 1 to {MaxReference} pixels.");
        if (!(PixelsPerUnit > 0) || !float.IsFinite(PixelsPerUnit)) throw new ArgumentException("Pixels per unit must be positive.");
        if (TargetNode is not null && !Guid.TryParse(TargetNode, out _)) throw new ArgumentException($"'{TargetNode}' is not the ID of a node.");
        if (!Finite(Offset) || !Finite(BoundsMin) || !Finite(BoundsMax)) throw new ArgumentException("The camera's offset and bounds must be finite numbers.");
        if (!NotNegative(DeadZone.X) || !NotNegative(DeadZone.Y) || !NotNegative(LookAhead.X) || !NotNegative(LookAhead.Y))
            throw new ArgumentException("The dead zone and the look-ahead cannot be negative.");
        if (!NotNegative(LookAheadLimit) || !NotNegative(LookAheadSmoothing) || !NotNegative(Smoothing))
            throw new ArgumentException("The look-ahead limit and the smoothing times cannot be negative.");
        if (BoundsMax.X < BoundsMin.X || BoundsMax.Y < BoundsMin.Y) throw new ArgumentException("The bounds' maximum cannot be below their minimum.");

        static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
        static bool NotNegative(float value) => value >= 0 && float.IsFinite(value);
    }
}

/// <summary>How a pixel-perfect camera maps art pixels to a screen of a given size.</summary>
/// <param name="Scale">Screen pixels per art pixel, along each side.</param>
/// <param name="OrthographicSize">Half the height of the world the screen shows.</param>
/// <param name="Width">Width in art pixels of the picture an upscaling camera draws: even, and enough to cover the screen.</param>
/// <param name="Upscale">The picture is drawn at <paramref name="Width"/> by <paramref name="Height"/> and enlarged.</param>
internal readonly record struct PixelLayout(int Scale, float OrthographicSize, int Width, int Height, float PixelsPerUnit, bool Upscale)
{
    public static PixelLayout Fit(Camera2DSettings settings, Vector2 screen)
    {
        var (width, height) = (Math.Max(1, (int)screen.X), Math.Max(1, (int)screen.Y));
        var scale = Math.Max(1, Math.Min(width / settings.ReferenceWidth, height / settings.ReferenceHeight));
        return new(scale, height / (2f * scale * settings.PixelsPerUnit), Cover(width), Cover(height), settings.PixelsPerUnit, settings.Upscale && scale > 1);

        int Cover(int side) => 2 * ((side + 2 * scale - 1) / (2 * scale));
    }

    /// <summary>Where the enlarged picture starts on the screen, in pixels: at or before its first one, so both centres meet.</summary>
    public (int Left, int Top) Origin(int width, int height) => ((width - Width * Scale) >> 1, (height - Height * Scale) >> 1);
}
