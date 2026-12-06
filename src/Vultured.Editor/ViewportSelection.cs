using System.Numerics;

namespace Vultured.Editor;

internal static class ViewportSelection
{
    public static bool Intersects(Camera camera, Vector2 size, Vector2 min, Vector2 max, Aabb box, Matrix4x4 world)
    {
        if (box.IsEmpty) return false;
        var projectedMin = new Vector2(float.PositiveInfinity);
        var projectedMax = new Vector2(float.NegativeInfinity);
        Span<Vector3> corners = stackalloc Vector3[8];
        Span<float> depths = stackalloc float[8];
        for (var index = 0; index < corners.Length; index++)
        {
            var local = new Vector3((index & 1) == 0 ? box.Min.X : box.Max.X,
                (index & 2) == 0 ? box.Min.Y : box.Max.Y, (index & 4) == 0 ? box.Min.Z : box.Max.Z);
            var point = corners[index] = Vector3.Transform(local, world);
            var depth = depths[index] = Vector3.Dot(point - camera.Position, camera.Forward);
            if (depth >= camera.Near && depth <= camera.Far) Include(point);
        }
        for (var index = 0; index < corners.Length; index++)
        for (var axis = 1; axis <= 4; axis *= 2)
        {
            if ((index & axis) != 0) continue;
            var other = index | axis;
            Clip(camera.Near, corners[index], corners[other], depths[index], depths[other]);
            Clip(camera.Far, corners[index], corners[other], depths[index], depths[other]);
        }
        return projectedMin.X <= max.X && projectedMax.X >= min.X
            && projectedMin.Y <= max.Y && projectedMax.Y >= min.Y;

        void Include(Vector3 point)
        {
            var pixel = camera.WorldToScreenPoint(point, size).Position;
            projectedMin = Vector2.Min(projectedMin, pixel);
            projectedMax = Vector2.Max(projectedMax, pixel);
        }

        void Clip(float plane, Vector3 a, Vector3 b, float da, float db)
        {
            if ((da < plane && db > plane) || (db < plane && da > plane))
                Include(Vector3.Lerp(a, b, (plane - da) / (db - da)));
        }
    }
}
