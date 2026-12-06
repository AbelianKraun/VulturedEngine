using System.Numerics;

namespace Vultured;

/// <summary>
/// A kind of plant and the rules for where it grows. Plants are scattered with Poisson-disk sampling, so
/// none sit closer than <see cref="MinSpacing"/>, then filtered by height, slope and the splat layer under them.
/// </summary>
public sealed record VegetationKind
{
    public required string Name { get; init; }

    /// <summary>Geometry up close. Texture coordinate X marks the part: 0 for trunk colour, 1 for leaf colour.</summary>
    public required MeshData Mesh { get; init; }

    /// <summary>Cheaper geometry used beyond <see cref="LodDistance"/>.</summary>
    public required MeshData FarMesh { get; init; }

    /// <summary>Smallest distance between two plants of this kind, in metres.</summary>
    public float MinSpacing { get; init; } = 6f;

    /// <summary>Distance kept from plants of earlier kinds in the list, so bushes do not grow through trees.</summary>
    public float ClearanceFromEarlierKinds { get; init; } = 2f;

    /// <summary>The splat layer the plant needs underfoot, and how much of it.</summary>
    public int Layer { get; init; }
    public float MinLayerWeight { get; init; } = 0.6f;

    public float MinHeight { get; init; } = float.NegativeInfinity;
    public float MaxHeight { get; init; } = float.PositiveInfinity;
    public float MaxSlopeDegrees { get; init; } = 28f;

    /// <summary>Chance that a spot passing the rules gets a plant: lowers the density without changing the spacing.</summary>
    public float Density { get; init; } = 1f;

    public float MinScale { get; init; } = 0.8f;
    public float MaxScale { get; init; } = 1.3f;

    /// <summary>Linear colours.</summary>
    public Vector3 TrunkColor { get; init; } = new(0.06f, 0.04f, 0.025f);
    public Vector3 LeafColor { get; init; } = new(0.03f, 0.11f, 0.03f);
    public float Roughness { get; init; } = 0.85f;

    /// <summary>How far the top sways in the wind, as a fraction of the plant's height at wind speed 8 m/s.</summary>
    public float Sway { get; init; } = 0.03f;

    /// <summary>Height of the mesh above its base, used to scale the sway along the plant.</summary>
    public float MeshHeight { get; init; } = 8f;

    /// <summary>Plants nearer than this use <see cref="Mesh"/>, those further out up to <see cref="MaxDistance"/> use <see cref="FarMesh"/>.</summary>
    public float LodDistance { get; init; } = 90f;

    /// <summary>Plants beyond this distance are not drawn.</summary>
    public float MaxDistance { get; init; } = 320f;

    /// <summary>Plants within this distance cast shadows.</summary>
    public float ShadowDistance { get; init; } = 160f;
}

/// <summary>One placed plant. Layout matches the instance attributes of vegetation.vert.</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal struct VegetationInstance
{
    public Vector4 PositionYaw;
    public Vector2 ScaleTint;
}

/// <summary>Places plants on a terrain by the rules of a <see cref="VegetationKind"/>. Pure CPU, so it can be tested.</summary>
internal static class VegetationScatter
{
    /// <summary>Plants of each kind, in the order of <paramref name="kinds"/>. Earlier kinds claim ground first.</summary>
    public static List<VegetationInstance>[] Scatter(Heightfield field, SplatMap splat, IReadOnlyList<VegetationKind> kinds, int seed)
    {
        var result = new List<VegetationInstance>[kinds.Count];
        var placed = new PointGrid(field.Origin, field.WorldSize, 4f);
        for (var k = 0; k < kinds.Count; k++)
        {
            var kind = kinds[k];
            var random = new Random(seed * 104729 + k * 7919);
            var cosSlope = MathF.Cos(kind.MaxSlopeDegrees * MathF.PI / 180f);

            bool Accept(Vector2 p)
            {
                var height = field.GetHeight(p.X, p.Y);
                if (height < kind.MinHeight || height > kind.MaxHeight) return false;
                if (field.GetNormal(p.X, p.Y).Y < cosSlope) return false;
                if (splat.Sample(p.X, p.Y)[kind.Layer] < kind.MinLayerWeight) return false;
                return random.NextSingle() < kind.Density;
            }

            var points = PoissonDisk.Sample(field.Origin, field.WorldSize, kind.MinSpacing, random, Accept,
                placed, kind.ClearanceFromEarlierKinds);
            var instances = new List<VegetationInstance>(points.Count);
            foreach (var p in points)
            {
                instances.Add(new VegetationInstance
                {
                    PositionYaw = new Vector4(p.X, field.GetHeight(p.X, p.Y) - 0.05f, p.Y, random.NextSingle() * MathF.Tau),
                    ScaleTint = new Vector2(float.Lerp(kind.MinScale, kind.MaxScale, random.NextSingle()), random.NextSingle()),
                });
            }
            // Later kinds keep clear of this one; a kind's own spacing is already enforced inside the sampler.
            foreach (var p in points) placed.Add(p);
            result[k] = instances;
        }
        return result;
    }
}

