using System.Numerics;
using Gltf = SharpGLTF.Schema2;

namespace Vultured;

/// <summary>Reads a glTF 2.0 file into <see cref="ImportedModel"/>. Needs no GPU.</summary>
public static class GltfImporter
{
    public static ImportedModel Import(string path) =>
        Import(Gltf.ModelRoot.Load(path), Path.GetFileNameWithoutExtension(path));

    /// <summary>Reads a self-contained binary glTF (.glb).</summary>
    public static ImportedModel Import(Stream glb, string name) => Import(Gltf.ModelRoot.ReadGLB(glb), name);

    public static ImportedModel Import(Gltf.ModelRoot gltf, string name)
    {
        var meshes = gltf.LogicalMeshes.Select(ReadMesh).ToList();
        var nodes = gltf.LogicalNodes.Select(ReadNode).ToList();
        var skins = gltf.LogicalSkins.Select(ReadSkin).ToList();
        var materials = gltf.LogicalMaterials.Select(ReadMaterial).ToList();
        var images = gltf.LogicalImages
            .Select(i => new ImportedImage(i.Name ?? $"Image {i.LogicalIndex}", i.Content.Content.ToArray())).ToList();
        var animations = gltf.LogicalAnimations.Select(ReadAnimation).ToList();
        var roots = gltf.DefaultScene.VisualChildren.Select(n => n.LogicalIndex).ToList();
        return new ImportedModel(name, nodes, roots, meshes, materials, images, skins, animations);
    }

    private static ImportedNode ReadNode(Gltf.Node source)
    {
        var name = source.Name ?? $"Node {source.LogicalIndex}";
        if (!Matrix4x4.Decompose(source.LocalMatrix, out var scale, out var rotation, out var translation))
        {
            Log.Warning($"glTF node '{name}' has a transform that cannot be decomposed; using identity.");
            (scale, rotation, translation) = (Vector3.One, Quaternion.Identity, Vector3.Zero);
        }
        return new ImportedNode(name, translation, rotation, scale,
            source.VisualParent?.LogicalIndex ?? -1,
            [.. source.VisualChildren.Select(c => c.LogicalIndex)],
            source.Mesh?.LogicalIndex ?? -1,
            source.Skin?.LogicalIndex ?? -1) { MorphWeights = source.MorphWeights.ToArray() };
    }

    private static ImportedMesh ReadMesh(Gltf.Mesh source)
    {
        var primitives = new List<ImportedPrimitive>();
        foreach (var primitive in source.Primitives)
            if (ReadGeometry(primitive) is { } data)
                primitives.Add(new ImportedPrimitive(data, primitive.Material?.LogicalIndex ?? -1)
                {
                    MorphTargets = Enumerable.Range(0, primitive.MorphTargetsCount).Select(index =>
                    {
                        var target = primitive.GetMorphTargetAccessors(index);
                        Vector3[] Stream(string name) => target.TryGetValue(name, out var accessor)
                            ? accessor.AsVector3Array().ToArray() : [];
                        return new ImportedMorphTarget(Stream("POSITION"), Stream("NORMAL"), Stream("TANGENT"));
                    }).ToArray(),
                });
        return new ImportedMesh(source.Name ?? $"Mesh {source.LogicalIndex}", primitives);
    }

    /// <summary>Reads a triangle primitive. Returns null for points and lines, which Vultured does not draw.</summary>
    internal static MeshData? ReadGeometry(Gltf.MeshPrimitive primitive)
    {
        if (primitive.DrawPrimitiveType is not (Gltf.PrimitiveType.TRIANGLES
            or Gltf.PrimitiveType.TRIANGLE_STRIP or Gltf.PrimitiveType.TRIANGLE_FAN))
            return null;

        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
        var texCoords = primitive.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
        var tangents = primitive.GetVertexAccessor("TANGENT")?.AsVector4Array();
        var joints = primitive.GetVertexAccessor("JOINTS_0")?.AsVector4Array();
        var weights = primitive.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array();
        if ((joints is null) != (weights is null))
            throw new InvalidDataException("A glTF primitive must provide both JOINTS_0 and WEIGHTS_0 for skinning.");

        var data = new MeshData { LightmapUvs = primitive.GetVertexAccessor("TEXCOORD_1")?.AsVector2Array().ToArray() };
        for (var i = 0; i < positions.Count; i++)
        {
            data.Vertices.Add(new Vertex(
                positions[i],
                normals is null ? Vector3.Zero : normals[i],
                texCoords is null ? Vector2.Zero : texCoords[i],
                tangents is null ? Vector4.Zero : tangents[i]));
            if (joints is not null && weights is not null)
            {
                var j = joints[i];
                data.SkinWeights.Add(new SkinWeights((ushort)j.X, (ushort)j.Y, (ushort)j.Z, (ushort)j.W, weights[i]));
            }
        }
        foreach (var (a, b, c) in primitive.GetTriangleIndices())
            data.Indices.AddRange([(uint)a, (uint)b, (uint)c]);

        if (normals is null) data.ComputeNormals();
        if (tangents is null) data.ComputeTangents();
        return data;
    }

