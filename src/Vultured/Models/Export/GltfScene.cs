using System.Numerics;

namespace Vultured;

/// <summary>Collects nodes of a scene into an <see cref="ImportedModel"/> for <see cref="GltfWriter"/>.</summary>
internal sealed class GltfScene
{
    /// <summary>A model instance in the scene: the scene node of each of the file's nodes.</summary>
    private sealed record Instance(ImportedModel Model, Node Group, Node?[] Nodes)
    {
        public Dictionary<Node, int> Parts { get; } = [];
    }

    private readonly GltfSource _source;
    private readonly GltfExportSettings _settings;
    private readonly List<ImportedNode> _nodes = [];
    private readonly Dictionary<Node, int> _ids = [];
    private readonly List<ImportedMesh> _meshes = [];
    private readonly Dictionary<(MeshData Data, int Material, bool Colors, object? Part), int> _meshIds = [];
    private readonly Dictionary<MeshData, MeshData> _uncolored = new(ReferenceEqualityComparer.Instance);
    private readonly List<ImportedMaterial> _materials = [];
    private readonly Dictionary<GltfSurface, int> _materialIds = [];
    private readonly List<ImportedImage> _images = [];
    private readonly Dictionary<GltfImage, int> _imageIds = [];
    private readonly List<ImportedCamera> _cameras = [];
    private readonly List<ImportedLight> _lights = [];
    private readonly List<ImportedSkin> _skins = [];
    private readonly List<AnimationClip> _clips = [];
    private readonly List<string> _variants = [];
    private readonly List<ModelNote> _notes = [];
    private readonly Dictionary<(Node Group, string Asset), Instance?> _instances = [];

    private GltfScene(GltfSource source, GltfExportSettings settings) => (_source, _settings) = (source, settings);

    /// <param name="roots">The nodes to export with everything below them. A node below another one of the list is exported once.</param>
    /// <param name="terrain">The scene whose terrain is exported too, or null.</param>
    /// <param name="clip">Makes one more clip from the number each node got and what was taken from the topmost positions.</param>
    public static GltfExport Export(string name, IReadOnlyList<Node> roots, GltfSource source, GltfExportSettings? settings = null, Scene? terrain = null,
        Func<IReadOnlyDictionary<Node, int>, Vector3, AnimationClip>? clip = null)
    {
        settings ??= new();
        settings.Validate();
        return GltfWriter.Write(new GltfScene(source, settings).Collect(name, roots, terrain, clip), settings);
    }

    private ImportedModel Collect(string name, IReadOnlyList<Node> roots, Scene? terrain, Func<IReadOnlyDictionary<Node, int>, Vector3, AnimationClip>? clip)
    {
        var chosen = roots.Distinct().Where(node => !roots.Any(other => other != node && IsBelow(node, other))).ToArray();
        // The wrapper comes first, and its children are known at the end.
        var turned = _settings.Scale != 1 || _settings.Axes != GltfAxes.YUp;
        if (turned) _nodes.Add(new(name, Vector3.Zero, Turn(), new(_settings.Scale), -1, [], -1, -1));
        var parent = turned ? 0 : -1;
        var origin = _settings.AtOrigin && chosen.Length > 0 ? chosen[0].WorldMatrix.Translation : Vector3.Zero;
        var top = new List<int>();
        foreach (var node in chosen)
            if (Add(node, parent, origin, top: true) is { } id) top.Add(id);
        if (terrain is not null && _settings.ApplyModifiers && AddTerrain(terrain, parent, origin) is { } ground) top.Add(ground);
        if (top.Count == 0) throw new ArgumentException("There is nothing to export: the nodes are hidden, or there are none.");
        if (turned) _nodes[0] = _nodes[0] with { Children = top };
        foreach (var (node, id) in _ids)
        {
            var canvas = _source.Canvas(node);
            AddMesh(node, id, canvas is { Quad: null } own ? own.Surface : null);
            if (canvas is { Quad: { } quad } screen) AddCanvas(node, id, quad, screen.Surface);
        }
        if (_settings.Animations) foreach (var instance in _instances.Values.OfType<Instance>().ToArray()) AddClips(instance);
        if (clip is not null) _clips.Add(clip(_ids, origin));
        return new(name, _nodes, turned ? [0] : top, _meshes, _materials, _images, _skins, _clips)
        {
            Cameras = _cameras, Lights = _lights, Variants = _variants, Notes = _notes,
        };
    }

