using System.Numerics;

namespace Vultured;

public enum ProjectionMode
{
    Perspective,

    /// <summary>Parallel projection; <see cref="Camera.OrthographicSize"/> sets how much it sees.</summary>
    Orthographic,
}

/// <summary>
/// A world point seen by a camera. <paramref name="Position"/> is in pixels or in 0..1 viewport units depending on
/// the method that made it, with the origin at the top-left and Y growing downwards, and is not clamped, so it can lie
/// outside the screen.
/// </summary>
/// <param name="Depth">Depth-buffer value: 0 on the near plane and 1 on the far plane, outside that range when clipped.</param>
/// <param name="ViewDistance">Distance along the camera's forward axis; negative behind the camera.</param>
public readonly record struct ProjectedPoint(Vector2 Position, float Depth, float ViewDistance)
{
    /// <summary>The point is at or behind the camera plane. For a perspective camera <see cref="Position"/> is then mirrored and should not be used.</summary>
    public bool Behind => ViewDistance <= 0;

    /// <summary>Between the near and far planes (<see cref="Depth"/> in 0..1) and in front of the camera.</summary>
    public bool InDepthRange => !Behind && Depth >= 0 && Depth <= 1;
}

/// <summary>
/// Camera in a right-handed, Y-up world. With yaw and pitch at zero it looks down -Z.
/// Angles are in radians.
/// </summary>
/// <remarks>
/// The conversion methods take the size of the whole render target in pixels, that is the framebuffer, not the window
/// in logical units: on a high-DPI display the two differ by the content scale (<c>Canvas2D.Scale</c>). Screen
/// points are pixels of that target with the origin at its top-left. Use <see cref="WindowToFramebuffer"/> to convert
/// mouse coordinates, which arrive in window units. Viewport points are 0..1 across the camera's own
/// <see cref="Viewport"/> rectangle, also top-left origin, so (0.5, 0.5) is always the centre of what this camera draws.
/// </remarks>
public sealed class Camera
{
    private const float MaxPitch = 89f * MathF.PI / 180f;

    // A camera made by a node's Camera component reads and writes that node: the pose is the node's world transform
    // and the lens is the component's settings, so the node stays the single source of the view.
    private readonly Node? _node;
    private Vector3 _position = new(0, 0, 3);
    private float _yaw;
    private float _pitch;
    private float _fieldOfView = MathF.PI / 3;
    private float _near = 0.1f;
    private float _far = 100f;
    private ProjectionMode _projection = ProjectionMode.Perspective;
    private float _orthographicSize = 5f;
    private ViewportRect _viewport = ViewportRect.Full;

    public Camera() { }

    internal Camera(Node node) => _node = node;

    /// <summary>The node whose Camera component this camera belongs to, or null for a free camera.</summary>
    public Node? Node => _node;

    private Camera2D? _flat;

    /// <summary>The Camera 2D that frames this camera's picture: its node's, or the one a view's camera follows.</summary>
    internal Camera2D? Flat
    {
        get => _node is null ? _flat : _node.Runtime.Camera2D;
        set => _flat = value;
    }

    /// <summary>The point the picture is taken from: <see cref="Position"/>, plus the pixel snap and the shake of a <see cref="Camera2D"/>.</summary>
    internal Vector3 Eye => Flat is { } flat ? Position + flat.ViewOffset : Position;

    /// <summary>Pixels per world unit of the grid that sprites stay on, or 0 without one.</summary>
    internal float PixelGrid { get => Flat?.Layout?.PixelsPerUnit ?? field; set; }

    /// <summary>Shows sprites with parallax where their nodes are, for a camera that edits the scene.</summary>
    internal bool IgnoresParallax { get; set; }

    /// <summary>What a sprite's parallax adds to its place in the picture of this camera.</summary>
    internal Vector3 ParallaxShift(SpriteSettings sprite) =>
        IgnoresParallax || sprite.Parallax == Vector2.One ? default : new(new Vector2(Eye.X, Eye.Y) * (Vector2.One - sprite.Parallax), 0);

    public Vector3 Position
    {
        get => _node?.WorldMatrix.Translation ?? _position;
        set
        {
            if (_node is null) _position = value;
            else _node.Transform.Position = _node.Parent is { } parent && Matrix4x4.Invert(parent.WorldMatrix, out var inverse)
                ? Vector3.Transform(value, inverse) : value;
        }
    }

    public float Yaw
    {
        get => _node is null ? _yaw : CachedPose() is { } pose ? pose.Yaw : YawOf(Forward);
        set
        {
            if (_node is null) _yaw = value;
            else Orient(value, Pitch);
        }
    }

