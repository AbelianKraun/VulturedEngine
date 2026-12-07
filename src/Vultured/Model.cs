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
    private readonly Dictionary<int, Node> _nodes = [];

    public Node Root { get; }

    /// <summary>Animation clips from the file, for CPU sampling through a <see cref="Skeleton"/>.</summary>
    public IReadOnlyList<AnimationClip> Animations { get; }

    /// <summary>One skeleton per skin in the file.</summary>
    public IReadOnlyList<Skeleton> Skeletons { get; }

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
    public static Model Create(GraphicsDevice gd, Renderer renderer, ImportedModel data)
    {
        var model = new Model(data.Name, data.Animations, [.. data.Skins.Select((_, i) => new Skeleton(data, i))]);
        var uploader = new Uploader(gd, renderer, data, model);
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

    /// <summary>Creates an independent transform tree and pose. The source model owns the shared GPU resources.</summary>
    public ModelInstance CreateInstance()
    {
        var copies = new Dictionary<Node, Node>();
        var poses = new Dictionary<SkinPose, SkinPose>();
        var root = Copy(Root);
        foreach (var (source, target) in copies)
            if (source.MeshRenderer?.SkinSpace is { } skinSpace) target.MeshRenderer!.SkinSpace = copies[skinSpace];
        var animated = _nodes.ToDictionary(entry => entry.Key, entry => copies[entry.Value]);
        return new ModelInstance(root, Animations, animated, poses.Values.ToArray());

        Node Copy(Node source)
        {
            var target = new Node(source.Name) { Visible = source.Visible };
            if (source.MeshRenderer is { } renderer) target.AddMeshRenderer(renderer.Mesh, renderer.Material);
            target.Transform.Position = source.Transform.Position;
            target.Transform.Rotation = source.Transform.Rotation;
            target.Transform.Scale = source.Transform.Scale;
            copies.Add(source, target);
            if (source.MeshRenderer?.Skin is { } skin)
            {
                if (!poses.TryGetValue(skin, out var pose)) poses[skin] = pose = new SkinPose(skin.Skeleton);
                target.MeshRenderer!.Skin = pose;
            }
            foreach (var child in source.Children) target.Add(Copy(child));
            return target;
        }
    }

    private SkinPose GetPose(int index)
    {
        if (!_poses.TryGetValue(index, out var pose))
            _poses.Add(index, pose = new SkinPose(Skeletons[index]));
        return pose;
    }

    /// <summary>A model with no GPU content, for tests of code that only manages models.</summary>
    internal static Model Empty(string name) => new(name, [], []);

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

    private sealed class Uploader(GraphicsDevice gd, Renderer renderer, ImportedModel data, Model model)
    {
        private readonly Dictionary<(int Mesh, int Primitive), Mesh> _meshes = [];
        private readonly Dictionary<int, Material> _materials = [];
        private readonly Dictionary<(int Image, bool Srgb), Texture> _textures = [];
        private Texture? _white;
        private Material? _defaultMaterial;

        public Node Convert(int index)
        {
            var source = data.Nodes[index];
            var node = new Node(source.Name);
            model._nodes.Add(index, node);
            node.Transform.Scale = source.Scale;
            node.Transform.Rotation = source.Rotation;
            node.Transform.Position = source.Translation;

            if (source.Mesh >= 0)
            {
                var primitives = data.Meshes[source.Mesh].Primitives;
                for (var i = 0; i < primitives.Count; i++)
                {
                    var mesh = GetMesh(source.Mesh, i);
                    var material = GetMaterial(primitives[i].Material);
                    var target = primitives.Count == 1 ? node : node.Add(new Node($"{node.Name} part {i}"));
                    var renderer = target.AddMeshRenderer(mesh, material);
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

        private Mesh GetMesh(int meshIndex, int primitiveIndex)
        {
            if (_meshes.TryGetValue((meshIndex, primitiveIndex), out var cached)) return cached;
            var mesh = Mesh.Create(gd, data.Meshes[meshIndex].Primitives[primitiveIndex].Data);
            model._resources.Add(mesh);
            _meshes[(meshIndex, primitiveIndex)] = mesh;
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
            if (_textures.TryGetValue((image, srgb), out var cached)) return cached;
            using var stream = new MemoryStream(data.Images[image].Content, writable: false);
            var texture = Texture.FromStream(gd, stream, srgb, null, null, overrideKtxColorSpace: true);
            model._resources.Add(texture);
            _textures[(image, srgb)] = texture;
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
