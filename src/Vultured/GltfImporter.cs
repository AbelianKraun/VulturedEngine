using System.Buffers.Binary;
using System.Numerics;
using Gltf = SharpGLTF.Schema2;

namespace Vultured;

/// <summary>Reads a glTF 2.0 file into <see cref="ImportedModel"/>. Needs no GPU.</summary>
public static partial class GltfImporter
{
    public static ImportedModel Import(string path) => Read(path, null);

    /// <summary>Reads a self-contained binary glTF (.glb).</summary>
    public static ImportedModel Import(Stream glb, string name)
    {
        using var file = new MemoryStream();
        glb.CopyTo(file);
        return Read(file.ToArray(), name, uri => throw new FileNotFoundException($"The file names '{uri}', but a stream has no other files."));
    }

    /// <summary>
    /// Reads what the library keeps of a file: not its material variants and compressed data, which only the other overloads see.
    /// </summary>
    public static ImportedModel Import(Gltf.ModelRoot gltf, string name) => Import(gltf, name, new(default, _ => []));

    /// <param name="missing">Called with each image file that is not there, which then reads as a blank one. Null fails instead.</param>
    internal static ImportedModel Read(string path, Action<string>? missing)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        return Read(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path), name =>
        {
            var file = Path.Combine(folder, Uri.UnescapeDataString(name));
            if (missing is null || File.Exists(file) || name.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) return File.ReadAllBytes(file);
            missing(Uri.UnescapeDataString(name));
            return BlankImage;
        });
    }

    private static ImportedModel Read(byte[] file, string name, Func<string, byte[]> readFile)
    {
        const string Main = "vultured-main";
        var document = new GltfDocument(BinaryChunk(file), readFile);
        var context = Gltf.ReadContext.Create(uri => uri switch
        {
            Main => file,
            GltfDecompressor.BufferName => document.Decoded,
            _ => readFile(uri),
        });
        context.JsonPreprocessor = document.Read;
        return Import(context.ReadSchema2(Main), name, document);
    }

    /// <summary>The second chunk of a .glb file, which holds its buffer. Empty for a .gltf file.</summary>
    private static ReadOnlyMemory<byte> BinaryChunk(byte[] file)
    {
        const int Header = 12, ChunkHeader = 8;
        if (file.Length < Header + ChunkHeader || !file.AsSpan().StartsWith("glTF"u8)) return default;
        var chunk = Header + ChunkHeader + (long)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(Header));
        if (chunk + ChunkHeader > file.Length) return default;
        var length = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)chunk));
        return file.AsMemory((int)chunk + ChunkHeader, (int)Math.Min(length, file.Length - chunk - ChunkHeader));
    }

    private static ImportedModel Import(Gltf.ModelRoot gltf, string name, GltfDocument document)
    {
        var notes = document.Notes;
        foreach (var extension in gltf.ExtensionsUsed) document.Report(extension);
        var secondUv = gltf.LogicalMaterials.Select(material => MainUvSet(material, notes) == 1).ToArray();
        var meshes = gltf.LogicalMeshes.Select(mesh => ReadMesh(mesh, document, secondUv)).ToList();
        var nodes = gltf.LogicalNodes.Select(node => ReadNode(node, notes)).ToList();
        var skins = gltf.LogicalSkins.Select(ReadSkin).ToList();
        var materials = gltf.LogicalMaterials.Select(material => ReadMaterial(material, notes)).ToList();
        var images = gltf.LogicalImages
            .Select(i => new ImportedImage(i.Name ?? $"Image {i.LogicalIndex}", document.OwnImage(i.LogicalIndex) ?? i.Content.Content.ToArray())).ToList();
        var animations = gltf.LogicalAnimations.Select(ReadAnimation).ToList();
        var scene = gltf.DefaultScene ?? gltf.LogicalScenes.FirstOrDefault()
            ?? throw new InvalidDataException("The glTF file has no scene.");
        if (gltf.LogicalScenes.Count > 1) Warn(notes, $"The file has {gltf.LogicalScenes.Count} scenes. Only '{scene.Name ?? "the default one"}' is imported.");
        var roots = scene.VisualChildren.Select(n => n.LogicalIndex).ToList();
        return new ImportedModel(name, nodes, roots, meshes, materials, images, skins, animations)
        {
            Variants = document.Variants,
            Cameras = gltf.LogicalCameras.Select(ReadCamera).ToList(),
            Lights = gltf.LogicalPunctualLights.Select(ReadLight).ToList(),
            Notes = notes,
            Compression = document.Compression,
        };
    }

    private static ImportedCamera ReadCamera(Gltf.Camera source)
    {
        var name = source.Name ?? $"Camera {source.LogicalIndex}";
        // An infinite far plane is absent from the file, and 1000 m is a workable one.
        static float Far(float far) => float.IsFinite(far) && far > 0 ? far : 1000;
        return source.Settings switch
        {
            Gltf.CameraPerspective view => new(name, view.VerticalFOV, 0, view.ZNear, Far(view.ZFar)),
            Gltf.CameraOrthographic view => new(name, 0, view.YMag, view.ZNear, Far(view.ZFar)),
            _ => throw new InvalidDataException($"The glTF camera '{name}' has no projection."),
        };
    }

    private static ImportedLight ReadLight(Gltf.PunctualLight source) => new(source.Name ?? $"Light {source.LogicalIndex}",
        source.LightType switch
        {
            Gltf.PunctualLightType.Directional => LightType.Directional,
            Gltf.PunctualLightType.Spot => LightType.Spot,
            _ => LightType.Point,
        }, source.Color, source.Intensity, float.IsFinite(source.Range) ? MathF.Max(0, source.Range) : 0, source.InnerConeAngle, source.OuterConeAngle);

    private static ImportedNode ReadNode(Gltf.Node source, List<ModelNote> notes)
    {
        var name = source.Name ?? $"Node {source.LogicalIndex}";
        if (!Matrix4x4.Decompose(source.LocalMatrix, out var scale, out var rotation, out var translation))
        {
            Warn(notes, $"The node '{name}' has a sheared or flat transform, which was reset.");
            (scale, rotation, translation) = (Vector3.One, Quaternion.Identity, Vector3.Zero);
        }
        return new ImportedNode(name, translation, rotation, scale,
            source.VisualParent?.LogicalIndex ?? -1,
            [.. source.VisualChildren.Select(c => c.LogicalIndex)],
            source.Mesh?.LogicalIndex ?? -1,
            source.Skin?.LogicalIndex ?? -1)
        {
            MorphWeights = source.MorphWeights.ToArray(),
            Camera = source.Camera?.LogicalIndex ?? -1,
            Light = source.PunctualLight?.LogicalIndex ?? -1,
        };
    }

    private static ImportedMesh ReadMesh(Gltf.Mesh source, GltfDocument document, bool[] secondUv)
    {
        var primitives = new List<ImportedPrimitive>();
        var name = source.Name ?? $"Mesh {source.LogicalIndex}";
        var targetNames = MorphTargetNames(source);
        foreach (var primitive in source.Primitives)
            if (ReadGeometry(primitive, primitive.Material is { } used && secondUv[used.LogicalIndex]) is not { } data)
                Warn(document.Notes, $"The mesh '{name}' has points or lines, which are not drawn.");
            else
                primitives.Add(new ImportedPrimitive(data, primitive.Material?.LogicalIndex ?? -1)
                {
                    VariantMaterials = document.VariantMaterials(source.LogicalIndex, primitive.LogicalIndex),
                    MorphTargets = Enumerable.Range(0, primitive.MorphTargetsCount).Select(index =>
                    {
                        var target = primitive.GetMorphTargetAccessors(index);
                        Vector3[] Stream(string name) => target.TryGetValue(name, out var accessor)
                            ? accessor.AsVector3Array().ToArray() : [];
                        return new ImportedMorphTarget(Stream("POSITION"), Stream("NORMAL"), Stream("TANGENT"))
                        {
                            Name = index < targetNames.Length ? targetNames[index] : "",
                        };
                    }).ToArray(),
                });
        return new ImportedMesh(name, primitives);
    }

    /// <summary>The names that exporters keep in <c>mesh.extras.targetNames</c>, since glTF has no place of its own for them.</summary>
    private static string[] MorphTargetNames(Gltf.Mesh source) =>
        source.Extras is System.Text.Json.Nodes.JsonObject extras && extras["targetNames"] is System.Text.Json.Nodes.JsonArray names
            ? [.. names.Select(name => name is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) ? text : "")] : [];

    /// <summary>Reads a triangle primitive. Returns null for points and lines, which Vultured does not draw.</summary>
    /// <param name="secondUv">Its material samples the second UV set, which then becomes the one materials use.</param>
    internal static MeshData? ReadGeometry(Gltf.MeshPrimitive primitive, bool secondUv = false)
    {
        if (primitive.DrawPrimitiveType is not (Gltf.PrimitiveType.TRIANGLES
            or Gltf.PrimitiveType.TRIANGLE_STRIP or Gltf.PrimitiveType.TRIANGLE_FAN))
            return null;

        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        var normals = primitive.GetVertexAccessor("NORMAL")?.AsVector3Array();
        var texCoords = ((secondUv ? primitive.GetVertexAccessor("TEXCOORD_1") : null)
            ?? primitive.GetVertexAccessor("TEXCOORD_0"))?.AsVector2Array();
        var colors = primitive.GetVertexAccessor("COLOR_0")?.AsColorArray(1);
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
                tangents is null ? Vector4.Zero : tangents[i]) { Color = colors is null ? Vector4.One : colors[i] });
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

    private static ImportedMaterial ReadMaterial(Gltf.Material source, List<ModelNote> notes)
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
            IndexOfRefraction = ReadRefraction(source, notes),
            Iridescence = film?.GetFactor("IridescenceFactor") ?? 0,
            IridescenceIndexOfRefraction = film?.GetFactor("IndexOfRefraction") ?? 1.3f,
            IridescenceThicknessMinimum = filmThickness?.GetFactor("Minimum") ?? 100,
            IridescenceThicknessMaximum = filmThickness?.GetFactor("Maximum") ?? 400,
            DoubleSided = source.DoubleSided,
            ObjectSpaceThickness = thickness.HasValue,
        };
        if (source.FindChannel("DiffuseTransmissionFactor")?.GetFactor("DiffuseTransmissionFactor") is { } diffuse and > 0 && layers.Transmission == 0)
        {
            layers = layers with { Transmission = diffuse, ThinTransmission = true };
            Info(notes, $"The material '{source.Name}' lets diffuse light through without the tint and textures of KHR_materials_diffuse_transmission.");
        }
        if (source.Dispersion > 0) Warn(notes, $"The material '{source.Name}' has dispersion, which is not drawn.");
        var (uv, normalUv) = ReadTransforms(source, notes);
        if (source.Unlit)
        {
            // Light reaches neither a black diffuse nor a surface without a refraction step, which leaves the emission.
            var color = baseColor?.Color ?? Vector4.One;
            Info(notes, $"The unlit material '{source.Name}' is imported as a black one that emits its color. Fog and bloom still reach it, and vertex colors do not.");
            return new ImportedMaterial(source.Name ?? $"Material {source.LogicalIndex}", new(0, 0, 0, color.W), ImageOf(baseColor), -1, -1, -1,
                ImageOf(baseColor), 0, 1, null, color.AsVector3(), Map(source.Alpha), source.AlphaCutoff)
            {
                Layers = new() { IndexOfRefraction = 1, DoubleSided = source.DoubleSided }, Uv = uv, Sampling = ReadSampling(source),
            };
        }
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
            emissive is { } e ? e.Color.AsVector3() * e.GetFactor("EmissiveStrength") : null,
            Map(source.Alpha),
            source.AlphaCutoff)
        {
            Layers = layers,
            Uv = uv,
            NormalUv = normalUv,
            NormalStrength = source.FindChannel("Normal")?.GetFactor("NormalScale") is { } bend && bend != 1 ? bend : null,
            Sampling = ReadSampling(source),
            LayerMaps = coat.HasValue || sheen.HasValue || anisotropy.HasValue || transmission.HasValue
                || thickness.HasValue || film.HasValue ? new ImportedLayerMaps(
                ImageOf(coat), ImageOf(coatRoughness), ImageOf(coatNormal),
                ImageOf(sheen), ImageOf(sheenRoughness), ImageOf(anisotropy),
                ImageOf(transmission), ImageOf(thickness), ImageOf(film), ImageOf(filmThickness)) : null,
        };

        static int ImageOf(Gltf.MaterialChannel? channel) => channel?.Texture?.PrimaryImage?.LogicalIndex ?? -1;
        static AlphaMode Map(Gltf.AlphaMode mode) => mode switch
        {
            Gltf.AlphaMode.MASK => AlphaMode.Mask,
            Gltf.AlphaMode.BLEND => AlphaMode.Blend,
            _ => AlphaMode.Opaque,
        };
    }

    /// <summary>
    /// The index of refraction with the reflectance KHR_materials_specular leaves it. The engine has no reflection strength
    /// or tint of its own, so a tint becomes its average.
    /// </summary>
    private static float ReadRefraction(Gltf.Material source, List<ModelNote> notes)
    {
        var ior = source.IndexOfRefraction;
        var (amount, color) = (source.FindChannel("SpecularFactor"), source.FindChannel("SpecularColor"));
        var factor = amount?.GetFactor("SpecularFactor") ?? 1;
        var tint = color?.Color.AsVector3() ?? Vector3.One;
        if (amount?.Texture is not null || color?.Texture is not null) Warn(notes, $"The specular textures of the material '{source.Name}' are not used.");
        if (tint.X != tint.Y || tint.Y != tint.Z) Info(notes, $"The specular color of the material '{source.Name}' is imported without its hue.");
        var strength = factor * (tint.X + tint.Y + tint.Z) / 3;
        if (MathF.Abs(strength - 1) < 1e-4f) return ior;
        if (source.FindChannel("Transmission")?.GetFactor("TransmissionFactor") > 0)
        {
            Warn(notes, $"The specular strength of the material '{source.Name}' is not used, because it would also bend the light it transmits.");
            return ior;
        }
        // An index of 0 means full reflection in KHR_materials_ior.
        var step = ior == 0 ? 1 : (ior - 1) / (ior + 1);
        var root = MathF.Min(MathF.Sqrt(step * step * strength), 0.6f);
        return (1 + root) / (1 - root);
    }

    /// <summary>
    /// The filter and wrap mode of the base colour map, or of the first map without one: a material samples all its maps alike.
    /// Linear textures keep their mip levels, because a file asks for none more often by accident than on purpose.
    /// </summary>
    private static TextureSampling? ReadSampling(Gltf.Material source)
    {
        var sampler = source.Channels.Where(channel => channel.Texture is not null)
            .OrderBy(channel => channel.Key == "BaseColor" ? 0 : 1).Select(channel => channel.TextureSampler).FirstOrDefault();
        if (sampler is null) return null;
        var point = sampler.MagFilter == Gltf.TextureInterpolationFilter.NEAREST;
        var sampling = new TextureSampling(point ? TextureFilter.Point : TextureFilter.Linear, sampler.WrapS switch
        {
            Gltf.TextureWrapMode.CLAMP_TO_EDGE => TextureWrap.Clamp,
            Gltf.TextureWrapMode.MIRRORED_REPEAT => TextureWrap.Mirror,
            _ => TextureWrap.Repeat,
        }, !point || sampler.MinFilter is not (Gltf.TextureMipMapFilter.NEAREST or Gltf.TextureMipMapFilter.LINEAR));
        return sampling == TextureSampling.Default ? null : sampling;
    }

    /// <summary>The UV set of the base colour map, or of the first map without one. A material uses one set for all its maps.</summary>
    private static int MainUvSet(Gltf.Material source, List<ModelNote> notes)
    {
        var maps = source.Channels.Where(channel => channel.Texture is not null)
            .Select(channel => (channel.Key, Set: channel.TextureTransform?.TextureCoordinateOverride ?? channel.TextureCoordinate))
            .OrderBy(map => map.Key == "BaseColor" ? 0 : 1).ToArray();
        if (maps.Length == 0) return 0;
        var set = maps[0].Set;
        foreach (var other in maps.Where(map => map.Set != set))
            Warn(notes, $"The {other.Key} map of the material '{source.Name}' uses UV set {other.Set}, but is drawn with set {Math.Min(set, 1)} like the {maps[0].Key} map.");
        if (set > 1) Warn(notes, $"The material '{source.Name}' uses UV set {set}. Only the first two are read.");
        return set;
    }

    /// <summary>
    /// The file has a transform per map; a Vultured material has one for every map and one for the normal map. The base
    /// colour's wins, or the first textured map's without a base colour texture.
    /// </summary>
    private static (UvTransform Uv, UvTransform? NormalUv) ReadTransforms(Gltf.Material source, List<ModelNote> notes)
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
            else Warn(notes, $"The {key} map of the material '{source.Name}' has its own texture transform, but is drawn with the material's.");
        }
        return (shared, normal);

        static UvTransform Transform(Gltf.MaterialChannel channel) => channel.TextureTransform is { } source
            ? new() { Tiling = source.Scale, Offset = source.Offset, Rotation = source.Rotation } : UvTransform.Identity;
    }

    private static void Warn(List<ModelNote> notes, string message) => Note(notes, new(ModelNoteKind.Warning, message));
    private static void Info(List<ModelNote> notes, string message) => Note(notes, new(ModelNoteKind.Info, message));

    private static void Note(List<ModelNote> notes, ModelNote note)
    {
        if (!notes.Contains(note)) notes.Add(note);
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
