using System.Numerics;

namespace Vultured.Physics;

public enum ColliderGizmoMode { Move, Resize, Rotate }

public enum ColliderGizmoHandle
{
    MoveX, MoveY, MoveZ, ExtentX, ExtentY, ExtentZ, Radius, HalfHeight, RotateX, RotateY, RotateZ,
}

/// <summary>World-space handles for a collider pose. Drawing and picking use the same segments.</summary>
public sealed class ColliderGizmo
{
    private readonly record struct Segment(ColliderGizmoHandle Handle, Vector3 From, Vector3 To);

    private static readonly Vector4[] AxisColors = [new(1, 0.26f, 0.31f, 1), new(0.38f, 1, 0.35f, 1), new(0.34f, 0.65f, 1, 1)];
    private readonly List<Segment> _segments = [];
    private readonly Dictionary<ColliderGizmoHandle, Vector3> _axes = [];
    private readonly Camera _camera;
    private readonly Vector2 _size;
    private readonly Vector3 _center;

    public ColliderGizmo(Camera camera, Vector2 size, ColliderShape shape, Vector3 center, Quaternion rotation,
        Quaternion bodyRotation, ColliderGizmoMode mode)
    {
        _camera = camera;
        _size = size;
        _center = center;
        if (size.X <= 0 || size.Y <= 0) return;
        var origin = camera.WorldToScreenPoint(center, size);
        if (!origin.InDepthRange) return;
        var view = camera.Projection == ProjectionMode.Orthographic ? camera.Forward : Vector3.Normalize(center - camera.Position);
        var pixel = camera.FrustumHeightAt(origin.ViewDistance) / (size.Y * camera.Viewport.Height);
        var padding = 24 * pixel;

        if (mode == ColliderGizmoMode.Resize)
        {
            switch (shape)
            {
                case ColliderShape.Box box:
                    for (var i = 0; i < 3; i++)
                        AddAxis(ColliderGizmoHandle.ExtentX + i, Axis(i, rotation), box.Size[i] / 2, padding, pixel, view);
                    break;
                case ColliderShape.Sphere sphere:
                    AddAxis(ColliderGizmoHandle.Radius, camera.Right, sphere.Radius, padding, pixel, view);
                    break;
                case ColliderShape.Capsule capsule:
                    var up = Axis(1, rotation);
                    var radial = Vector3.Cross(up, view);
                    radial = radial.LengthSquared() < 0.001f ? camera.Right : Vector3.Normalize(radial);
                    AddAxis(ColliderGizmoHandle.Radius, radial, capsule.Radius, padding, pixel, view);
                    AddAxis(ColliderGizmoHandle.HalfHeight, up, MathF.Max(capsule.Radius, capsule.Height / 2), padding, pixel, view);
                    break;
            }
            return;
        }

        var reach = MathF.Max(56 * pixel, BoundingRadius(shape) + padding);
        for (var i = 0; i < 3; i++)
        {
            if (mode == ColliderGizmoMode.Move)
                AddAxis(ColliderGizmoHandle.MoveX + i, Axis(i, bodyRotation), 0, reach, pixel, view);
            else
                AddRing(ColliderGizmoHandle.RotateX + i, Axis(i, rotation), Axis((i + 1) % 3, rotation), reach, view);
        }
    }

    private static Vector3 Axis(int index, Quaternion rotation)
    {
        var axis = Vector3.Zero;
        axis[index] = 1;
        return Vector3.Transform(axis, rotation);
    }

    private static float BoundingRadius(ColliderShape shape) => shape switch
    {
        ColliderShape.Box box => box.Size.Length() / 2,
        ColliderShape.Sphere sphere => sphere.Radius,
        ColliderShape.Capsule capsule => MathF.Max(capsule.Height / 2, capsule.Radius),
        ColliderShape.Convex convex => MeshRadius(convex.Mesh),
        ColliderShape.TriangleMesh triangles => MeshRadius(triangles.Mesh),
        _ => 0,
    };

    private static float MeshRadius(MeshData mesh) =>
        MathF.Sqrt(mesh.Vertices.Select(vertex => vertex.Position.LengthSquared()).DefaultIfEmpty().Max());

