using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// Resolution tier of a light's shadow map. A point light draws six faces of 128, 256 or 512 texels; a spot or area
/// light draws one map of 256, 512 or 1024 texels, halved with distance.
/// </summary>
public enum PointShadowResolution
{
    Medium = 0,
    Low = 1,
    High = 2,
}

/// <summary>Samples taken per pixel for each light with soft shadows. Higher steps show less grain in wide penumbras.</summary>
public enum SoftShadowQuality
{
    Low,
    Medium,
    High,
}

/// <summary>
/// The shadow map of one point, spot or area light in one frame, gathered from its settings.
/// The default casts no shadow.
/// </summary>
/// <param name="Bias">Multiplier for the receiver offset that keeps surfaces from shadowing themselves.</param>
/// <param name="NormalBias">Extra multiplier for the part of that offset along the surface normal.</param>
/// <param name="Softness">Point and spot: radius of the light source in metres. Area: multiple of the rectangle's size. 0 keeps a fixed narrow edge.</param>
/// <param name="NearPlane">Surfaces closer to the light than this many metres cast no shadow.</param>
public readonly record struct LightShadow(
    bool Casts, PointShadowResolution Resolution = PointShadowResolution.Medium, float Bias = 1, float NormalBias = 1,
    float Softness = 0, float NearPlane = 0.05f);

internal static class LocalShadowMath
{
    public const int Faces = 6;

    /// <summary>Point lights with a shadow map at once.</summary>
    public const int PointCapacity = 4;

    /// <summary>Spot and area lights with a shadow map at once.</summary>
    public const int ConeCapacity = 16;

    public const int DefaultConeBudget = 8;
#if !VULTURED_BROWSER
    public const int MaxPointResolution = 512;
    public const int MaxConeResolution = 1024;

    /// <summary>
    /// Half-width of an area light's map at one metre. The map looks out from the centre of the rectangle and covers
    /// 65 degrees to each side; light leaving at a flatter angle is not shadowed.
    /// </summary>
    public static readonly float AreaTangent = MathF.Tan(65 * MathF.PI / 180);

    /// <summary>Widest spot map, 80 degrees to each side. A wider cone is not shadowed beyond it.</summary>
    private static readonly float MaxSpotTangent = MathF.Tan(80 * MathF.PI / 180);

    /// <summary>The shader fades the shadow out over the last twentieth of a map, so a spot's cone ends before that.</summary>
    private const float EdgeStart = 0.95f;

    private static readonly Vector3[] Directions =
        [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];

    public static int PointResolution(PointShadowResolution tier) => tier switch
    {
        PointShadowResolution.Low => MaxPointResolution / 4,
        PointShadowResolution.High => MaxPointResolution,
        _ => MaxPointResolution / 2,
    };

    /// <summary>
    /// Map size of a spot or area light: the tier's, halved once at two ranges from the camera and again at four.
    /// <paramref name="current"/> is the size it has now (0 for none); a light must move 10% past a limit to change it,
    /// so one hovering there does not redraw its map every frame.
    /// </summary>
    public static int ConeResolution(PointShadowResolution tier, float distance, float range, int current = 0)
    {
        var full = tier switch
        {
            PointShadowResolution.Low => MaxConeResolution / 4,
            PointShadowResolution.High => MaxConeResolution,
            _ => MaxConeResolution / 2,
        };
        var ratio = distance / Math.Max(range, 0.001f);
        var size = At(ratio);
        return current != size && (At(ratio * 0.9f) == current || At(ratio * 1.1f) == current) ? current : size;

        int At(float r) => r < 2 ? full : r < 4 ? full / 2 : full / 4;
    }

    public static float NearPlane(float requested, float range) =>
        Math.Clamp(float.IsFinite(requested) ? requested : 0.05f, Math.Min(0.001f, range * 0.1f), range * 0.1f);

