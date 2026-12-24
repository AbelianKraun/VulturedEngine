using System.Text;
using Vultured.Physics;

namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    /// <summary>The convex hulls of a mesh: from the build, from the project's Library, or made now and kept there. Any thread.</summary>
    public IReadOnlyList<MeshData> SplitConvex(MeshData mesh, ConvexDecompositionSettings? settings) => ConvexDecomposition.Cached(mesh, settings, key =>
    {
        if (pack is null)
        {
            using var file = File.OpenRead(CookHulls(mesh, settings, key));
            return ConvexDecomposition.Read(file);
        }
        // A script may ask for hulls that no scene of the build has.
        if (!pack.Contains(PackageEntries.HullsEntry(key)))
        {
            Log.Warning($"The build has no hulls for a collider mesh of {mesh.Indices.Count / 3} triangles: splitting it now.");
            return ConvexDecomposition.Split(mesh, settings);
        }
        using var stream = pack.Open(PackageEntries.HullsEntry(key));
        return ConvexDecomposition.Read(stream);
    });

    /// <summary>The file in the Library with the hulls of a mesh.</summary>
    internal string CookHulls(MeshData mesh, ConvexDecompositionSettings? settings, string key, CookCache? cache = null)
    {
        cache ??= new CookCache(CacheDirectory(Path.GetDirectoryName(Path.GetFullPath(directory))!));
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(key));
        return cache.Get("Hulls", input, (_, output) => ConvexDecomposition.Write(output, ConvexDecomposition.Split(mesh, settings)));
    }
}