    public float Pitch
    {
        get => _node is null ? _pitch : CachedPose() is { } pose ? pose.Pitch : MathF.Asin(Math.Clamp(Forward.Y, -1, 1));
        set
        {
            var pitch = Math.Clamp(value, -MaxPitch, MaxPitch);
            if (_node is null) _pitch = pitch;
            else Orient(Yaw, pitch);
        }
    }

    public float FieldOfView
    {
        get => _node is null ? _fieldOfView : Lens.FieldOfView;
        set
        {
            if (_node is null) _fieldOfView = value;
            else Lens = Lens with { FieldOfView = value };
        }
    }

    public float Near
    {
        get => _node is null ? _near : Lens.Near;
        set
        {
            if (_node is null) _near = value;
            else Lens = Lens with { Near = value };
        }
    }

    public float Far
    {
        get => _node is null ? _far : Lens.Far;
        set
        {
            if (_node is null) _far = value;
            else Lens = Lens with { Far = value };
        }
    }

    public ProjectionMode Projection
    {
        get => _node is null ? _projection : Lens.Projection;
        set
        {
            if (_node is null) _projection = value;
            else Lens = Lens with { Projection = value };
        }
    }

    /// <summary>Half the height of the view volume in world units when <see cref="Projection"/> is orthographic; the width follows the aspect ratio. A pixel-perfect <see cref="Camera2D"/> chooses it while it is on.</summary>
    public float OrthographicSize
    {
        get => Flat?.Layout?.OrthographicSize ?? (_node is null ? _orthographicSize : Lens.OrthographicSize);
        set
        {
            if (_node is null) _orthographicSize = value;
            else Lens = Lens with { OrthographicSize = value };
        }
    }

    /// <summary>Where on the render target this camera draws. Conversions honour it, so a split-screen camera maps its own half.</summary>
    public ViewportRect Viewport
    {
        get => _node is null ? _viewport : new ViewportRect(Lens.Viewport.X, Lens.Viewport.Y, Lens.Viewport.Z, Lens.Viewport.W);
        set
        {
            if (_node is null) _viewport = value;
            else Lens = Lens with { Viewport = new Vector4(value.X, value.Y, value.Width, value.Height) };
        }
    }

    private CameraSettings Lens
    {
        get => _node!.Components?.Camera ?? new();
        set => _node!.Components = (_node.Components ?? new()) with { Camera = value };
    }

    private (Vector3 Forward, Vector3 Up)? _viewBasis;

    internal (Vector3 Forward, Vector3 Up)? ViewBasis
    {
        get
        {
            if (_node is null) return _viewBasis;
            // Aimed through Yaw, Pitch or LookAt and not rotated since: the free-camera formulas give the same view
            // without the rounding of a round trip through the node's quaternion.
            if (CachedPose() is not null) return null;
            var world = _node.WorldMatrix;
            var right = new Vector3(world.M11, world.M12, world.M13);
            // No roll: the free-camera view (looking along the node's forward with world up) is the same view.
            if (MathF.Abs(right.Y) < 1e-6f * right.Length()) return null;
            var up = new Vector3(world.M21, world.M22, world.M23);
            return (LightGather.Forward(world), up.LengthSquared() > 1e-12f ? Vector3.Normalize(up) : Vector3.UnitY);
        }
        set
        {
            if (_node is not null) throw new InvalidOperationException("A component camera follows its node; rotate the node instead.");
            _viewBasis = value;
        }
    }

