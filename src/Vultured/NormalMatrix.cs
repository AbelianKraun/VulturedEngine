using System.Numerics;

namespace Vultured;

internal static class NormalMatrix
{
    /// <summary>
    /// Inverse-transpose of the model's upper 3x3, so <c>Vector3.TransformNormal(n, result)</c> keeps normals
    /// perpendicular to the surface under non-uniform scale. Only the 3x3 part is meaningful.
    /// A singular model (a zero scale) falls back to its own 3x3, which is finite and draws nothing visible anyway.
    /// </summary>
    public static Matrix4x4 Compute(in Matrix4x4 model)
    {
        var linear = model;
        linear.M41 = linear.M42 = linear.M43 = 0;
        linear.M14 = linear.M24 = linear.M34 = 0;
        linear.M44 = 1;
        return Matrix4x4.Invert(linear, out var inverse) ? Matrix4x4.Transpose(inverse) : linear;
    }
}
