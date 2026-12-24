using System.Numerics;

namespace Vultured;

/// <summary>
/// An imported model loaded onto the GPU: a node tree plus the meshes and textures it uses.
/// Add <see cref="Root"/> to a scene; dispose the model after the renderer stops drawing it.
/// Source files are decoded by importers. This class uploads their geometry and materials.
/// </summary>
public sealed class Model : IDisposable
{
    private readonly List<IDisposable> _resources = [];
    private readonly Dictionary<int, SkinPose> _poses = [];

    public Node Root { get; }

    /// <summary>Animation clips from the file, for CPU sampling through a <see cref="Skeleton"/>.</summary>
    public IReadOnlyList<AnimationClip> Animations { get; }

    /// <summary>One skeleton per skin in the file.</summary>
    public IReadOnlyList<Skeleton> Skeletons { get; }

    /// <summary>Names of the file's material variants.</summary>
    public IReadOnlyList<string> Variants { get; private init; } = [];

    private readonly Dictionary<Node, Material[]> _variants = [];

    /// <summary>Draws every part under <see cref="Root"/> with the materials of a variant, or with the file's own for null.</summary>
    /// <exception cref="ArgumentException">The model has no such variant.</exception>
    public void SetVariant(string? name)
    {
        var index = name is null ? 0 : Variants.ToList().IndexOf(name) + 1;
        if (name is not null && index == 0) throw new ArgumentException($"The model has no variant '{name}'.", nameof(name));
        foreach (var (node, materials) in _variants) node.MeshRenderer!.Material = materials[index];
    }

    /// <summary>The material a part shows with a variant; a name the model does not have gives its own.</summary>
    internal Material? MaterialOf(Node part, string? variant)
    {
        var index = 0;
        for (var i = 0; variant is not null && i < Variants.Count; i++) if (Variants[i] == variant) index = i + 1;
        return _variants.TryGetValue(part, out var materials) ? materials[index] : part.MeshRenderer?.Material;
    }

    /// <summary>The pose shared by the rendered primitives using this skin.</summary>
    public SkinPose GetSkinPose(int skinIndex) => GetPose(skinIndex);

    private Model(string name, IReadOnlyList<AnimationClip> animations, IReadOnlyList<Skeleton> skeletons)
    {
        Root = new Node(name);
        Animations = animations;
        Skeletons = skeletons;
    }

    public static Model Load(GraphicsDevice gd, Renderer renderer, string path) =>
        Create(gd, renderer, GltfImporter.Import(path));

    /// <summary>Uploads already imported data.</summary>
    public static Model Create(GraphicsDevice gd, Renderer renderer, ImportedModel data) => Create(gd, renderer, data, null);

    /// <param name="findMaterial">The project material behind <see cref="ImportedMaterial.Asset"/>, which its owner disposes; null draws the file's own.</param>
    internal static Model Create(GraphicsDevice gd, Renderer renderer, ImportedModel data, Func<string, Material?>? findMaterial)
    {
        var model = new Model(data.Name, data.Animations, [.. data.Skins.Select((_, i) => new Skeleton(data, i))]) { Variants = data.Variants };
        var uploader = new Uploader(gd, renderer, data, model, findMaterial);
        try
        {
            foreach (var root in data.Roots)
                model.Root.Add(uploader.Convert(root));
        }
        catch
        {
            model.Dispose();
            throw;
        }
        return model;
    }

    /// <summary>Applies a clip to this model's skins. A null clip restores the default pose.</summary>
    public void SampleAnimation(AnimationClip? clip, float time, bool loop = true)
    {
        foreach (var pose in _poses.Values) pose.Sample(clip, time, loop);
    }

    private SkinPose GetPose(int index)
    {
        if (!_poses.TryGetValue(index, out var pose))
            _poses.Add(index, pose = new SkinPose(Skeletons[index]));
        return pose;
    }

    /// <summary>A model with no GPU content, for tests of code that only manages models.</summary>
    internal static Model Empty(string name) => new(name, [], []);

    /// <summary>
    /// The node at a <see cref="ModelHierarchy"/> path such as <c>0/2</c>, the part after <c>#</c> in a <c>glb:</c> key,
    /// or null when the model has no such node.
    /// </summary>
    public Node? FindPart(string path)
    {
        var part = Root;
        foreach (var segment in path.Split('/'))
        {
            if (!int.TryParse(segment, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                    out var index) || index >= part.Children.Count)
                return null;
            part = part.Children[index];
        }
        return part;
    }

    /// <summary>First node in depth-first order with this name, or null.</summary>
    public Node? FindNode(string name) => Find(Root, name);

    private static Node? Find(Node node, string name)
    {
        if (node.Name == name) return node;
        foreach (var child in node.Children)
            if (Find(child, name) is { } found) return found;
        return null;
    }

    public void Dispose()
    {
        foreach (var resource in _resources) resource.Dispose();
        _resources.Clear();
    }

    private sealed class Uploader(GraphicsDevice gd, Renderer renderer, ImportedModel data, Model model, Func<string, Material?>? findMaterial)
    {
        private readonly Dictionary<(int Mesh, int Primitive, string Weights), Mesh> _meshes = [];
        private readonly Dictionary<int, Material> _materials = [];
        private readonly Dictionary<(int Image, bool Srgb, TextureSampling? Sampling), Texture> _textures = [];
        private Texture? _white;
        private Material? _defaultMaterial;
        /// <summary>How the material being made samples its maps.</summary>
        private TextureSampling? _sampling;

