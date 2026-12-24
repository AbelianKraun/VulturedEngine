using System.Numerics;
using System.Runtime.CompilerServices;
#if !VULTURED_BROWSER
using StbImageSharp;
#endif

namespace Vultured;

public sealed record MeshReport(string Name, int Parts, int Triangles, int Vertices, bool VertexColors, bool SecondUv, int MorphTargets, float CacheMisses)
{
    /// <summary>The triangles of each level of detail after the full mesh. A part with fewer levels counts with its last.</summary>
    public int[] LodTriangles { get; init; } = [];
}

/// <param name="Asset">The project material drawn instead, or null for the file's own.</param>
public sealed record MaterialReport(string Name, AlphaMode AlphaMode, bool DoubleSided, string[] Layers, string? Asset);

/// <param name="GpuBytes">Estimated video memory with its mip levels, as BC7 or BC5 blocks.</param>
public sealed record TextureReport(string Name, int Width, int Height, long FileBytes, long GpuBytes);

public sealed record SkeletonReport(string Name, int Bones);

/// <param name="Count">One for each mesh part that no skeleton moves.</param>
/// <param name="OneBody">They make up one body on the model's root.</param>
public sealed record ColliderReport(ModelCollider Shape, int Count, bool OneBody);

public sealed record ClipReport(string Name, float Duration, int Channels, bool Loop);

/// <summary>What a model file holds and what importing it with some settings gives. Needs no GPU.</summary>
public sealed record ModelReport
{
    public required string Name { get; init; }
    public required int Nodes { get; init; }
    public required MeshReport[] Meshes { get; init; }
    public required MaterialReport[] Materials { get; init; }
    public required TextureReport[] Textures { get; init; }
    public required SkeletonReport[] Skeletons { get; init; }
    public required ClipReport[] Clips { get; init; }
    /// <summary>The animations of the file before the import settings chose among them. Empty for an imported asset read by a script.</summary>
    public ClipReport[] SourceClips { get; init; } = [];
    public required string[] Variants { get; init; }
    public required string[] Cameras { get; init; }
    public required string[] Lights { get; init; }
    /// <summary>The colliders its import settings give the model in a scene, or null for none.</summary>
    public ColliderReport? Colliders { get; init; }
    /// <summary>What the scene draws: a mesh on several nodes counts once per node.</summary>
    public required int Triangles { get; init; }
    public required int Vertices { get; init; }
    /// <summary>In meters, at rest, relative to where the model is placed.</summary>
    public required Vector3 BoundsMin { get; init; }
    public required Vector3 BoundsMax { get; init; }
    public Vector3 Size => BoundsMax - BoundsMin;
    /// <summary>Estimated video memory of the geometry and the textures.</summary>
    public required long GeometryBytes { get; init; }
    public long TextureBytes => Textures.Sum(texture => texture.GpuBytes);
    public long GpuBytes => GeometryBytes + TextureBytes;
    /// <summary>
    /// What the file is compressed with and the import undoes: "Draco geometry", "meshopt geometry", "quantized attributes",
    /// "WebP textures", "KTX2 ETC1S textures", "KTX2 UASTC textures". Empty for an imported asset read by a script.
    /// </summary>
    public string[] Compression { get; init; } = [];
    public required string[] MissingFiles { get; init; }
    public required ModelNote[] Notes { get; init; }

#if !VULTURED_BROWSER
    /// <summary>Reads a .gltf, .glb or .obj file. Missing images are listed, where an import stops at them.</summary>
    /// <param name="settings">Settings to import with, or null for the defaults.</param>
    public static ModelReport Read(string path, ModelImportSettings? settings = null) => Read(path, settings, null);

    internal static ModelReport Read(string path, ModelImportSettings? settings, Func<string, string?>? findMaterial)
    {
        var missing = new List<string>();
        var model = ModelImporter.ReadSource(path, missing.Add);
        return Create(WithSizeWarning(ModelProcessor.Apply(model, settings ?? new(), findMaterial)), missing) with { SourceClips = Describe(model.Animations) };
    }

#endif
    /// <summary>The model with a note when its size looks like a mistake.</summary>
    internal static ImportedModel WithSizeWarning(ImportedModel model)
    {
        var (minimum, maximum, _, _) = Measure(model);
        return SizeWarning(maximum - minimum, model.Skins.Count > 0, model.Settings ?? new()) is { } warning
            ? model with { Notes = [.. model.Notes, new(ModelNoteKind.Warning, warning)] } : model;
    }

