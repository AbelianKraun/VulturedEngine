using System.Numerics;

namespace Vultured.Editor;

/// <summary>What an asset dragged from the browser does when dropped on the scene or the hierarchy, as in Unity.</summary>
internal enum AssetDropKind
{
    /// <summary>Not droppable.</summary>
    None,
    /// <summary>A model: a new node with its Mesh Renderers, placed on the surface under the cursor.</summary>
    Model,
    /// <summary>A prefab: a new instance, placed like a model.</summary>
    Prefab,
    /// <summary>A material: assigned to the mesh under the cursor.</summary>
    Material,
    /// <summary>A C# behaviour: attached to the node under the cursor.</summary>
    Script,
    /// <summary>A sound: an Audio Source on the node under the cursor, or a new node with one.</summary>
    Audio,
    /// <summary>A texture: a material named after it (made once, in <c>Materials/</c>) with it as albedo, assigned to the mesh under the cursor.</summary>
    Texture,
}

/// <summary>Where a drop on a hierarchy row puts the new node: before the row, as its child, or after it.</summary>
internal enum HierarchyDropZone { Before, Inside, After }

internal static class AssetDrop
{
    public const string MaterialFolder = "Materials";

    public static AssetDropKind Kind(string key)
    {
        if (key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return AssetDropKind.Script;
        if (ProjectAssets.IsPrefab(key)) return AssetDropKind.Prefab;
        if (ProjectAssets.IsModel(key)) return AssetDropKind.Model;
        if (ProjectAssets.IsMaterial(key)) return AssetDropKind.Material;
        if (ProjectAssets.IsImage(key)) return AssetDropKind.Texture;
        return ProjectAssets.IsAudio(key) ? AssetDropKind.Audio : AssetDropKind.None;
    }

    /// <summary>Whether the drop makes a new node that follows the cursor while dragging.</summary>
    public static bool Places(AssetDropKind kind) => kind is AssetDropKind.Model or AssetDropKind.Prefab;

    /// <summary>
    /// The position for a node whose meshes span <paramref name="localBounds"/> (relative to its origin) so it rests on the
    /// surface at <paramref name="point"/>: its lowest point along <paramref name="normal"/> touches the surface.
    /// </summary>
    public static Vector3 OnSurface(Vector3 point, Vector3 normal, Aabb localBounds)
    {
        if (localBounds.IsEmpty) return point;
        normal = Vector3.Normalize(normal);
        var lowest = float.PositiveInfinity;
        for (var corner = 0; corner < 8; corner++)
            lowest = MathF.Min(lowest, Vector3.Dot(new Vector3(corner & 1, (corner >> 1) & 1, corner >> 2) * localBounds.Size + localBounds.Min, normal));
        return point - normal * lowest;
    }

    /// <summary>Where the ray meets the ground plane y = 0 in front of it, or null when it looks away from it.</summary>
    public static Vector3? Ground(Ray ray)
    {
        if (MathF.Abs(ray.Direction.Y) < 1e-5f) return null;
        var t = -ray.Origin.Y / ray.Direction.Y;
        return t > 0 ? ray.GetPoint(t) : null;
    }

    /// <summary>The zone of a row spanning <paramref name="top"/> to <paramref name="bottom"/>: the outer quarters insert beside it, the middle inside.</summary>
    public static HierarchyDropZone Zone(float y, float top, float bottom, bool canBeSibling)
    {
        if (!canBeSibling) return HierarchyDropZone.Inside;
        var quarter = (bottom - top) * 0.25f;
        return y < top + quarter ? HierarchyDropZone.Before : y > bottom - quarter ? HierarchyDropZone.After : HierarchyDropZone.Inside;
    }

    /// <summary>Puts <paramref name="node"/> inside <paramref name="target"/>, or beside it in its parent. Its local transform stays, as in Unity.</summary>
    public static void Insert(Node node, Node target, HierarchyDropZone zone)
    {
        if (zone == HierarchyDropZone.Inside || target.Parent is not { } parent)
            target.Add(node);
        else
        {
            node.Parent?.Remove(node);
            parent.Insert(parent.Children.ToList().IndexOf(target) + (zone == HierarchyDropZone.After ? 1 : 0), node);
        }
    }

    /// <summary>A new node for a model or prefab asset, under <paramref name="parent"/> (the root when null).</summary>
    public static Node Instantiate(Workspace project, ProjectAssets assets, Scene scene, string key, Guid? parent = null) =>
        Kind(key) == AssetDropKind.Prefab ? project.Prefabs.Instantiate(scene, key, parent) : assets.Instantiate(scene, key, parent);

    /// <summary>Gives <paramref name="node"/> an Audio Source playing <paramref name="clip"/>, or points its existing one at the clip.</summary>
    public static void AddAudio(Node node, string clip)
    {
        var components = node.Components ?? new NodeComponents();
        node.Components = components with { Audio = (components.Audio ?? new AudioSourceSettings()) with { Clip = clip } };
    }

    /// <summary>A new node named after <paramref name="clip"/> with an Audio Source, at <paramref name="position"/> under the root.</summary>
    public static Node CreateAudioSource(Scene scene, string clip, Vector3 position)
    {
        var node = scene.Root.Add(new Node(Path.GetFileNameWithoutExtension(clip)));
        node.Transform.Position = position;
        AddAudio(node, clip);
        return node;
    }

    /// <summary>
    /// The material Unity would make for a texture dropped on a mesh: <c>Materials/&lt;texture name&gt;</c> with the texture as
    /// albedo, created the first time and reused after. A number follows the name when another material has it.
    /// </summary>
    public static string MaterialFor(ProjectAssets assets, string texture)
    {
        var stem = $"{MaterialFolder}/{Path.GetFileNameWithoutExtension(texture)}";
        var key = stem + ProjectAssets.MaterialExtension;
        for (var number = 2; File.Exists(assets.TextureFile(key)); number++)
        {
            if (Shows(key)) return key;
            key = $"{stem}-{number}{ProjectAssets.MaterialExtension}";
        }
        Directory.CreateDirectory(Path.GetDirectoryName(assets.TextureFile(key))!);
        assets.WriteMaterial(key, new SurfaceSettings { Albedo = texture }, overwrite: false);
        return key;

        bool Shows(string material)
        {
            // An instance follows its parent, so its texture is not its own to keep.
            try { return assets.ReadMaterial(material) is { Parent: null } settings && settings.Albedo == texture; }
            catch (Exception error) when (error is not OutOfMemoryException) { return false; }
        }
    }

    /// <summary>The nodes a material can be assigned to.</summary>
    public static Node[] TakingMaterial(IEnumerable<Node> nodes) => [.. nodes.Where(node => node.Components?.MeshRenderer is not null)];

    /// <summary>What came of dropping several files on the window. Models wait for their settings in a dialog.</summary>
    public static string ImportSummary(int files, int models, IReadOnlyList<string> failures)
    {
        var imported = files + models - failures.Count;
        var summary = models == 0 ? $"Imported {Files(imported)}" : files == 0 ? $"{Files(imported)} to import" : $"Imported or opened {Files(imported)}";
        return failures.Count == 0 ? summary : $"{summary}, {failures.Count} failed: {string.Join("; ", failures)}";

        static string Files(int count) => count == 1 ? "1 file" : $"{count} files";
    }
}
