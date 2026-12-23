using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// Layout of the Light struct in surface_lighting.glsl (std430). Six vec4s; the meaning of the last four depends on the light kind.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GpuLight
{
    public const float KindPoint = 0, KindRect = 1;

    public Vector4 PositionRange; // xyz = position, w = range
    public Vector4 ColorOffset; // rgb = colour, w = spot angle offset
    public Vector4 DirectionScale; // xyz = direction the light travels (rect: its normal), w = spot angle scale
    public Vector4 Extra; // x = kind, y = image layer or -1, z = cube layer or -1, w = rect two-sided
    public Vector4 AxisA; // spot: image x axis / tan(outer); rect: right half-extent
    public Vector4 AxisB; // xyz = spot: image y axis / tan(outer); rect: up half-extent; w = shadow slot + 1, 0 without a shadow map
}

/// <summary>Turns light records into the GPU layout.</summary>
internal static class LightPacking
{
    public static GpuLight Point(in PointLight light, int cubeLayer, int shadowSlot = 0) => new()
    {
        PositionRange = new Vector4(light.Position, light.Range),
        ColorOffset = new Vector4(light.Color, 1), // saturate(cos * 0 + 1) leaves a point light unchanged.
        DirectionScale = default,
        Extra = new Vector4(GpuLight.KindPoint, -1, cubeLayer, 0),
        AxisB = new Vector4(0, 0, 0, shadowSlot),
    };

    public static GpuLight Spot(in SpotLight light, int imageLayer, int shadowSlot = 0)
    {
        var direction = light.Direction.LengthSquared() > 1e-12f ? Vector3.Normalize(light.Direction) : -Vector3.UnitY;
        var (scale, offset) = SpotCone.ScaleOffset(light.InnerAngle, light.OuterAngle);
        var (right, up) = SpotCone.CookieAxes(direction, light.OuterAngle);
        return new GpuLight
        {
            PositionRange = new Vector4(light.Position, light.Range),
            ColorOffset = new Vector4(light.Color, offset),
            DirectionScale = new Vector4(direction, scale),
            Extra = new Vector4(GpuLight.KindPoint, imageLayer, -1, 0),
            AxisA = new Vector4(right, 0),
            AxisB = new Vector4(up, shadowSlot),
        };
    }

    public static GpuLight Rect(in RectLight light, int imageLayer, int shadowSlot = 0)
    {
        var normal = Vector3.Cross(light.Right, light.Up);
        normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitZ;
        return new GpuLight
        {
            PositionRange = new Vector4(light.Position, light.Range),
            ColorOffset = new Vector4(light.Color * light.Intensity, 0),
            DirectionScale = new Vector4(normal, 0),
            Extra = new Vector4(GpuLight.KindRect, imageLayer, -1, light.TwoSided ? 1 : 0),
            AxisA = new Vector4(light.Right, 0),
            AxisB = new Vector4(light.Up, shadowSlot),
        };
    }
}

/// <summary>
/// The glowing quad drawn for each <see cref="RectLight"/>, by the desktop renderer (<c>RectLightQuads</c>) and the web
/// player alike: an unlit surface whose emission is the light's colour times its image.
/// </summary>
internal static class RectLightQuad
{
    /// <summary>The unit quad spans -1..1 in x and y and faces +z, with the image's top at +y, matching <see cref="RectLight.Up"/>.</summary>
    public static MeshData Mesh(bool twoSided)
    {
        var data = new MeshData();
        var tangent = new Vector4(1, 0, 0, 1);
        data.Vertices.Add(new Vertex(new Vector3(-1, -1, 0), Vector3.UnitZ, new Vector2(0, 1), tangent));
        data.Vertices.Add(new Vertex(new Vector3(1, -1, 0), Vector3.UnitZ, new Vector2(1, 1), tangent));
        data.Vertices.Add(new Vertex(new Vector3(1, 1, 0), Vector3.UnitZ, new Vector2(1, 0), tangent));
        data.Vertices.Add(new Vertex(new Vector3(-1, 1, 0), Vector3.UnitZ, new Vector2(0, 0), tangent));
        data.Indices.AddRange([0u, 1, 2, 0, 2, 3]);
        if (twoSided)
        {
            var back = new Vector4(-1, 0, 0, 1);
            data.Vertices.Add(new Vertex(new Vector3(-1, -1, 0), -Vector3.UnitZ, new Vector2(0, 1), back));
            data.Vertices.Add(new Vertex(new Vector3(1, -1, 0), -Vector3.UnitZ, new Vector2(1, 1), back));
            data.Vertices.Add(new Vertex(new Vector3(1, 1, 0), -Vector3.UnitZ, new Vector2(1, 0), back));
            data.Vertices.Add(new Vertex(new Vector3(-1, 1, 0), -Vector3.UnitZ, new Vector2(0, 0), back));
            // Mirrored winding, so the back face points away; the image shows mirrored from behind, as through a window.
            data.Indices.AddRange([4u, 6, 5, 4, 7, 6]);
        }
        return data;
    }

    /// <summary>Places the unit quad on the light's rectangle, or null for a hidden or degenerate plane.</summary>
    public static Matrix4x4? World(in RectLight light)
    {
        if (!light.ShowPlane) return null;
        var normal = Vector3.Cross(light.Right, light.Up);
        if (normal.LengthSquared() < 1e-12f) return null;
        var unit = Vector3.Normalize(normal);
        return new Matrix4x4(
            light.Right.X, light.Right.Y, light.Right.Z, 0,
            light.Up.X, light.Up.Y, light.Up.Z, 0,
            unit.X, unit.Y, unit.Z, 0,
            light.Position.X, light.Position.Y, light.Position.Z, 1);
    }
}