    public Vector3 Forward => _node is not null && CachedPose() is null ? LightGather.Forward(_node.WorldMatrix) : ViewBasis?.Forward ?? new Vector3(
        MathF.Sin(Yaw) * MathF.Cos(Pitch),
        MathF.Sin(Pitch),
        -MathF.Cos(Yaw) * MathF.Cos(Pitch));

    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, ViewBasis?.Up ?? Vector3.UnitY));

    public Vector3 Up => Vector3.Cross(Right, Forward);

    public void LookAt(Vector3 target)
    {
        var direction = Vector3.Normalize(target - Position);
        var pitch = MathF.Asin(Math.Clamp(direction.Y, -1, 1));
        // Straight up and down have no heading; -0 would turn the picture around.
        var yaw = new Vector2(direction.X, direction.Z).Length() < 1e-5f ? 0 : YawOf(direction);
        if (_node is null)
        {
            Pitch = pitch;
            _yaw = yaw;
        }
        else Orient(yaw, Math.Clamp(pitch, -MaxPitch, MaxPitch));
    }

    /// <summary>
    /// The rotation that turns the rest direction (-Z) to <paramref name="yaw"/> and <paramref name="pitch"/>, in the
    /// convention of <see cref="Yaw"/> and <see cref="Pitch"/>; assign it to a camera node's transform.
    /// </summary>
    public static Quaternion Orientation(float yaw, float pitch) => Quaternion.CreateFromYawPitchRoll(-yaw, pitch, 0);

    private static float YawOf(Vector3 forward) => MathF.Atan2(forward.X, -forward.Z);

    private void Orient(float yaw, float pitch)
    {
        var world = Orientation(yaw, pitch);
        var parentWorld = _node!.Parent?.WorldMatrix ?? Matrix4x4.Identity;
        var local = Matrix4x4.Decompose(parentWorld, out _, out var parentRotation, out _)
            ? Quaternion.Normalize(Quaternion.Inverse(parentRotation) * world) : world;
        _node.Transform.Rotation = local;
        _pose = (local, parentWorld, yaw, pitch);
    }

    // The yaw and pitch last given to a component camera, with the node rotation they produced.
    private (Quaternion Local, Matrix4x4 Parent, float Yaw, float Pitch)? _pose;

    private (float Yaw, float Pitch)? CachedPose() =>
        _pose is { } pose && _node!.Transform.Rotation == pose.Local && (_node.Parent?.WorldMatrix ?? Matrix4x4.Identity) == pose.Parent
            ? (pose.Yaw, pose.Pitch) : null;

    public Matrix4x4 ViewMatrix => ViewBasis is { } basis
        ? Matrix4x4.CreateLookTo(Eye, basis.Forward, basis.Up)
        : Matrix4x4.CreateLookAt(Eye, Eye + Forward, Vector3.UnitY);

    public Matrix4x4 ProjectionMatrix(float aspectRatio)
    {
        var projection = Projection == ProjectionMode.Orthographic
            ? Matrix4x4.CreateOrthographic(2 * OrthographicSize * aspectRatio, 2 * OrthographicSize, Near, Far)
            : Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, aspectRatio, Near, Far);
        projection.M22 = -projection.M22; // Vulkan clip space has Y pointing down.
        return projection;
    }

    public Matrix4x4 ViewProjection(float aspectRatio) => ViewMatrix * ProjectionMatrix(aspectRatio);

    internal Matrix4x4 ViewProjection(float aspectRatio, Vector3 position) =>
        Matrix4x4.CreateLookTo(position, Forward, ViewBasis?.Up ?? Vector3.UnitY) * ProjectionMatrix(aspectRatio);

    /// <summary>View-projection for a render target of <paramref name="screenSize"/> pixels, using the aspect ratio of <see cref="Viewport"/>.</summary>
    public Matrix4x4 ViewProjection(Vector2 screenSize) => ViewProjection(AspectRatio(screenSize));

    /// <summary>Width over height of the viewport rectangle on a target of <paramref name="screenSize"/> pixels.</summary>
    public float AspectRatio(Vector2 screenSize)
    {
        var width = screenSize.X * Viewport.Width;
        var height = screenSize.Y * Viewport.Height;
        return width > 0 && height > 0 ? width / height : 1f;
    }

    public Frustum GetFrustum(Vector2 screenSize) => new(ViewProjection(screenSize));

    /// <summary>Converts a point in window units (what the windowing system reports for the mouse) to framebuffer pixels.</summary>
    public static Vector2 WindowToFramebuffer(Vector2 windowPoint, Vector2 windowSize, Vector2 framebufferSize) =>
        windowPoint * (framebufferSize / windowSize);

    // ---- Screen and viewport mapping ------------------------------------------------------------------------

    /// <summary>Framebuffer pixels to 0..1 across the camera's viewport rectangle.</summary>
    public Vector2 ScreenToViewport(Vector2 screenPoint, Vector2 screenSize)
    {
        var rect = Viewport;
        return new Vector2(
            (screenPoint.X / screenSize.X - rect.X) / rect.Width,
            (screenPoint.Y / screenSize.Y - rect.Y) / rect.Height);
    }

    /// <summary>0..1 across the camera's viewport rectangle to framebuffer pixels.</summary>
    public Vector2 ViewportToScreen(Vector2 viewportPoint, Vector2 screenSize)
    {
        var rect = Viewport;
        return new Vector2(
            (rect.X + viewportPoint.X * rect.Width) * screenSize.X,
            (rect.Y + viewportPoint.Y * rect.Height) * screenSize.Y);
    }

    /// <summary>Whether a framebuffer pixel falls inside this camera's viewport rectangle; use it to pick the camera under the mouse.</summary>
    public bool ContainsScreenPoint(Vector2 screenPoint, Vector2 screenSize) =>
        Viewport.Contains(screenPoint / screenSize);

    // ---- Screen to world -----------------------------------------------------------------------------------

    /// <summary>
    /// The ray under a framebuffer pixel. It starts on the near plane, like Unity's, and its direction has unit length.
    /// </summary>
    public Ray ScreenPointToRay(Vector2 screenPoint, Vector2 screenSize) =>
        ViewportPointToRay(ScreenToViewport(screenPoint, screenSize), screenSize);

    public Ray ViewportPointToRay(Vector2 viewportPoint, Vector2 screenSize)
    {
        var (offset, forward) = ViewOffset(viewportPoint, screenSize);
        if (Projection == ProjectionMode.Orthographic)
            return new Ray(Eye + offset + forward * Near, forward);

        var direction = Vector3.Normalize(forward + offset);
        return new Ray(Eye + direction * (Near / Vector3.Dot(direction, forward)), direction);
    }

    /// <summary>
    /// The point <paramref name="distance"/> in front of the camera plane (measured along <see cref="Forward"/>,
    /// not along the ray) that appears under a framebuffer pixel.
    /// </summary>
    public Vector3 ScreenToWorldPoint(Vector2 screenPoint, float distance, Vector2 screenSize) =>
        ViewportToWorldPoint(ScreenToViewport(screenPoint, screenSize), distance, screenSize);

    public Vector3 ViewportToWorldPoint(Vector2 viewportPoint, float distance, Vector2 screenSize)
    {
        var (offset, forward) = ViewOffset(viewportPoint, screenSize);
        return Projection == ProjectionMode.Orthographic
            ? Eye + forward * distance + offset
            : Eye + (forward + offset) * distance;
    }

    /// <summary>Where the ray under a framebuffer pixel meets a plane; false when it is parallel to it or the plane lies behind.</summary>
    public bool ScreenPointToPlane(Vector2 screenPoint, Vector2 screenSize, in Plane plane, out Vector3 worldPoint)
    {
        var ray = ScreenPointToRay(screenPoint, screenSize);
        if (ray.Intersects(plane, out var t))
        {
            worldPoint = ray.GetPoint(t);
            return true;
        }
        worldPoint = default;
        return false;
    }

    // ---- World to screen -----------------------------------------------------------------------------------

    /// <summary>The framebuffer pixel a world point lands on, with its depth. Check <see cref="ProjectedPoint.Behind"/> before using the position.</summary>
    public ProjectedPoint WorldToScreenPoint(Vector3 world, Vector2 screenSize)
    {
        var viewport = WorldToViewportPoint(world, screenSize);
        return viewport with { Position = ViewportToScreen(viewport.Position, screenSize) };
    }

    /// <summary>The 0..1 position across this camera's viewport rectangle a world point lands on.</summary>
    public ProjectedPoint WorldToViewportPoint(Vector3 world, Vector2 screenSize)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), ViewProjection(screenSize));
        var w = MathF.Abs(clip.W) < 1e-9f ? 1e-9f : clip.W;
        var position = new Vector2(clip.X / w * 0.5f + 0.5f, clip.Y / w * 0.5f + 0.5f);
        return new ProjectedPoint(position, clip.Z / w, Vector3.Dot(world - Position, Forward));
    }

    // ---- Frustum -----------------------------------------------------------------------------------------------

    /// <summary>Height of the visible slice at <paramref name="distance"/> in front of the camera.</summary>
    public float FrustumHeightAt(float distance) =>
        Projection == ProjectionMode.Orthographic ? 2 * OrthographicSize : 2 * distance * MathF.Tan(FieldOfView * 0.5f);

    /// <summary>
    /// The four corners of the visible slice at <paramref name="distance"/> (along the forward axis), in world space:
    /// top-left, top-right, bottom-right, bottom-left as seen from the camera.
    /// </summary>
    public void GetFrustumCorners(float distance, Vector2 screenSize, Span<Vector3> corners)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(corners.Length, 4);
        corners[0] = ViewportToWorldPoint(new Vector2(0, 0), distance, screenSize);
        corners[1] = ViewportToWorldPoint(new Vector2(1, 0), distance, screenSize);
        corners[2] = ViewportToWorldPoint(new Vector2(1, 1), distance, screenSize);
        corners[3] = ViewportToWorldPoint(new Vector2(0, 1), distance, screenSize);
    }

    /// <summary>Offset in the camera plane for a viewport point (scaled to one unit of distance for a perspective camera) and the forward axis.</summary>
    private (Vector3 Offset, Vector3 Forward) ViewOffset(Vector2 viewportPoint, Vector2 screenSize)
    {
        var forward = Forward;
        var right = Right;
        var up = Vector3.Cross(right, forward);
        var ndcX = viewportPoint.X * 2 - 1;
        var ndcY = viewportPoint.Y * 2 - 1;
        var halfHeight = Projection == ProjectionMode.Orthographic ? OrthographicSize : MathF.Tan(FieldOfView * 0.5f);
        var halfWidth = halfHeight * AspectRatio(screenSize);
        // Vulkan's Y points down the screen, so a larger ndcY moves along -up.
        return (right * (ndcX * halfWidth) - up * (ndcY * halfHeight), forward);
    }
}
