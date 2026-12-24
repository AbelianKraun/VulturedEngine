using System.Numerics;

namespace Vultured;

/// <summary>Multiline text anchored to a node and drawn in the HDR scene.</summary>
public sealed class WorldText(Node node, WorldTextFont font, string text)
{
    private readonly TextBlock _layout = new();
    private string? _laidOutText;
    private TextAlign _laidOutAlignment;
    private int _laidOutVersion;

    public Node Node { get; } = node;
    public WorldTextFont Font { get; } = font;
    public string Text { get; set; } = text;
    /// <summary>The key of <see cref="Text"/> in the string tables, for a host that has no other list of them.</summary>
    internal string? Key { get; set; }
    public TextAlign Alignment { get; set; }
    public WorldTextOrientation Orientation { get; set; }
    public bool Visible { get; set; } = true;
    public bool DrawOnTop { get; set; }

    /// <summary>Nominal font height in metres, before the node's scale for plane text.</summary>
    public float Size { get; set; } = 1f;

    /// <summary>When positive, a billboard uses this nominal height in framebuffer pixels instead of <see cref="Size"/>.</summary>
    public float ScreenSize { get; set; }

    /// <summary>Linear RGBA fill colour.</summary>
    public Vector4 Color { get; set; } = Vector4.One;
    public Vector4 OutlineColor { get; set; } = new(0, 0, 0, 1);
    public Vector4 ShadowColor { get; set; }

    /// <summary>Outline thickness as a fraction of the nominal size, clamped to 1/16.</summary>
    public float OutlineWidth { get; set; }

    /// <summary>Shadow offset in fractions of the nominal size, right and down. Each axis is clamped to ±1/16.</summary>
    public Vector2 ShadowOffset { get; set; } = new(0.04f, 0.04f);

    internal TextBlock Layout()
    {
        if (_laidOutText != Text || _laidOutAlignment != Alignment || _laidOutVersion != Font.Version)
        {
            TextLayout.Layout(_layout, Font, Text, 1f, align: Alignment);
            _laidOutText = Text;
            _laidOutAlignment = Alignment;
            _laidOutVersion = Font.Version;
        }
        return _layout;
    }

    internal float AnchorX(float width) => Alignment switch
    {
        TextAlign.Center => width / 2,
        TextAlign.Right => width,
        _ => 0,
    };

    internal bool IsVisible()
    {
        if (!Visible) return false;
        for (Node? node = Node; node is not null; node = node.Parent)
            if (!node.Visible) return false;
        return true;
    }
}

internal readonly record struct WorldTextBasis(Vector3 Origin, Vector3 Right, Vector3 Down)
{
    public Vector3 At(float x, float y) => Origin + x * Right + y * Down;

    public static WorldTextBasis Create(in Matrix4x4 world, Camera camera, WorldTextOrientation orientation,
        float size, float screenSize, uint viewportHeight)
    {
        if (orientation == WorldTextOrientation.Plane)
            return new(world.Translation, Vector3.TransformNormal(Vector3.UnitX * size, world),
                Vector3.TransformNormal(-Vector3.UnitY * size, world));

        var forward = camera.Forward;
        var right = camera.Right;
        if (screenSize > 0)
        {
            var depth = Vector3.Dot(world.Translation - camera.Position, forward);
            size = screenSize * 2 * MathF.Max(0, depth) * MathF.Tan(camera.FieldOfView / 2) / viewportHeight;
        }
        return new(world.Translation, right * size, Vector3.Cross(forward, right) * size);
    }
}