/// <summary>Procedural tree and bush geometry from Vultured's primitives, with texture coordinate X marking trunk (0) or leaves (1).</summary>
public static class VegetationMeshes
{
    /// <summary>Pine: a trunk under stacked cones, about 8 m tall.</summary>
    public static MeshData Conifer(bool detailed = true)
    {
        var data = new MeshData();
        Append(data, MeshData.Cylinder(0.22f, 2.4f, detailed ? 8 : 5), new Vector3(0, 1.2f, 0), 0);
        var tiers = detailed
            ? new (float Y, float Radius, float Height)[] { (2.2f, 1.9f, 2.6f), (3.6f, 1.55f, 2.4f), (4.9f, 1.15f, 2.2f), (6.0f, 0.75f, 2.0f) }
            : [(2.4f, 1.8f, 3.4f), (4.8f, 1.1f, 3.2f)];
        foreach (var (y, radius, height) in tiers)
            Append(data, MeshData.Cone(radius, height, detailed ? 14 : 7), new Vector3(0, y + height / 2, 0), 1);
        return data;
    }

    /// <summary>Broadleaf tree: a trunk under a crown of overlapping spheres, about 7 m tall.</summary>
    public static MeshData Broadleaf(bool detailed = true)
    {
        var data = new MeshData();
        Append(data, MeshData.Cylinder(0.3f, 3.6f, detailed ? 8 : 5), new Vector3(0, 1.8f, 0), 0);
        var (segments, rings) = detailed ? (18, 10) : (8, 5);
        Append(data, MeshData.Sphere(2.2f, segments, rings), new Vector3(0, 4.9f, 0), 1);
        Append(data, MeshData.Sphere(1.6f, segments, rings), new Vector3(1.4f, 4.1f, 0.5f), 1);
        Append(data, MeshData.Sphere(1.5f, segments, rings), new Vector3(-1.2f, 4.3f, -0.7f), 1);
        return data;
    }

    /// <summary>Bush: a few overlapping spheres, about 1.4 m tall.</summary>
    public static MeshData Bush(bool detailed = true)
    {
        var data = new MeshData();
        var (segments, rings) = detailed ? (12, 7) : (6, 4);
        Append(data, MeshData.Sphere(0.75f, segments, rings), new Vector3(0, 0.6f, 0), 1);
        Append(data, MeshData.Sphere(0.55f, segments, rings), new Vector3(0.6f, 0.45f, 0.25f), 1);
        Append(data, MeshData.Sphere(0.5f, segments, rings), new Vector3(-0.5f, 0.4f, -0.3f), 1);
        return data;
    }

    public static VegetationKind ConiferKind() => new()
    {
        Name = "Conifer", Mesh = Conifer(), FarMesh = Conifer(false), MeshHeight = 8f,
        MinSpacing = 7f, LeafColor = new Vector3(0.012f, 0.06f, 0.025f), Roughness = 0.9f,
    };

    public static VegetationKind BroadleafKind() => new()
    {
        Name = "Broadleaf", Mesh = Broadleaf(), FarMesh = Broadleaf(false), MeshHeight = 7f,
        MinSpacing = 9f, LeafColor = new Vector3(0.04f, 0.13f, 0.02f), Sway = 0.04f,
    };

    public static VegetationKind BushKind() => new()
    {
        Name = "Bush", Mesh = Bush(), FarMesh = Bush(false), MeshHeight = 1.4f,
        MinSpacing = 2.5f, ClearanceFromEarlierKinds = 2.5f, MinLayerWeight = 0.5f, MaxSlopeDegrees = 30f,
        MinScale = 0.7f, MaxScale = 1.4f, Density = 0.4f, Sway = 0.05f,
        LeafColor = new Vector3(0.05f, 0.12f, 0.03f), LodDistance = 40f, MaxDistance = 140f, ShadowDistance = 60f,
    };

    /// <summary>Copies <paramref name="part"/> into <paramref name="target"/> moved by <paramref name="offset"/>, tagging its texture coordinate X.</summary>
    private static void Append(MeshData target, MeshData part, Vector3 offset, float partId)
    {
        var first = (uint)target.Vertices.Count;
        foreach (var v in part.Vertices)
            target.Vertices.Add(v with { Position = v.Position + offset, TexCoord = new Vector2(partId, 0) });
        foreach (var index in part.Indices) target.Indices.Add(first + index);
    }
}