    // Match the face order in pointShadowFace. Negate Y as for the main Vulkan camera.
    public static Matrix4x4 FaceMatrix(Vector3 position, float near, float range, int face)
    {
        var up = face switch { 2 => -Vector3.UnitZ, 3 => Vector3.UnitZ, _ => Vector3.UnitY };
        return MapMatrix(position, Directions[face], up, 1, near, range);
    }

    /// <summary>A square perspective map whose half-width at one metre is <paramref name="tangent"/>.</summary>
    public static Matrix4x4 MapMatrix(Vector3 position, Vector3 direction, Vector3 up, float tangent, float near, float far)
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(2 * MathF.Atan(tangent), 1, near, far);
        projection.M22 = -projection.M22;
        return Matrix4x4.CreateLookTo(position, direction, up) * projection;
    }

    public static float SpotTangent(float outerAngle) =>
        Math.Min(MathF.Tan(SpotCone.ClampAngles(0, outerAngle).Outer) / EdgeStart, MaxSpotTangent);

    /// <summary>
    /// Writes the strongest eligible lights in descending order, as many as <paramref name="indices"/> holds.
    /// Scene order breaks ties.
    /// </summary>
    public static int Select(ReadOnlySpan<ShadowCandidate> lights, Vector3 camera, float shadowDistance, Span<int> indices)
    {
        Span<float> scores = stackalloc float[indices.Length];
        var count = 0;
        if (indices.IsEmpty || !(shadowDistance > 0)) return count;
        for (var i = 0; i < lights.Length; i++)
        {
            ref readonly var light = ref lights[i];
            if (!light.Casts || !(light.Range >= 0.001f) || !float.IsFinite(light.Range)) continue;
            var distance = Vector3.Distance(light.Position, camera);
            if (!(distance - light.Range < shadowDistance)) continue;
            var intensity = Vector3.Dot(Vector3.Max(light.Color, Vector3.Zero), new Vector3(0.2126f, 0.7152f, 0.0722f));
            var score = intensity / Math.Max(1f, distance * distance);
            if (!(score > 0) || !float.IsFinite(score)) continue;
            var insert = count;
            while (insert > 0 && score > scores[insert - 1]) insert--;
            if (insert == indices.Length) continue;
            count = Math.Min(count + 1, indices.Length);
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
/// <summary>What decides whether a light gets one of the shadow maps.</summary>
internal readonly record struct ShadowCandidate(Vector3 Position, float Range, Vector3 Color, bool Casts);

/// <summary>The view of a light's first map and its size; the other faces of a point light follow from them.</summary>
internal readonly record struct LocalShadowProjection(Matrix4x4 View, int Resolution);

internal readonly record struct ShadowCaster(
    Mesh? Mesh, Matrix4x4 Transform, long MeshVersion = 0, SkinPose? Skin = null, long PoseVersion = 0, MorphState? Morph = null, long MorphVersion = 0,
    Texture? Mask = null, long MaskVersion = 0, float Alpha = 0, float Cutoff = 0,
    Texture? HeightMap = null, long HeightVersion = 0, Vector4 Displacement = default,
    TextureMapping Mapping = default, int Lod = 0);

/// <summary>Snapshot of the projection and inputs that determined the depth a light has in the atlas.</summary>
internal sealed class ShadowCache
{
    private LocalShadowProjection? _projection;
    private Terrain? _terrain;
    private (int Holes, int Heights) _ground;
    private readonly List<ShadowCaster> _casters = [];

    public bool Update(LocalShadowProjection projection, Terrain? terrain, ReadOnlySpan<ShadowCaster> casters,
        bool animatedShader = false)
    {
        var ground = terrain is null ? default : (terrain.Heightfield.Holes.Version, terrain.Heightfield.HeightsVersion);
        if (!animatedShader && _projection == projection && ReferenceEquals(_terrain, terrain) && _ground == ground
            && casters.SequenceEqual(CollectionsMarshal.AsSpan(_casters))) return false;

        _projection = projection;
        _terrain = terrain;
        _ground = ground;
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