    private void AddAxis(ColliderGizmoHandle handle, Vector3 axis, float extent, float reach, float pixel, Vector3 view)
    {
        if (MathF.Abs(Vector3.Dot(axis, view)) > 0.985f) return;
        // Put each handle on the camera-facing end of its axis.
        if (Vector3.Dot(axis, view) > 0) axis = -axis;
        _axes.Add(handle, axis);
        var end = _center + axis * (extent + reach);
        var start = _center + axis * (extent + reach * 0.25f);
        Add(handle, start, end);

        var right = _camera.Right * (5 * pixel);
        var up = _camera.Up * (5 * pixel);
        if (handle <= ColliderGizmoHandle.MoveZ)
        {
            var side = Vector3.Normalize(Vector3.Cross(view, axis)) * (5 * pixel);
            var tail = end - axis * (13 * pixel);
            Add(handle, end, tail + side);
            Add(handle, end, tail - side);
            return;
        }

        Add(handle, end - right - up, end + right - up);
        Add(handle, end + right - up, end + right + up);
        Add(handle, end + right + up, end - right + up);
        Add(handle, end - right + up, end - right - up);
    }

    private void AddRing(ColliderGizmoHandle handle, Vector3 axis, Vector3 start, float radius, Vector3 view)
    {
        if (MathF.Abs(Vector3.Dot(axis, view)) < 0.12f) return;
        _axes.Add(handle, axis);
        var u = start * radius;
        var v = Vector3.Cross(axis, u);
        var previous = _center + u;
        const int steps = 64;
        for (var i = 1; i <= steps; i++)
        {
            var (sin, cos) = MathF.SinCos(i * MathF.Tau / steps);
            var current = _center + u * cos + v * sin;
            Add(handle, previous, current);
            previous = current;
        }
    }

    private void Add(ColliderGizmoHandle handle, Vector3 from, Vector3 to) => _segments.Add(new(handle, from, to));

    /// <summary>Finds the closest visible handle to a viewport ray, with a tolerance in framebuffer pixels.</summary>
    public ColliderGizmoHandle? Pick(Ray ray, float tolerance = 8)
    {
        if (_segments.Count == 0) return null;
        var pointer = _camera.WorldToScreenPoint(ray.GetPoint(1), _size).Position;
        ColliderGizmoHandle? hit = null;
        var nearest = tolerance * tolerance;
        foreach (var segment in _segments)
        {
            var a = _camera.WorldToScreenPoint(segment.From, _size);
            var b = _camera.WorldToScreenPoint(segment.To, _size);
            if (!a.InDepthRange || !b.InDepthRange) continue;
            var span = b.Position - a.Position;
            var length = span.LengthSquared();
            if (length < 0.001f) continue;
            var t = Math.Clamp(Vector2.Dot(pointer - a.Position, span) / length, 0, 1);
            var distance = Vector2.DistanceSquared(pointer, a.Position + span * t);
            if (distance >= nearest) continue;
            nearest = distance;
            hit = segment.Handle;
        }
        return hit;
    }

    public ColliderGizmoDrag? BeginDrag(ColliderGizmoHandle handle, Ray ray) =>
        _axes.TryGetValue(handle, out var axis) ? ColliderGizmoDrag.Start(handle, _center, axis, ray) : null;

    public void Draw(ColliderGizmoHandle? highlight = null)
    {
        foreach (var segment in _segments)
        {
            var color = segment.Handle switch
            {
                ColliderGizmoHandle.Radius => DebugColors.Cyan,
                ColliderGizmoHandle.HalfHeight => DebugColors.Green,
                >= ColliderGizmoHandle.RotateX => AxisColors[(int)(segment.Handle - ColliderGizmoHandle.RotateX)],
                _ => AxisColors[(int)segment.Handle % 3],
            };
            DebugDraw.OverlayLine(segment.From, segment.To, segment.Handle == highlight ? DebugColors.Yellow : color);
        }
    }
}

/// <summary>A drag holds its initial world frame so a moving body's simulation cannot feed back into pointer motion.</summary>
public sealed class ColliderGizmoDrag
{
    private readonly Plane _plane;
    private readonly Vector3 _center;
    private readonly Vector3 _start;

