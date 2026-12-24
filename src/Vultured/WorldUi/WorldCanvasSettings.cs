using System.Numerics;

namespace Vultured;

/// <summary>What a World canvas is drawn on.</summary>
public enum WorldCanvasSurface
{
    /// <summary>A rectangle of <see cref="WorldCanvasSettings.Width"/> by <see cref="WorldCanvasSettings.Height"/> around the node, which faces the node's +Z.</summary>
    Quad,
    /// <summary>The node's own mesh, in place of its material. The mesh's UVs from 0 to 1 span the canvas, V down.</summary>
    Mesh,
}

/// <summary>How a World canvas takes light.</summary>
public enum WorldCanvasShading
{
    /// <summary>Glows by itself, as a screen does. The scene still reflects in it, by <see cref="WorldCanvasSettings.Roughness"/>.</summary>
    Emissive,
    /// <summary>Lit by the scene, as a printed sign is.</summary>
    Lit,
}

/// <summary>
/// The World canvas component: a game GUI on an object in the scene, such as a computer screen, a keypad or a sign. The
/// Widget components below the node go on it, or a script fills <see cref="WorldCanvas.Gui"/>. <c>App.GetWorldCanvas(node)</c>
/// is its runtime half and <see cref="WorldUi"/> decides which canvas the player's input goes to.
/// </summary>
public sealed record WorldCanvasSettings
{
    public const int MaxPixels = 4096;

    public WorldCanvasSurface Surface { get; init; }

    /// <summary>Width of the quad in node units, along its curve.</summary>
    public float Width { get; init; } = 1.6f;
    /// <summary>Height of the quad in node units.</summary>
    public float Height { get; init; } = 0.9f;
    /// <summary>Degrees the quad bends around its vertical axis: positive ones towards the viewer, as a curved monitor, negative ones away, as a pillar.</summary>
    public float Curvature { get; init; }

    /// <summary>Width of the texture the GUI is drawn into. Keep the proportions of the surface, or the text is stretched.</summary>
    public int PixelWidth { get; init; } = 1024;
    public int PixelHeight { get; init; } = 576;
    /// <summary>Pixels per GUI unit. The GUI is <see cref="PixelWidth"/> / Scale units wide, so 2 makes everything twice as large.</summary>
    public float Scale { get; init; } = 1;

    public WorldCanvasShading Shading { get; init; }
    /// <summary>Strength of the light an emissive canvas gives off. Above 1 it blooms.</summary>
    public float Brightness { get; init; } = 1;
    /// <summary>sRGB colour behind the widgets. An alpha below 1 lets the scene show through, as in a hologram.</summary>
    public Vector4 Background { get; init; } = new(0.035f, 0.045f, 0.06f, 1);
    public float Roughness { get; init; } = 0.35f;

    /// <summary>Takes the player's pointer and keys. Off, it only shows.</summary>
    public bool Interactive { get; init; } = true;
    /// <summary>How far from the camera, or from the node a ray starts at, the canvas can be used, in metres.</summary>
    public float Reach { get; init; } = 3;
    /// <summary>Layers whose meshes in front of the canvas keep the pointer off it. Leave out the layer of glass or of the player's own body.</summary>
    public uint BlockedBy { get; init; } = uint.MaxValue;
    /// <summary>Name of a button of the input actions that presses what the crosshair or cursor is on, besides the left mouse button and a finger.</summary>
    public string? PressAction { get; init; }
    /// <summary>A press on the canvas locks it (<see cref="WorldCanvas.Lock"/>): keys and gamepad then work the canvas until Escape or B.</summary>
    public bool LockOnPress { get; init; }
    /// <summary>Draws a dot where the pointer is, for games without a crosshair.</summary>
    public bool ShowPointer { get; init; }

    /// <summary>Metres from the camera past which the canvas keeps its last picture. 0 has no limit.</summary>
    public float UpdateDistance { get; init; } = 30;

    public void Validate()
    {
        if (!Enum.IsDefined(Surface) || !Enum.IsDefined(Shading)) throw new ArgumentException("Choose a valid surface and shading for the world canvas.");
        if (!Positive(Width) || !Positive(Height)) throw new ArgumentException("The world canvas needs a positive width and height.");
        if (!(Curvature is >= -330 and <= 330)) throw new ArgumentException("The curvature of a world canvas must be from -330 to 330 degrees.");
        if (PixelWidth is < 16 or > MaxPixels || PixelHeight is < 16 or > MaxPixels)
            throw new ArgumentException($"The resolution of a world canvas must be from 16 to {MaxPixels} pixels on each side.");
        if (!(Scale is >= 0.1f and <= 16)) throw new ArgumentException("The scale of a world canvas must be from 0.1 to 16 pixels per unit.");
        if (!(Brightness >= 0) || !float.IsFinite(Brightness)) throw new ArgumentException("The brightness of a world canvas must not be negative.");
        if (!float.IsFinite(Background.LengthSquared())) throw new ArgumentException("The background of a world canvas must be finite.");
        if (!(Roughness is >= 0 and <= 1)) throw new ArgumentException("The roughness of a world canvas must be from 0 to 1.");
        if (!Positive(Reach)) throw new ArgumentException("The reach of a world canvas must be positive.");
        if (!(UpdateDistance >= 0) || !float.IsFinite(UpdateDistance)) throw new ArgumentException("The update distance of a world canvas must not be negative.");
    }

    private static bool Positive(float value) => value > 0 && float.IsFinite(value);
}