    private Quaternion Turn() => _settings.Axes switch
    {
        GltfAxes.YUpFrontPlusZ => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI),
        GltfAxes.ZUp => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
        _ => Quaternion.Identity,
    };

    private static bool IsBelow(Node node, Node other)
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            if (parent == other) return true;
        return false;
    }

    private void Warn(string message) => Note(new(ModelNoteKind.Warning, message));
    private void Info(string message) => Note(new(ModelNoteKind.Info, message));

    private void Note(ModelNote note)
    {
        if (!_notes.Contains(note)) _notes.Add(note);
    }

    private int? Add(Node node, int parent, Vector3 origin, bool top)
    {
        if (!node.Visible && !_settings.IncludeHidden) return null;
        var (position, rotation, scale) = (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale);
        if (top)
        {
            // Its parents stay behind, so what they do to it goes into its own transform.
            if (node.Parent is not null && !node.Parent.WorldMatrix.IsIdentity)
            {
                if (Matrix4x4.Decompose(node.WorldMatrix, out var worldScale, out var worldRotation, out var worldPosition))
                    (position, rotation, scale) = (worldPosition, worldRotation, worldScale);
                else Warn($"'{node.Name}' is skewed or flattened by the nodes above it, which glTF cannot store: it is exported with its own transform.");
            }
            position -= origin;
        }
        var id = _nodes.Count;
        _ids[node] = id;
        _nodes.Add(new(node.Name, position, rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(rotation) : Quaternion.Identity, scale, parent, [], -1, -1));
        Presentation(node, id);
        // An exported node is a snapshot, so what a component adds while the game runs comes along.
        var children = new List<int>();
        foreach (var child in node.Children)
            if (Add(child, id, origin, top: false) is { } added) children.Add(added);
        _nodes[id] = _nodes[id] with { Children = children };
        return id;
    }

    private void Presentation(Node node, int id)
    {
        if (node.Components is not { } components) return;
        // Distances and brightness are in the file's units, and a node's scale does not reach them.
        var unit = _settings.Scale;
        if (components.Camera is { } camera && _settings.Cameras)
        {
            var perspective = camera.Projection == ProjectionMode.Perspective;
            _cameras.Add(new(node.Name, perspective ? camera.FieldOfView : 0, camera.OrthographicSize * unit, camera.Near * unit, camera.Far * unit));
            _nodes[id] = _nodes[id] with { Camera = _cameras.Count - 1 };
        }
        ImportedLight? light = components switch
        {
            { DirectionalLight: { } sun } => new(node.Name, LightType.Directional, sun.Color, sun.Intensity, 0, 0, 0),
            { PointLight: { } point } => new(node.Name, LightType.Point, point.Color, point.Intensity * unit * unit, point.Range * unit, 0, 0),
            { SpotLight: { } spot } => new(node.Name, LightType.Spot, spot.Color, spot.Intensity * unit * unit, spot.Range * unit, spot.InnerAngle, spot.OuterAngle),
            _ => null,
        };
        if (light is not null && _settings.Lights)
        {
            _lights.Add(light);
            _nodes[id] = _nodes[id] with { Light = _lights.Count - 1 };
            if ((components.PointLight?.Cookie ?? components.PointLight?.Profile ?? components.SpotLight?.Cookie ?? components.SpotLight?.Profile) is not null)
                Info($"The light '{node.Name}' loses its cookie or light profile, which glTF lights do not have.");
        }
        foreach (var (part, name) in new (object?, string)[]
        {
            (components.AreaLight, "area light"), (components.Sprite, "sprite"), (components.Tilemap, "tilemap"), (components.Particles, "particles"),
            (components.Trail, "trail"), (components.Decal, "decal"), (components.Flame, "flame"), (components.WorldText, "text"), (components.Water, "water"),
            (components.Fluid, "fluid"), (components.Light2D, "2D light"), (components.ElectricArc, "electric arc"),
            (components.DynamicLayers, "surface layers"),
        })
            if (part is not null) Info($"'{node.Name}' is exported without its {name}, which glTF has no form for.");
        if (components.Cloth is not null || components.SoftBody is not null) Info($"'{node.Name}' is exported in its rest shape, not as the simulation bends it.");
    }

    // ---- Meshes ------------------------------------------------------------------------------------------------

    /// <summary>The rectangle of a World canvas with its picture, on the node or, when that has a mesh, on one below it.</summary>
    private void AddCanvas(Node node, int id, MeshData quad, GltfSurface surface)
    {
        _meshes.Add(new(surface.Name, [new(quad, MaterialId(surface, node.Name))]));
        if (_nodes[id].Mesh < 0) _nodes[id] = _nodes[id] with { Mesh = _meshes.Count - 1 };
        else
        {
            _nodes.Add(new(surface.Name, Vector3.Zero, Quaternion.Identity, Vector3.One, id, [], _meshes.Count - 1, -1));
            _nodes[id] = _nodes[id] with { Children = [.. _nodes[id].Children, _nodes.Count - 1] };
        }
    }

    /// <param name="canvas">The World canvas that covers the mesh, in place of its material.</param>
    private void AddMesh(Node node, int id, GltfSurface? canvas)
    {
        if (node.MeshRenderer is null && node.Components?.Path is not { Geometry: not PathGeometry.None }) return;
        MeshData? data;
        bool made;
        GltfSurface? surface;
        try
        {
            data = _source.Mesh(node, out made);
            surface = canvas ?? _source.Surface(node);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            Warn($"'{node.Name}' is exported without its mesh: {error.Message}");
            return;
        }
        if (made && !_settings.ApplyModifiers) return;
        if (data is null || data.Vertices.Count == 0 || data.Indices.Count < 3)
        {
            Info($"'{node.Name}' has no triangles to export.");
            return;
        }
        if (surface is null)
        {
            Info($"'{node.Name}' has no material, so it is exported with a plain one.");
            surface = new("Default", new(), GltfMaps.None, TextureSampling.Default);
        }
        if (surface.Values.Layers is { Thickness: > 0, ObjectSpaceThickness: false } && node.WorldMatrix.GetDeterminant() is var volume && MathF.Abs(MathF.Abs(volume) - 1) > 0.01f)
            Info($"The glass of '{node.Name}' is as thick as its scale makes it: glTF measures thickness in the mesh's own units.");

        // What a model file holds beyond its triangles goes with a node that still draws them.
        var part = ModelPartKey.TryParse(node.Components?.MeshRenderer?.Mesh, out var key) && _source.Part(key) is { } primitive
            && primitive.Data.Vertices.Count == data.Vertices.Count && !made ? primitive : null;
        var instance = part is null ? null : InstanceOf(node, key);
        var material = MaterialId(surface, node.Name);
        var variants = part is null ? [] : Variants(node, part, key.Asset, material);
        var skin = part is not null && instance is not null && data.SkinWeights.Count > 0 ? AddSkin(instance, node) : -1;
        var colors = surface.Values.VertexColors;
        var meshKey = (data, material, colors, (object?)(part is { MorphTargets.Count: > 0 } || variants.Length > 0 ? part : null));
        if (!_meshIds.TryGetValue(meshKey, out var mesh))
        {
            var shape = colors ? data : Uncolored(data);
            _meshes.Add(new(node.Name, [new(shape, material) { MorphTargets = part?.MorphTargets ?? data.MorphTargets, VariantMaterials = variants }]));
            _meshIds[meshKey] = mesh = _meshes.Count - 1;
        }
        _nodes[id] = _nodes[id] with
        {
            Mesh = mesh, Skin = skin,
            MorphWeights = node.MeshRenderer?.MorphState is { } morphs && morphs.Weights.Length == _meshes[mesh].Primitives[0].MorphTargets.Count ? morphs.Authored(node)
                : part is { MorphTargets.Count: > 0 } && instance is not null && instance.Parts.TryGetValue(node, out var source) ? instance.Model.Nodes[source].MorphWeights : [],
        };
    }

    /// <summary>The mesh for a material that ignores vertex colors, which glTF materials cannot.</summary>
    private MeshData Uncolored(MeshData data)
    {
        if (!data.Vertices.Exists(vertex => vertex.HasColor)) return data;
        if (_uncolored.TryGetValue(data, out var plain)) return plain;
        plain = new() { LightmapUvs = data.LightmapUvs };
        plain.Vertices.AddRange(data.Vertices.Select(vertex => vertex with { Color = Vector4.One }));
        plain.Indices.AddRange(data.Indices);
        plain.SkinWeights.AddRange(data.SkinWeights);
        return _uncolored[data] = plain;
    }

    /// <summary>The materials of the model's variants, unless the node draws one that is not the model's.</summary>
    private int[] Variants(Node node, ImportedPrimitive part, string asset, int shown)
    {
        var model = _source.Model(asset);
        if (part.VariantMaterials.Count == 0 || node.Components!.Surface is not null || node.Components.MeshRenderer!.Overrides is not null
            || !ModelPartKey.TryParse(node.Components.MeshRenderer.Material, out var material) || material.Asset != asset) return [];
        foreach (var variant in model.Variants)
            if (!_variants.Contains(variant)) _variants.Add(variant);
        var result = new int[_variants.Count];
        Array.Fill(result, -1);
        for (var index = 0; index < model.Variants.Count; index++)
        {
            var id = MaterialId(_source.Imported(model, part.MaterialFor(model, model.Variants[index])), node.Name);
            if (id != shown) result[_variants.IndexOf(model.Variants[index])] = id;
        }
        return result;
    }

    // ---- Materials ---------------------------------------------------------------------------------------------

    private int MaterialId(GltfSurface surface, string node)
    {
        var name = surface.Name.Length > 0 ? surface.Name : node;
        NoteSurface(name, surface.Values);
        var values = surface.Values;
        // Only what the file takes tells two materials apart.
        var plain = surface with
        {
            Values = new()
            {
                BaseColor = values.BaseColor, Metallic = values.Metallic, Roughness = values.Roughness, AlphaMode = values.AlphaMode, AlphaCutoff = values.AlphaCutoff,
                NormalStrength = values.NormalStrength, OcclusionStrength = values.OcclusionStrength, EmissiveColor = values.EmissiveColor,
                UvTiling = values.UvTiling, UvOffset = values.UvOffset, UvRotation = values.UvRotation, SeparateNormalUv = values.SeparateNormalUv,
                NormalUvTiling = values.NormalUvTiling, NormalUvOffset = values.NormalUvOffset, NormalUvRotation = values.NormalUvRotation, Layers = values.Layers,
            },
        };
        if (_materialIds.TryGetValue(plain, out var id)) return id;
        var maps = surface.Maps;
        var layers = new ImportedLayerMaps(Map(maps.ClearCoat), Map(maps.ClearCoatRoughness), Map(maps.ClearCoatNormal), Map(maps.SheenColor), Map(maps.SheenRoughness),
            Map(maps.Anisotropy), Map(maps.Transmission), Map(maps.Thickness), Map(maps.Iridescence), Map(maps.IridescenceThickness));
        _materials.Add(new(name, values.BaseColor, Map(maps.BaseColor), Map(maps.Normal), Map(maps.MetallicRoughness),
            Map(maps.Occlusion), Map(maps.Emissive), values.Metallic, values.Roughness, values.OcclusionStrength, values.EmissiveColor, values.AlphaMode, values.AlphaCutoff)
        {
            Layers = values.Layers ?? MaterialLayers.Default, LayerMaps = layers, Uv = values.BaseUv, NormalUv = values.OwnNormalUv,
            NormalStrength = values.NormalStrength, Sampling = surface.Sampling,
        });
        return _materialIds[plain] = _materials.Count - 1;

        int Map(GltfImage? image)
        {
            if (image is null) return -1;
            if (_imageIds.TryGetValue(image, out var index)) return index;
            try
            {
                _images.Add(new(image.Name, image.Read()));
                index = _images.Count - 1;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                Warn($"The image '{image.Name}' of the material '{name}' is not exported: {error.Message}");
                index = -1;
            }
            return _imageIds[image] = index;
        }
    }

    private void NoteSurface(string name, SurfaceSettings values)
    {
        if (values.Shader is { } shader) Warn($"The material '{name}' draws with the shader '{shader}', which glTF cannot hold: it is exported with its base color, maps and PBR values.");
        else if (values.Graph is not null) Warn($"The material '{name}' draws with a surface graph, which glTF cannot hold: it is exported with its base color, maps and PBR values.");
        if (values.Projection != TextureProjection.Uv) Warn($"The maps of the material '{name}' are projected from three sides, and are exported on the mesh's own UVs.");
        if (values.ShadingModel != ShadingModel.Lit) Info($"The material '{name}' loses its toon shading.");
        if (values.OutlineWidth > 0) Info($"The material '{name}' loses its outline.");
        if (values.DisplacementMode != DisplacementMode.None && values.HeightMap is not null) Info($"The material '{name}' loses the relief of its height map.");
        if (values.UvScroll != Vector2.Zero || values.SeparateNormalUv && values.NormalUvScroll != Vector2.Zero) Info($"The maps of the material '{name}' no longer scroll.");
        if (values.Layers?.Subsurface == true) Info($"The material '{name}' loses its subsurface scattering.");
    }

    // ---- Skins and clips ---------------------------------------------------------------------------------------

    /// <summary>The model instance a part belongs to: the path in its key says how many levels up the group is.</summary>
    private Instance? InstanceOf(Node node, ModelPartKey key)
    {
        var levels = key.Path.Split('/').Count(segment => segment != "merged");
        var group = node;
        for (var level = 0; level < levels && group is not null; level++) group = group.Parent;
        if (group is null) return null;
        if (!_instances.TryGetValue((group, key.Asset), out var instance))
        {
            var model = _source.Model(key.Asset);
            instance = new(model, group, ModelHierarchy.Match(model, group));
            for (var id = 0; id < instance.Nodes.Length; id++)
                if (instance.Nodes[id] is { } matched && model.Nodes[id].Mesh >= 0)
                    foreach (var part in ModelHierarchy.Parts(model, id, matched)) instance.Parts[part] = id;
            _instances[(group, key.Asset)] = instance;
        }
        return instance!.Parts.ContainsKey(node) ? instance : null;
    }

    private readonly Dictionary<(Instance Instance, int Skin), int> _skinIds = [];

    private int AddSkin(Instance instance, Node node)
    {
        var index = instance.Model.Nodes[instance.Parts[node]].Skin;
        if (index < 0) return -1;
        if (!_settings.Skins)
        {
            Info($"'{node.Name}' is exported without its skeleton, in its bind pose.");
            return -1;
        }
        if (_skinIds.TryGetValue((instance, index), out var id)) return id;
        var skin = instance.Model.Skins[index];
        var joints = skin.Joints.Select(joint => instance.Nodes[joint] is { } bone && _ids.TryGetValue(bone, out var exported) ? exported : -1).ToArray();
        if (joints.Contains(-1))
        {
            Warn($"'{node.Name}' is exported without its skeleton, because some of its bones are not among the exported nodes. Export the whole model.");
            return _skinIds[(instance, index)] = -1;
        }
        _skins.Add(new(skin.Name, joints, skin.InverseBindMatrices));
        return _skinIds[(instance, index)] = _skins.Count - 1;
    }

    private void AddClips(Instance instance)
    {
        foreach (var clip in instance.Model.Animations)
        {
            var channels = new List<AnimationChannel>();
            foreach (var channel in clip.Channels)
            {
                // glTF has no sprite swaps and drawing orders.
                if (channel is SpriteSwapChannel or DrawOrderChannel || channel.Times.Length == 0 || instance.Nodes[channel.TargetNode] is not { } node) continue;
                if (channel is MorphWeightChannel)
                {
                    foreach (var part in ModelHierarchy.Parts(instance.Model, channel.TargetNode, node))
                        if (_ids.TryGetValue(part, out var shaped) && _nodes[shaped].MorphWeights.Count > 0) channels.Add(channel with { TargetNode = shaped });
                }
                else if (_ids.TryGetValue(node, out var id)) channels.Add(channel with { TargetNode = id });
            }
            if (channels.Count == 0) continue;
            var name = clip.Name;
            // Several copies of a model bring the same clips, each for its own nodes.
            if (_clips.Exists(other => other.Name == name)) name = $"{clip.Name} ({instance.Group.Name})";
            for (var number = 2; _clips.Exists(other => other.Name == name); number++) name = $"{clip.Name} ({instance.Group.Name} {number})";
            _clips.Add(new(name, channels) { Loop = clip.Loop });
        }
    }

    // ---- Terrain -----------------------------------------------------------------------------------------------

    private int? AddTerrain(Scene scene, int parent, Vector3 origin)
    {
        if (_source.Ground(scene) is not { } ground) return null;
        var (field, side) = (ground.Field, Math.Min(_settings.TerrainResolution, ground.Field.Samples - 1));
        var data = new MeshData();
        for (var z = 0; z <= side; z++)
        for (var x = 0; x <= side; x++)
        {
            var uv = new Vector2(x, z) / side;
            var at = field.Origin + uv * field.WorldSize;
            data.Vertices.Add(new(new(at.X, field.GetHeight(at.X, at.Y), at.Y), field.GetNormal(at.X, at.Y), uv, new(1, 0, 0, 1)));
        }
        for (var z = 0; z < side; z++)
        for (var x = 0; x < side; x++)
        {
            if (InHole(x, z)) continue;
            var corner = (uint)(z * (side + 1) + x);
            var below = corner + (uint)side + 1;
            data.Indices.AddRange([corner, below, corner + 1, corner + 1, below, below + 1]);
        }
        data.ComputeTangents();

        var size = _settings.TerrainTextureSize;
        var pixels = GltfGroundTexture.Bake(ground, Math.Max(1, size), out var roughness);
        GltfImage? image = null;
        var color = Vector4.One;
        if (size > 0) image = new(ground, "Terrain", () => GltfImages.Png(size, size, pixels));
        else color = new(GltfImages.ToLinear(pixels[0] / 255f), GltfImages.ToLinear(pixels[1] / 255f), GltfImages.ToLinear(pixels[2] / 255f), 1);
        var material = MaterialId(new("Terrain", new() { BaseColor = color, Roughness = roughness }, new() { BaseColor = image },
            TextureSampling.Default with { Wrap = TextureWrap.Clamp }), "Terrain");
        _meshes.Add(new("Terrain", [new(data, material)]));
        _nodes.Add(new("Terrain", -origin, Quaternion.Identity, Vector3.One, parent, [], _meshes.Count - 1, -1));
        if (scene.Grass is not null || scene.Landscape is { } land && (land.Conifers || land.Broadleaves || land.Bushes))
            Info("The grass, trees and bushes that grow on the terrain are not exported.");
        return _nodes.Count - 1;

        // A coarser quad goes when any cell under it is cut, so that no hole closes.
        bool InHole(int x, int z)
        {
            var cells = field.Samples - 1;
            var (left, top) = (x * cells / side, z * cells / side);
            return field.Holes.AnyIn(new(left, top, ((x + 1) * cells + side - 1) / side - left, ((z + 1) * cells + side - 1) / side - top));
        }
    }
}

