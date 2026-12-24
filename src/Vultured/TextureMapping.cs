using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Where a material reads its texture coordinates from.</summary>
public enum TextureProjection
{
    /// <summary>The mesh's own UVs.</summary>
    Uv,
    /// <summary>Three planes along the world axes, blended by the surface normal. The texture stays still when the object moves.</summary>
    TriplanarWorld,
    /// <summary>Three planes along the object's axes, blended by the surface normal. The texture moves and turns with the object.</summary>
    TriplanarObject,
}

/// <summary>
/// Tiling, rotation and offset of a material's texture coordinates, applied in that order as glTF's
/// KHR_texture_transform does, plus a scroll that adds to the offset over the scene's time.
/// </summary>
public readonly record struct UvTransform
{
    /// <summary>How many times the texture repeats per UV unit on each axis. Negative values mirror it.</summary>
    public Vector2 Tiling { get; init; } = Vector2.One;
    /// <summary>Added to the coordinates, in texture sizes. V grows down the image.</summary>
    public Vector2 Offset { get; init; }
    /// <summary>Counter-clockwise rotation of the coordinates around the UV origin (the image's top left corner), in radians.</summary>
    public float Rotation { get; init; }
    /// <summary>Added to <see cref="Offset"/> every second of the scene's time, in texture sizes.</summary>
    public Vector2 Scroll { get; init; }

    public UvTransform() { }

    /// <summary>The coordinates unchanged.</summary>
    public static UvTransform Identity => new();

    /// <summary>The transform after <paramref name="seconds"/> of scrolling; apply it with <see cref="Vector2.Transform(Vector2, Matrix3x2)"/>.</summary>
    public Matrix3x2 ToMatrix(double seconds = 0)
    {
        var (sin, cos) = MathF.SinCos(Rotation);
        return new(cos * Tiling.X, -sin * Tiling.X, sin * Tiling.Y, cos * Tiling.Y,
            Scrolled(Offset.X, Scroll.X, seconds), Scrolled(Offset.Y, Scroll.Y, seconds));
    }

    // Two texture sizes are the period of both repeating and mirrored textures, so the wrap keeps precision without a jump.
    private static float Scrolled(float offset, float speed, double seconds) =>
        speed == 0 ? offset : (float)((offset + speed * seconds) % 2);
}

/// <summary>
/// A material's texture mapping as the shaders read it: the last four vectors of ObjectData in common.glsl and of
/// DrawData in mesh.wgsl.
/// </summary>
/// <param name="Uv">Rows of the 2x2 matrix for the mesh's or the projection's UVs.</param>
/// <param name="Offset">XY = offset after that matrix, ZW = offset of the normal map's coordinates after <paramref name="NormalUv"/>.</param>
/// <param name="NormalUv">Rows of the 2x2 matrix from the transformed UVs to the normal map's.</param>
/// <param name="Triplanar">The <see cref="TextureProjection"/>, tiles per metre and blend sharpness; W = 1 leaves out the mesh's vertex colours.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TextureMapping(Vector4 Uv, Vector4 Offset, Vector4 NormalUv, Vector4 Triplanar)
{
    public const float DefaultScale = 1, DefaultSharpness = 4, MaxSharpness = 64;

    public static readonly TextureMapping Identity = new(new(1, 0, 0, 1), default, new(1, 0, 0, 1), default);

    public static TextureMapping Pack(in UvTransform uv, in UvTransform? normalUv, TextureProjection projection,
        float scale, float sharpness, double seconds, bool vertexColors = true)
    {
        var map = Finite(uv.ToMatrix(seconds));
        // Relative to the shared transform, because parallax shifts the shared coordinates in the shader.
        var normal = normalUv is { } own && Matrix3x2.Invert(map, out var inverse)
            ? Finite(inverse * own.ToMatrix(seconds)) : Matrix3x2.Identity;
        var triplanar = projection == TextureProjection.Uv ? default : new Vector4((float)projection,
            1 / (float.IsFinite(scale) ? MathF.Max(scale, 1e-3f) : DefaultScale),
            float.IsFinite(sharpness) ? Math.Clamp(sharpness, 1, MaxSharpness) : DefaultSharpness, 0);
        return new(Rows(map), new(map.M31, map.M32, normal.M31, normal.M32), Rows(normal), triplanar with { W = vertexColors ? 0 : 1 });
    }

    /// <summary>With the bit that has the shaders draw ground marks on the surface.</summary>
    public TextureMapping WithGroundMarks(bool shown) => shown ? this with { Triplanar = Triplanar + new Vector4(0, 0, 0, 2) } : this;

    private static Vector4 Rows(in Matrix3x2 matrix) => new(matrix.M11, matrix.M21, matrix.M12, matrix.M22);

    private static Matrix3x2 Finite(in Matrix3x2 matrix) =>
        float.IsFinite(matrix.M11 + matrix.M12 + matrix.M21 + matrix.M22 + matrix.M31 + matrix.M32) ? matrix : Matrix3x2.Identity;
}