    private ColliderGizmoDrag(ColliderGizmoHandle handle, Vector3 axis, Vector3 center, Plane plane, Vector3 start)
        => (Handle, Axis, _center, _plane, _start) = (handle, axis, center, plane, start);

    public ColliderGizmoHandle Handle { get; }
    public Vector3 Axis { get; }
    public bool IsMove => Handle <= ColliderGizmoHandle.MoveZ;
    public bool IsRotation => Handle >= ColliderGizmoHandle.RotateX;

    internal static ColliderGizmoDrag? Start(ColliderGizmoHandle handle, Vector3 center, Vector3 axis, Ray ray)
    {
        var rotating = handle >= ColliderGizmoHandle.RotateX;
        var normal = rotating ? axis : ray.Direction - axis * Vector3.Dot(ray.Direction, axis);
        if (normal.LengthSquared() < 0.001f) return null;
        normal = Vector3.Normalize(normal);
        var plane = new Plane(normal, -Vector3.Dot(normal, center));
        if (!Intersect(ray, plane, out var point) || (rotating && Vector3.DistanceSquared(point, center) < 1e-8f))
            return null;
        return new(handle, axis, center, plane, point);
    }

    /// <summary>Returns absolute displacement in world units or a signed rotation in radians.</summary>
    public bool TryDelta(Ray ray, out float delta)
    {
        delta = 0;
        if (!Intersect(ray, _plane, out var point)) return false;
        if (IsRotation)
        {
            var a = _start - _center;
            var b = point - _center;
            if (b.LengthSquared() < 1e-8f) return false;
            delta = MathF.Atan2(Vector3.Dot(Axis, Vector3.Cross(a, b)), Vector3.Dot(a, b));
        }
        else delta = Vector3.Dot(point - _start, Axis);
        return float.IsFinite(delta);
    }

    private static bool Intersect(Ray ray, Plane plane, out Vector3 point)
    {
        point = default;
        if (MathF.Abs(Vector3.Dot(plane.Normal, ray.Direction)) < 0.001f || !ray.Intersects(plane, out var distance))
            return false;
        point = ray.GetPoint(distance);
        return true;
    }

    public Vector3 LocalTranslation(Quaternion bodyRotation, float delta) =>
        Vector3.Transform(Axis * delta, Quaternion.Conjugate(bodyRotation));

    public Quaternion LocalRotation(Quaternion bodyRotation, Quaternion initial, float radians) =>
        Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Transform(Axis, Quaternion.Conjugate(bodyRotation)), radians) * initial);

    /// <summary>Resizes one half-extent, radius, or capsule half-height between hemisphere centres.</summary>
    public ColliderShape Resize(ColliderShape initial, float delta)
    {
        const float minimum = 0.001f;
        return (Handle, initial) switch
        {
            (>= ColliderGizmoHandle.ExtentX and <= ColliderGizmoHandle.ExtentZ, ColliderShape.Box box) =>
                new ColliderShape.Box(BoxSize(box.Size, (int)(Handle - ColliderGizmoHandle.ExtentX), delta, minimum)),
            (ColliderGizmoHandle.Radius, ColliderShape.Sphere sphere) => new ColliderShape.Sphere(MathF.Max(minimum, sphere.Radius + delta)),
            (ColliderGizmoHandle.Radius, ColliderShape.Capsule capsule) => CapsuleWithRadius(capsule, MathF.Max(minimum, capsule.Radius + delta)),
            (ColliderGizmoHandle.HalfHeight, ColliderShape.Capsule capsule) =>
                capsule with { Height = MathF.Max(2 * capsule.Radius, capsule.Height + 2 * delta) },
            _ => initial,
        };
    }

    private static Vector3 BoxSize(Vector3 size, int axis, float delta, float minimum)
    {
        size[axis] = MathF.Max(minimum, size[axis] + 2 * delta);
        return size;
    }

    private static ColliderShape.Capsule CapsuleWithRadius(ColliderShape.Capsule capsule, float radius) =>
        new(radius, 2 * radius + MathF.Max(0, capsule.Height - 2 * capsule.Radius));
}
