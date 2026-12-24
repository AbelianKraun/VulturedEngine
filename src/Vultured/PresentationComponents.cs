using System.Numerics;

namespace Vultured;

/// <summary>A camera attached to the node's local -Z axis. A positive output size renders offscreen.</summary>
public sealed record CameraSettings
{
    /// <summary>
    /// This camera is the scene's view: <see cref="Scene.MainCamera"/> and the game window show what it sees. The first
    /// main camera in tree order wins; the others draw nothing. A camera that is not main draws into its own view.
    /// </summary>
    public bool Main { get; init; }
    public ProjectionMode Projection { get; init; }
    public float FieldOfView { get; init; } = MathF.PI / 3;
    public float OrthographicSize { get; init; } = 5;
    public float Near { get; init; } = 0.1f;
    public float Far { get; init; } = 100;
    public Vector4 Viewport { get; init; } = new(0, 0, 1, 1);
    public uint LayerMask { get; init; } = uint.MaxValue;
    public int Order { get; init; }
    public int OutputWidth { get; init; }
    public int OutputHeight { get; init; }
    public string? MonitorNode { get; init; }

    /// <summary>Validates authored settings and creates the view. Provide a texture for offscreen rendering.</summary>
    public View CreateView(ViewTexture? target = null)
    {
        if (!Enum.IsDefined(Projection) || !float.IsFinite(FieldOfView) || FieldOfView <= 0 || FieldOfView >= MathF.PI ||
            !float.IsFinite(OrthographicSize) || OrthographicSize <= 0 ||
            !float.IsFinite(Near) || !float.IsFinite(Far) || Near <= 0 || Far <= Near)
            throw new ArgumentException("Choose a valid projection, field of view, orthographic size and clipping range.");
        if ((OutputWidth == 0) != (OutputHeight == 0) || OutputWidth is < 0 or > 4096 || OutputHeight is < 0 or > 4096)
            throw new ArgumentException("Use two zero dimensions for a screen view or two dimensions between 1 and 4096 for a texture.");
        if (MonitorNode is not null && (OutputWidth == 0 || !Guid.TryParse(MonitorNode, out _)))
            throw new ArgumentException("A monitor needs a camera texture and a valid target node ID.");
        var viewport = new ViewportRect(Viewport.X, Viewport.Y, Viewport.Z, Viewport.W);
        return new View(new Camera
        {
            Projection = Projection, FieldOfView = FieldOfView, OrthographicSize = OrthographicSize,
            Near = Near, Far = Far, Viewport = viewport,
        }) { Viewport = viewport, Target = target, Order = Order, LayerMask = LayerMask };
    }

    /// <summary>Updates the camera from the node's world pose, including roll.</summary>
    public static void Follow(Camera camera, Node node)
    {
        var world = node.WorldMatrix;
        camera.Position = world.Translation;
        camera.Flat = node.Runtime.Camera2D;
        if (!Matrix4x4.Decompose(world, out _, out var rotation, out _)) return;
        camera.ViewBasis = (Vector3.Transform(-Vector3.UnitZ, rotation), Vector3.Transform(Vector3.UnitY, rotation));
    }
}

public sealed record WorldTextSettings
{
    public string Text { get; init; } = "Text";
    /// <summary>A key of the string tables (<see cref="Localization"/>) whose text takes the place of <see cref="Text"/> and follows the language of the game.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TextKey { get; init; }
    public TextAlign Alignment { get; init; }
    public WorldTextOrientation Orientation { get; init; }
    public float Size { get; init; } = 0.5f;
    public float ScreenSize { get; init; }
    public Vector4 Color { get; init; } = Vector4.One;
    public Vector4 OutlineColor { get; init; } = new(0, 0, 0, 1);
    public float OutlineWidth { get; init; }
    public Vector4 ShadowColor { get; init; }
    public Vector2 ShadowOffset { get; init; } = new(0.04f, 0.04f);
    public bool DrawOnTop { get; init; }

    public WorldText Create(Node node, WorldTextFont font) => new(node, font, Text)
    {
        Alignment = Alignment, Orientation = Orientation, Size = Size, ScreenSize = ScreenSize,
        Color = Color, OutlineColor = OutlineColor, OutlineWidth = OutlineWidth, ShadowColor = ShadowColor,
        ShadowOffset = ShadowOffset, DrawOnTop = DrawOnTop,
    };

}