    private static ImportedMaterial ReadMaterial(Gltf.Material source)
    {
        var baseColor = source.FindChannel("BaseColor");
        var surface = source.FindChannel("MetallicRoughness");
        var occlusion = source.FindChannel("Occlusion");
        var emissive = source.FindChannel("Emissive");
        var coat = source.FindChannel("ClearCoat");
        var coatRoughness = source.FindChannel("ClearCoatRoughness");
        var coatNormal = source.FindChannel("ClearCoatNormal");
        var sheen = source.FindChannel("SheenColor");
        var sheenRoughness = source.FindChannel("SheenRoughness");
        var anisotropy = source.FindChannel("Anisotropy");
        var transmission = source.FindChannel("Transmission");
        var thickness = source.FindChannel("VolumeThickness");
        var attenuation = source.FindChannel("VolumeAttenuation");
        var film = source.FindChannel("Iridescence");
        var filmThickness = source.FindChannel("IridescenceThickness");
        var layers = new MaterialLayers
        {
            ClearCoat = coat?.GetFactor("ClearCoatFactor") ?? 0,
            ClearCoatRoughness = coatRoughness?.GetFactor("RoughnessFactor") ?? 0,
            ClearCoatNormalStrength = coatNormal?.GetFactor("NormalScale") ?? 1,
            SheenColor = sheen?.Color.AsVector3() ?? Vector3.Zero,
            SheenRoughness = sheenRoughness?.GetFactor("RoughnessFactor") ?? 0,
            Anisotropy = anisotropy?.GetFactor("AnisotropyStrength") ?? 0,
            AnisotropyRotation = anisotropy?.GetFactor("AnisotropyRotation") ?? 0,
            Transmission = transmission?.GetFactor("TransmissionFactor") ?? 0,
            Thickness = thickness?.GetFactor("ThicknessFactor") ?? 0,
            AttenuationColor = attenuation?.Color.AsVector3() ?? Vector3.One,
            AttenuationDistance = attenuation?.GetFactor("AttenuationDistance") ?? float.MaxValue,
            IndexOfRefraction = source.IndexOfRefraction,
            Iridescence = film?.GetFactor("IridescenceFactor") ?? 0,
            IridescenceIndexOfRefraction = film?.GetFactor("IndexOfRefraction") ?? 1.3f,
            IridescenceThicknessMinimum = filmThickness?.GetFactor("Minimum") ?? 100,
            IridescenceThicknessMaximum = filmThickness?.GetFactor("Maximum") ?? 400,
            DoubleSided = source.DoubleSided,
            ObjectSpaceThickness = thickness.HasValue,
        };
        var (uv, normalUv) = ReadTransforms(source);
        return new ImportedMaterial(
            source.Name ?? $"Material {source.LogicalIndex}",
            baseColor?.Color ?? Vector4.One,
            ImageOf(baseColor),
            ImageOf(source.FindChannel("Normal")),
            ImageOf(surface),
            ImageOf(occlusion),
            ImageOf(emissive),
            surface?.GetFactor("MetallicFactor"),
            surface?.GetFactor("RoughnessFactor"),
            occlusion?.GetFactor("OcclusionStrength"),
            emissive is { } e ? new Vector3(e.Color.X, e.Color.Y, e.Color.Z) : null,
            source.Alpha switch
            {
                Gltf.AlphaMode.MASK => AlphaMode.Mask,
                Gltf.AlphaMode.BLEND => AlphaMode.Blend,
                _ => AlphaMode.Opaque,
            },
            source.AlphaCutoff)
        {
            Layers = layers,
            Uv = uv,
            NormalUv = normalUv,
            LayerMaps = coat.HasValue || sheen.HasValue || anisotropy.HasValue || transmission.HasValue
                || thickness.HasValue || film.HasValue ? new ImportedLayerMaps(
                ImageOf(coat), ImageOf(coatRoughness), ImageOf(coatNormal),
                ImageOf(sheen), ImageOf(sheenRoughness), ImageOf(anisotropy),
                ImageOf(transmission), ImageOf(thickness), ImageOf(film), ImageOf(filmThickness)) : null,
        };

        static int ImageOf(Gltf.MaterialChannel? channel) => channel?.Texture?.PrimaryImage?.LogicalIndex ?? -1;
    }