    internal static ModelReport Create(ImportedModel model, IReadOnlyList<string>? missing = null)
    {
        var (minimum, maximum, triangles, vertices) = Measure(model);
        var notes = new List<ModelNote>(model.Notes);
        notes.AddRange((missing ?? []).Distinct().Select(file => new ModelNote(ModelNoteKind.Warning, $"The file '{file}' is missing. The import stops without it.")));
        var textures = model.Images.Select(image => Describe(image, notes)).ToArray();
        if (triangles == 0 && model.Animations.Count == 0) notes.Add(new(ModelNoteKind.Warning, "The model has no triangles."));
        return new()
        {
            Name = model.Name,
            Nodes = model.Nodes.Count,
            Meshes = [.. model.Meshes.Select(mesh => new MeshReport(mesh.Name, mesh.Primitives.Count,
                mesh.Primitives.Sum(primitive => primitive.Data.Indices.Count / 3), mesh.Primitives.Sum(primitive => primitive.Data.Vertices.Count),
                mesh.Primitives.Any(primitive => primitive.Data.Vertices.Any(vertex => vertex.HasColor)),
                mesh.Primitives.Any(primitive => primitive.Data.LightmapUvs is not null),
                mesh.Primitives.Select(primitive => primitive.MorphTargets.Count).DefaultIfEmpty().Max(),
                CacheMisses([.. mesh.Primitives.SelectMany(primitive => primitive.Data.Indices)]))
            {
                LodTriangles = [.. Enumerable.Range(0, mesh.Primitives.Select(primitive => primitive.Data.Lods.Count).DefaultIfEmpty().Max())
                    .Select(level => mesh.Primitives.Sum(primitive => primitive.Data.Lods is { Count: > 0 } lods
                        ? lods[Math.Min(level, lods.Count - 1)].Triangles : primitive.Data.Indices.Count / 3))],
            })],
            Materials = [.. model.Materials.Select(material => new MaterialReport(material.Name, material.AlphaMode, material.Layers.DoubleSided, LayerNames(material), material.Asset))],
            Textures = textures,
            Skeletons = [.. model.Skins.Select(skin => new SkeletonReport(skin.Name, skin.Joints.Count))],
            Clips = Describe(model.Animations),
            Variants = [.. model.Variants],
            Cameras = [.. model.Cameras.Select(camera => camera.Name)],
            Lights = [.. model.Lights.Select(light => light.Name)],
            Colliders = model.Settings is { Collider: not ModelCollider.None } settings
                ? new(settings.Collider, model.Nodes.Where(ModelHierarchy.TakesCollider).Sum(node => model.Meshes[node.Mesh].Primitives.Count), settings.OneBody) : null,
            Triangles = triangles,
            Vertices = vertices,
            BoundsMin = minimum,
            BoundsMax = maximum,
            GeometryBytes = model.Meshes.SelectMany(mesh => mesh.Primitives).Sum(primitive =>
                (long)primitive.Data.Vertices.Count * Unsafe.SizeOf<Vertex>() + (primitive.Data.Indices.Count + primitive.Data.Lods.Sum(lod => (long)lod.Indices.Length)) * sizeof(uint)
                + (long)primitive.Data.SkinWeights.Count * SkinBytes),
            Compression = [.. model.Compression],
            MissingFiles = [.. (missing ?? []).Distinct()],
            Notes = [.. notes],
        };
    }

    private static ClipReport[] Describe(IEnumerable<AnimationClip> clips) =>
        [.. clips.Select(clip => new ClipReport(clip.Name, clip.Duration, clip.Channels.Count, clip.Loop))];

    /// <summary>Four joints and four weights of 4 bytes, as skinning reads them.</summary>
    private const int SkinBytes = 32;
    private const int CacheSize = 16;

    /// <summary>Vertices transformed per triangle with a first-in first-out cache of 16: 3 is the worst, about 0.6 the best.</summary>
    internal static float CacheMisses(IReadOnlyList<uint> indices)
    {
        if (indices.Count == 0) return 0;
        var cache = new Queue<uint>();
        var misses = 0;
        foreach (var index in indices)
        {
            if (cache.Contains(index)) continue;
            misses++;
            cache.Enqueue(index);
            if (cache.Count > CacheSize) cache.Dequeue();
        }
        return misses * 3f / indices.Count;
    }

    private static string[] LayerNames(ImportedMaterial material)
    {
        var layers = material.Layers;
        return [.. new (string Name, bool Used)[]
        {
            ("clear coat", layers.ClearCoat > 0), ("sheen", layers.SheenColor != Vector3.Zero), ("anisotropy", layers.Anisotropy != 0),
            ("transmission", layers.Transmission > 0), ("volume", layers.Thickness > 0), ("iridescence", layers.Iridescence > 0),
            ("index of refraction", layers.IndexOfRefraction != 1.5f), ("emission", material.EmissiveColor is { } emission && emission != Vector3.Zero),
        }.Where(layer => layer.Used).Select(layer => layer.Name)];
    }

