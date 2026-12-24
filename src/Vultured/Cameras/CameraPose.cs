using System.Numerics;

namespace Vultured;

/// <summary>Where a camera stands, where it looks and through which lens.</summary>
public readonly record struct CameraPose(Vector3 Position, Quaternion Rotation)
{
    public ProjectionMode Projection { get; init; }
    public float FieldOfView { get; init; } = MathF.PI / 3;
    public float OrthographicSize { get; init; } = 5;
    public float Near { get; init; } = 0.1f;
    public float Far { get; init; } = 100;

    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);

    /// <summary>
    /// Between <paramref name="from"/> (0) and <paramref name="to"/> (1). Curves that overshoot give weights outside that
    /// range, which move the camera past its end and leave the lens at it. The projection is that of <paramref name="to"/>.
    /// </summary>
    public static CameraPose Blend(in CameraPose from, in CameraPose to, float weight)
    {
        var lens = Math.Clamp(weight, 0, 1);
        return to with
        {
            Position = Vector3.Lerp(from.Position, to.Position, weight),
            Rotation = Quaternion.Normalize(Quaternion.Slerp(from.Rotation, to.Rotation, weight)),
            FieldOfView = float.Lerp(from.FieldOfView, to.FieldOfView, lens),
            OrthographicSize = float.Lerp(from.OrthographicSize, to.OrthographicSize, lens),
            Near = float.Lerp(from.Near, to.Near, lens),
            Far = float.Lerp(from.Far, to.Far, lens),
        };
    }

    internal static CameraPose Of(Camera camera)
    {
        var up = camera.Up;
        return new(camera.Position, Transform.LookRotation(camera.Forward, up))
        {
            Projection = camera.Projection, FieldOfView = camera.FieldOfView, OrthographicSize = camera.OrthographicSize, Near = camera.Near, Far = camera.Far,
        };
    }

    /// <summary>Moves a node's world position and rotation here and keeps its scale. A parent flattened to nothing leaves it where it is.</summary>
    internal void Place(Node node)
    {
        var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(parent, out var inverse) || !Matrix4x4.Decompose(parent, out _, out var turned, out _)) return;
        node.Transform.Position = Vector3.Transform(Position, inverse);
        node.Transform.Rotation = Quaternion.Normalize(Quaternion.Inverse(turned) * Rotation);
    }

    /// <summary>Shows this through a camera: moves its node, or a camera without one, which cannot roll.</summary>
    internal void Show(Camera camera)
    {
        if (camera.Node is { } node) Place(node);
        else
        {
            var forward = Forward;
            (camera.Position, camera.Yaw, camera.Pitch) = (Position, CameraAim.YawOf(forward), MathF.Asin(Math.Clamp(forward.Y, -1, 1)));
        }
        ShowLens(camera);
    }

    internal void ShowLens(Camera camera)
    {
        if (camera.Projection != Projection) camera.Projection = Projection;
        if (camera.FieldOfView != FieldOfView) camera.FieldOfView = FieldOfView;
        if (camera.OrthographicSize != OrthographicSize) camera.OrthographicSize = OrthographicSize;
        if (camera.Near != Near) camera.Near = Near;
        if (camera.Far != Far) camera.Far = Far;
    }
}