/// <summary>Bakes the painted layers of a terrain into one image, as they look from above.</summary>
internal static class GltfGroundTexture
{
    public static byte[] Bake(GltfGround ground, int size, out float roughness)
    {
        var texel = ground.Field.WorldSize / size;
        // A layer whose texels are finer than the image's is averaged first, so that it does not shimmer.
        var layers = ground.Layers.Select(layer =>
        {
            var wanted = Math.Clamp((int)MathF.Ceiling(1 / (layer.Tiling * texel)), 1, layer.Size);
            return (Pixels: wanted == layer.Size ? layer.Rgba : GltfImages.Shrink(layer.Rgba, layer.Size, layer.Size, wanted, wanted, srgb: true), Size: wanted, layer.Tiling, layer.Roughness, layer.Tint);
        }).ToArray();
        var pixels = new byte[size * size * 4];
        var total = 0.0;
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var at = ground.Field.Origin + new Vector2(x + 0.5f, y + 0.5f) * texel;
            var weights = ground.Splat.Sample(at.X, at.Y);
            var (color, rough, sum) = (Vector3.Zero, 0f, 0f);
            for (var index = 0; index < layers.Length; index++)
            {
                if (weights[index] <= 0) continue;
                var layer = layers[index];
                var (tone, height) = Sample(layer.Pixels, layer.Size, at * layer.Tiling);
                // The higher layer wins where two meet, as on screen, only less sharply.
                var weight = weights[index] * (0.3f + height);
                color += tone * layer.Tint * weight;
                rough += layer.Roughness * weight;
                sum += weight;
            }
            if (sum > 0) (color, rough) = (color / sum, rough / sum);
            total += rough;
            var to = (y * size + x) * 4;
            for (var channel = 0; channel < 3; channel++) pixels[to + channel] = (byte)MathF.Round(Math.Clamp(GltfImages.ToSrgb(color[channel]), 0, 1) * 255);
            pixels[to + 3] = 255;
        }
        roughness = (float)(total / (size * (double)size));
        return pixels;
    }

    private static (Vector3 Color, float Height) Sample(byte[] rgba, int size, Vector2 uv)
    {
        var (x, y) = (Texel(uv.X), Texel(uv.Y));
        var at = (y * size + x) * 4;
        return (new(GltfImages.ToLinear(rgba[at] / 255f), GltfImages.ToLinear(rgba[at + 1] / 255f), GltfImages.ToLinear(rgba[at + 2] / 255f)), rgba[at + 3] / 255f);

        int Texel(float value) => Math.Clamp((int)((value - MathF.Floor(value)) * size), 0, size - 1);
    }
}