    /// <summary>
    /// The size warning, for the models whose size nobody has set: a person of 180 m comes from a file in centimeters.
    /// </summary>
    internal static string? SizeWarning(Vector3 size, bool skinned, ModelImportSettings settings)
    {
        var largest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        if (largest <= 0 || settings.Factor != 1) return null;
        var (small, large) = skinned ? (0.05f, 20f) : (0.01f, 200f);
        if (largest >= small && largest <= large) return null;
        var advice = largest > large ? "If the file is in centimeters, set its unit to Centimeters." : "If it was exported at the wrong scale, raise Scale.";
        return FormattableString.Invariant($"The model is {largest:0.####} m across, which looks like a unit mistake. {advice}");
    }

    private static TextureReport Describe(ImportedImage image, List<ModelNote> notes)
    {
        using var stream = new MemoryStream(image.Content, writable: false);
        // Cooked models hold KTX2 images.
        if (CookedTexture.IsKtx2(image.Content)
#if !VULTURED_BROWSER
            && !BasisTexture.Is(image.Content)
#endif
            )
        {
            var cooked = CookedTexture.ReadData(stream);
            return new(image.Name, cooked.Width, cooked.Height, image.Content.Length, cooked.Levels.Sum(level => (long)level.Length));
        }
#if VULTURED_BROWSER
        return new(image.Name, 0, 0, image.Content.Length, 0);
#else
        if (ReadSize(image.Content, stream) is not { } info)
        {
            notes.Add(new(ModelNoteKind.Warning, $"The image '{image.Name}' is not a PNG, JPEG, WebP, KTX2, TGA or BMP image, so the import stops at it."));
            return new(image.Name, 0, 0, image.Content.Length, 0);
        }
        long bytes = 0;
        for (var (width, height) = (info.Width, info.Height); ; (width, height) = (Math.Max(1, width / 2), Math.Max(1, height / 2)))
        {
            bytes += (long)((width + 3) / 4) * ((height + 3) / 4) * 16;
            if (width == 1 && height == 1) break;
        }
        return new(image.Name, info.Width, info.Height, image.Content.Length, bytes);

        static (int Width, int Height)? ReadSize(byte[] content, Stream stream)
        {
            if (WebP.Is(content)) return WebP.ReadSize(content) is var webp ? (webp.Width, webp.Height) : null;
            if (BasisTexture.Is(content)) return BasisTexture.ReadInfo(content) is var basis ? (basis.Width, basis.Height) : null;
            return ImageInfo.FromStream(stream) is { } info ? (info.Width, info.Height) : null;
        }
#endif
    }

    private static (Vector3 Minimum, Vector3 Maximum, int Triangles, int Vertices) Measure(ImportedModel model)
    {
        var (minimum, maximum) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        var (triangles, vertices) = (0, 0);
        var worlds = new Matrix4x4[model.Nodes.Count];
        var parts = new List<int>();
        foreach (var root in model.Roots) Place(root, Matrix4x4.Identity);
        foreach (var index in parts)
        {
            var node = model.Nodes[index];
            var skin = node.Skin >= 0 ? model.Skins[node.Skin] : null;
            var joints = skin?.Joints.Select((joint, i) => skin.InverseBindMatrices[i] * worlds[joint]).ToArray();
            foreach (var primitive in model.Meshes[node.Mesh].Primitives)
            {
                triangles += primitive.Data.Indices.Count / 3;
                vertices += primitive.Data.Vertices.Count;
                for (var i = 0; i < primitive.Data.Vertices.Count; i++)
                {
                    var position = primitive.Data.Vertices[i].Position;
                    position = joints is not null && primitive.Data.SkinWeights.Count > i
                        ? Skinned(position, primitive.Data.SkinWeights[i], joints) : Vector3.Transform(position, worlds[index]);
                    minimum = Vector3.Min(minimum, position);
                    maximum = Vector3.Max(maximum, position);
                }
            }
        }
        return vertices == 0 ? default : (minimum, maximum, triangles, vertices);

        void Place(int index, Matrix4x4 parent)
        {
            var node = model.Nodes[index];
            worlds[index] = Matrix4x4.CreateScale(node.Scale) * Matrix4x4.CreateFromQuaternion(node.Rotation) * Matrix4x4.CreateTranslation(node.Translation) * parent;
            if (node.Mesh >= 0) parts.Add(index);
            foreach (var child in node.Children) Place(child, worlds[index]);
        }

        static Vector3 Skinned(Vector3 position, SkinWeights skin, Matrix4x4[] joints)
        {
            var sum = Vector3.Zero;
            foreach (var (joint, weight) in ((int, float)[])[(skin.J0, skin.Weights.X), (skin.J1, skin.Weights.Y), (skin.J2, skin.Weights.Z), (skin.J3, skin.Weights.W)])
                if (weight > 0 && joint < joints.Length) sum += Vector3.Transform(position, joints[joint]) * weight;
            return sum;
        }
    }
}
