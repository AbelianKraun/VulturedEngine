using System.Numerics;

namespace Vultured;

/// <summary>
/// A simplified version of a mesh. It has triangles of its own and shares the vertices, so texture coordinates, skin weights
/// and lightmaps stay as they are.
/// </summary>
/// <param name="Indices">Three per triangle, into <see cref="MeshData.Vertices"/>.</param>
/// <param name="Error">How far the surface is from the full mesh, in the units of the mesh.</param>
/// <param name="ScreenSize">
/// The mesh is drawn with this level once its bounding sphere is at most this share of the picture's height, before any bias.
/// </param>
public sealed record MeshLod(uint[] Indices, float Error, float ScreenSize)
{
    public int Triangles => Indices.Length / 3;
}

/// <summary>How <see cref="MeshData.GenerateLods"/> simplifies a mesh.</summary>
public sealed record MeshLodSettings
{
    public const int MaxLevels = 8;
    public const float MinReduction = 0.1f, MaxReduction = 0.9f, MinError = 0.0001f, MaxError = 0.5f;

    /// <summary>The most simplified levels to make, after the full mesh.</summary>
    public int Levels { get; init; } = 3;
    /// <summary>The share of its triangles that each level keeps of the one before it.</summary>
    public float Reduction { get; init; } = 0.5f;
    /// <summary>The furthest a level may be from the full mesh, as a share of the mesh's size. Levels end where it is reached.</summary>
    public float MaxDeviation { get; init; } = 0.02f;

    /// <exception cref="ArgumentException">A value is outside its range.</exception>
    public void Validate()
    {
        if (Levels is < 0 or > MaxLevels) throw new ArgumentException($"The number of levels of detail must be between 0 and {MaxLevels}.");
        if (!(Reduction is >= MinReduction and <= MaxReduction)) throw new ArgumentException("The share of triangles a level of detail keeps must be between 0.1 and 0.9.");
        if (!(MaxDeviation is >= MinError and <= MaxError)) throw new ArgumentException("The error limit of the levels of detail must be between 0.0001 and 0.5.");
    }
}

/// <summary>Chooses a level of detail from the size of a mesh in the picture.</summary>
internal static class MeshLods
{
    /// <summary>The error a level may show, as a share of the picture's height: a pixel and a half of 1080.</summary>
    internal const float Tolerance = 1.5f / 1080;
    /// <summary>How much smaller than its limit a mesh must get before it takes a simpler level, so it does not swing between two.</summary>
    internal const float Hysteresis = 0.1f;

    /// <summary>The largest size at which a level's error stays within <see cref="Tolerance"/>, never above the picture's height.</summary>
    internal static float ScreenSize(float error, float diameter) => error <= 0 ? 1 : MathF.Min(1, Tolerance * diameter / error);

    /// <summary>The height of a sphere in a camera's picture as a share of the picture's height, measured at its nearest point.</summary>
    internal static float Share(Camera camera, in BoundingSphere sphere)
    {
        if (camera.Projection == ProjectionMode.Orthographic) return sphere.Radius / MathF.Max(camera.OrthographicSize, 1e-6f);
        var distance = MathF.Max(Vector3.Distance(camera.Position, sphere.Center) - sphere.Radius, camera.Near);
        return sphere.Radius / (distance * MathF.Tan(camera.FieldOfView / 2));
    }

    /// <summary>The level for a mesh of this size, 0 for the full mesh.</summary>
    /// <param name="current">The level it was drawn with, or -1 when it was not drawn.</param>
    internal static int Choose(IReadOnlyList<MeshLod> lods, float share, int current)
    {
        var level = Simplest(share);
        if (current < 0 || level <= current) return level;
        return Math.Max(Math.Min(current, lods.Count), Simplest(share * (1 + Hysteresis)));

        int Simplest(float size)
        {
            for (var index = lods.Count; index > 0; index--)
                if (size <= lods[index - 1].ScreenSize) return index;
            return 0;
        }
    }
}