        public Node Convert(int index)
        {
            var source = data.Nodes[index];
            var node = new Node(source.Name);
            node.Transform.Scale = source.Scale;
            node.Transform.Rotation = source.Rotation;
            node.Transform.Position = source.Translation;

            if (source.Mesh >= 0)
            {
                var primitives = data.Meshes[source.Mesh].Primitives;
                for (var i = 0; i < primitives.Count; i++)
                {
                    var mesh = GetMesh(source.Mesh, i, source.MorphWeights);
                    var material = GetMaterial(primitives[i].Material);
                    var target = primitives.Count == 1 ? node : node.Add(new Node($"{node.Name} part {i}"));
                    var renderer = target.AddMeshRenderer(mesh, material);
                    if (primitives[i].VariantMaterials.Count > 0)
                        model._variants[target] = [material, .. data.Variants.Select(variant => GetMaterial(primitives[i].MaterialFor(data, variant)))];
                    if (source.Skin >= 0)
                    {
                        var pose = model.GetPose(source.Skin);
                        if (mesh.Skin is not { } skin || skin.Bounds.RequiredJoints > pose.JointMatrices.Length)
                            throw new InvalidDataException($"Mesh '{source.Name}' has missing or invalid influences for its glTF skin.");
                        // glTF joint transforms already place the mesh in model space.
                        renderer.Skin = pose;
                        renderer.SkinSpace = model.Root;
                    }
                }
            }

            foreach (var child in source.Children) node.Add(Convert(child));
            return node;
        }

        private Mesh GetMesh(int meshIndex, int primitiveIndex, IReadOnlyList<float> morphWeights)
        {
            // Two nodes may draw one mesh with morph weights of their own.
            var key = (meshIndex, primitiveIndex, string.Join(' ', morphWeights));
            if (_meshes.TryGetValue(key, out var cached)) return cached;
            var mesh = Mesh.Create(gd, data.Meshes[meshIndex].Primitives[primitiveIndex].Data, morphWeights);
            model._resources.Add(mesh);
            _meshes[key] = mesh;
            return mesh;
        }

        private Material GetMaterial(int index)
        {
            if (index < 0)
            {
                if (_defaultMaterial is null)
                {
                    _defaultMaterial = renderer.CreateMaterial(White());
                    model._resources.Add(_defaultMaterial);
                }
                return _defaultMaterial;
            }
            if (_materials.TryGetValue(index, out var cached)) return cached;

            var source = data.Materials[index];
            if (source.Asset is { } asset && findMaterial?.Invoke(asset) is { } shared) return _materials[index] = shared;
            _sampling = source.Sampling;
            var material = renderer.CreateMaterial(
                source.BaseColorImage >= 0 ? GetTexture(source.BaseColorImage, srgb: true) : White(),
                source.BaseColor,
                Linear(source.NormalImage),
                Linear(source.MetallicRoughnessImage),
                Linear(source.OcclusionImage),
                source.EmissiveImage >= 0 ? GetTexture(source.EmissiveImage, srgb: true) : null,
                source.LayerMaps is { } maps ? new MaterialLayerMaps(
                    Linear(maps.ClearCoat), Linear(maps.ClearCoatRoughness), Linear(maps.ClearCoatNormal),
                    maps.SheenColor >= 0 ? GetTexture(maps.SheenColor, srgb: true) : null,
                    Linear(maps.SheenRoughness), Linear(maps.Anisotropy), Linear(maps.Transmission),
                    Linear(maps.Thickness), Linear(maps.Iridescence), Linear(maps.IridescenceThickness)) : null);
            material.Layers = source.Layers;
            material.Uv = source.Uv;
            material.NormalUv = source.NormalUv;
            if (source.NormalStrength is { } bend) material.NormalStrength = bend;
            if (source.OcclusionStrength is { } occlusion) material.OcclusionStrength = occlusion;
            if (source.EmissiveColor is { } emissive) material.EmissiveColor = emissive;
            if (source.Metallic is { } metallic) material.Metallic = metallic;
            if (source.Roughness is { } roughness) material.Roughness = roughness;
            material.AlphaMode = source.AlphaMode;
            material.AlphaCutoff = source.AlphaCutoff;
            model._resources.Add(material);
            _materials[index] = material;
            return material;
        }

        private Texture? Linear(int image) => image >= 0 ? GetTexture(image, srgb: false) : null;

        private Texture GetTexture(int image, bool srgb)
        {
            if (_textures.TryGetValue((image, srgb, _sampling), out var cached)) return cached;
            using var stream = new MemoryStream(data.Images[image].Content, writable: false);
            var texture = Texture.FromStream(gd, stream, srgb, null, null, overrideKtxColorSpace: true, _sampling, data.Images[image].Reopen);
            model._resources.Add(texture);
            _textures[(image, srgb, _sampling)] = texture;
            return texture;
        }

        private Texture White()
        {
            if (_white is null)
            {
                _white = Texture.SolidColor(gd, Vector4.One);
                model._resources.Add(_white);
            }
            return _white;
        }
    }
}
