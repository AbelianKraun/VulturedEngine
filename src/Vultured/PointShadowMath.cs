using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Resolution of each face of a point light's shadow map.</summary>
public enum PointShadowResolution
{
    Medium = 0,
    Low = 1,
    High = 2,
}

internal static class PointShadowMath
{
    public const int Faces = 6;
    public const int Capacity = 4;
#if !VULTURED_BROWSER
    public const int MaxResolution = 512;

    private static readonly Vector3[] Directions =
        [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];

    public static int Resolution(PointShadowResolution tier) => tier switch
    {
        PointShadowResolution.Low => 128,
        PointShadowResolution.High => MaxResolution,
        _ => 256,
    };

    // Match the face order in pointShadowFace. Negate Y as for the main Vulkan camera.
    public static Matrix4x4 FaceMatrix(Vector3 position, float range, int face)
    {
        var up = face switch { 2 => -Vector3.UnitZ, 3 => Vector3.UnitZ, _ => Vector3.UnitY };
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1, Math.Min(0.05f, range * 0.1f), range);
        projection.M22 = -projection.M22;
        return Matrix4x4.CreateLookTo(position, Directions[face], up) * projection;
    }

    /// <summary>Writes the strongest eligible lights in descending order. Scene order breaks ties.</summary>
    public static int Select(ReadOnlySpan<PointLight> lights, Vector3 camera, float shadowDistance, Span<int> indices)
    {
        Span<float> scores = stackalloc float[Capacity];
        var limit = Math.Min(indices.Length, Capacity);
        var count = 0;
        if (limit == 0 || !(shadowDistance > 0)) return count;
        for (var i = 0; i < Math.Min(lights.Length, ClusteredLights.MaxLights); i++)
        {
            ref readonly var light = ref lights[i];
            if (!light.CastShadows || !(light.Range >= 0.001f) || !float.IsFinite(light.Range)) continue;
            var distance = Vector3.Distance(light.Position, camera);
            if (!(distance - light.Range < shadowDistance)) continue;
            var intensity = Vector3.Dot(Vector3.Max(light.Color, Vector3.Zero), new Vector3(0.2126f, 0.7152f, 0.0722f));
            var score = intensity / Math.Max(1f, distance * distance);
            if (!(score > 0) || !float.IsFinite(score)) continue;
            var insert = count;
            while (insert > 0 && score > scores[insert - 1]) insert--;
            if (insert == limit) continue;
            count = Math.Min(count + 1, limit);
            for (var j = count - 1; j > insert; j--)
            {
                scores[j] = scores[j - 1];
                indices[j] = indices[j - 1];
            }
            scores[insert] = score;
            indices[insert] = i;
        }
        return count;
    }

    public static bool Intersects(Vector3 lightPosition, float range, in BoundingSphere caster)
    {
        var reach = range + caster.Radius;
        return Vector3.DistanceSquared(lightPosition, caster.Center) <= reach * reach;
    }
#endif
}

#if !VULTURED_BROWSER
internal readonly record struct PointShadowProjection(Vector3 Position, float Range, int Resolution);

#endif
#if !VULTURED_BROWSER
internal readonly record struct PointShadowCaster(
    Mesh? Mesh, Matrix4x4 Transform, long MeshVersion = 0, SkinPose? Skin = null, long PoseVersion = 0,
    Texture? Mask = null, long MaskVersion = 0, float Alpha = 0, float Cutoff = 0,
    Texture? HeightMap = null, long HeightVersion = 0, Vector4 Displacement = default);

/// <summary>Snapshot of the projection and inputs that determined one resident depth cube.</summary>
internal sealed class PointShadowCache
{
    private PointShadowProjection? _projection;
    private Terrain? _terrain;
    private readonly List<PointShadowCaster> _casters = [];

    public bool Update(PointShadowProjection projection, Terrain? terrain, ReadOnlySpan<PointShadowCaster> casters,
        bool animatedShader = false)
    {
        if (!animatedShader && _projection == projection && ReferenceEquals(_terrain, terrain)
            && casters.SequenceEqual(CollectionsMarshal.AsSpan(_casters))) return false;

        _projection = projection;
        _terrain = terrain;
        _casters.Clear();
        _casters.AddRange(casters);
        return true;
    }

    public void Clear()
    {
        _projection = null;
        _terrain = null;
        _casters.Clear();
    }
}
#endif