    /// <summary>
    /// The file has a transform per map; a Vultured material has one for every map and one for the normal map. The base
    /// colour's wins, or the first textured map's without a base colour texture.
    /// </summary>
    private static (UvTransform Uv, UvTransform? NormalUv) ReadTransforms(Gltf.Material source)
    {
        var maps = source.Channels.Where(channel => channel.Texture is not null)
            .Select(channel => (channel.Key, Transform: Transform(channel))).ToArray();
        if (maps.Length == 0) return (UvTransform.Identity, null);
        var shared = maps.OrderBy(map => map.Key switch { "BaseColor" => 0, "Normal" => 2, _ => 1 }).First().Transform;
        UvTransform? normal = null;
        foreach (var (key, transform) in maps)
        {
            if (transform == shared) continue;
            if (key == "Normal") normal = transform;
            else Log.Warning($"glTF material '{source.Name}': the {key} map has its own texture transform; using the material's.");
        }
        return (shared, normal);

        static UvTransform Transform(Gltf.MaterialChannel channel) => channel.TextureTransform is { } source
            ? new() { Tiling = source.Scale, Offset = source.Offset, Rotation = source.Rotation } : UvTransform.Identity;
    }

    private static ImportedSkin ReadSkin(Gltf.Skin source)
    {
        var joints = new int[source.JointsCount];
        var inverseBind = new Matrix4x4[source.JointsCount];
        for (var i = 0; i < joints.Length; i++)
        {
            var (joint, matrix) = source.GetJoint(i);
            joints[i] = joint.LogicalIndex;
            inverseBind[i] = matrix;
        }
        return new ImportedSkin(source.Name ?? $"Skin {source.LogicalIndex}", joints, inverseBind);
    }

    private static AnimationClip ReadAnimation(Gltf.Animation source)
    {
        var channels = new List<AnimationChannel>();
        foreach (var channel in source.Channels)
        {
            var node = channel.TargetNode.LogicalIndex;
            switch (channel.TargetNodePath)
            {
                case Gltf.PropertyPath.translation:
                    channels.Add(ReadVectors(node, AnimationPath.Translation, channel.GetTranslationSampler()));
                    break;
                case Gltf.PropertyPath.scale:
                    channels.Add(ReadVectors(node, AnimationPath.Scale, channel.GetScaleSampler()));
                    break;
                case Gltf.PropertyPath.rotation:
                    channels.Add(ReadRotations(node, channel.GetRotationSampler()));
                    break;
                case Gltf.PropertyPath.weights:
                    channels.Add(ReadMorphWeights(node, channel.GetMorphSampler()));
                    break;
            }
        }
        return new AnimationClip(source.Name ?? $"Animation {source.LogicalIndex}", channels);
    }

    private static AnimationInterpolation Map(Gltf.AnimationInterpolationMode mode) => mode switch
    {
        Gltf.AnimationInterpolationMode.STEP => AnimationInterpolation.Step,
        Gltf.AnimationInterpolationMode.CUBICSPLINE => AnimationInterpolation.CubicSpline,
        _ => AnimationInterpolation.Linear,
    };

    private static VectorChannel ReadVectors(int node, AnimationPath path, Gltf.IAnimationSampler<Vector3> sampler)
    {
        var mode = Map(sampler.InterpolationMode);
        var times = new List<float>();
        var values = new List<Vector3>();
        if (mode == AnimationInterpolation.CubicSpline)
            foreach (var (time, key) in sampler.GetCubicKeys())
            {
                times.Add(time);
                values.AddRange([key.TangentIn, key.Value, key.TangentOut]);
            }
        else
            foreach (var (time, value) in sampler.GetLinearKeys())
            {
                times.Add(time);
                values.Add(value);
            }
        return new VectorChannel(node, path, mode, [.. times], [.. values]);
    }

    private static MorphWeightChannel ReadMorphWeights(int node, Gltf.IAnimationSampler<float[]> sampler)
    {
        var mode = Map(sampler.InterpolationMode);
        var times = new List<float>();
        var values = new List<float[]>();
        if (mode == AnimationInterpolation.CubicSpline)
            foreach (var (time, key) in sampler.GetCubicKeys())
            {
                times.Add(time);
                values.AddRange([key.TangentIn, key.Value, key.TangentOut]);
            }
        else
            foreach (var (time, value) in sampler.GetLinearKeys())
            {
                times.Add(time);
                values.Add(value);
            }
        return new(node, mode, [.. times], [.. values]);
    }

    private static RotationChannel ReadRotations(int node, Gltf.IAnimationSampler<Quaternion> sampler)
    {
        var mode = Map(sampler.InterpolationMode);
        var times = new List<float>();
        var values = new List<Quaternion>();
        if (mode == AnimationInterpolation.CubicSpline)
            foreach (var (time, key) in sampler.GetCubicKeys())
            {
                times.Add(time);
                values.AddRange([key.TangentIn, key.Value, key.TangentOut]);
            }
        else
            foreach (var (time, value) in sampler.GetLinearKeys())
            {
                times.Add(time);
                values.Add(value);
            }
        return new RotationChannel(node, mode, [.. times], [.. values]);
    }
}
