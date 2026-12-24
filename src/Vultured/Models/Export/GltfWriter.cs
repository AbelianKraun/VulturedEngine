using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>
/// Writes an <see cref="ImportedModel"/> as glTF 2.0, the reverse of the importer. It builds the document itself, so the
/// browser player writes the same file without the importer's library.
/// </summary>
public static class GltfWriter
{
    /// <summary>Writes a model that was imported or built on the CPU. The scale, axis and scene options are for exports of a scene and do nothing here.</summary>
    public static GltfExport Write(ImportedModel model, GltfExportSettings? settings = null)
    {
        settings ??= new();
        settings.Validate();
        return new Document(model, settings).Finish();
    }

    /// <summary>A file name made of the letters, digits, dashes and underscores of a node or image name.</summary>
    internal static string FileName(string name, string fallback)
    {
        var safe = new string([.. name.Select(letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_' ? letter : '_')]).Trim('_');
        return safe.Length == 0 ? fallback : safe.Length > 60 ? safe[..60] : safe;
    }

    /// <summary>
    /// What the names of the files beside <paramref name="file"/> start with: its own name, so that exports in one folder keep
    /// apart. A name that a URI cannot hold as it is gets a number of its own.
    /// </summary>
    internal static string Stem(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var safe = FileName(name, "model");
        if (safe == name) return safe;
        var hash = 2166136261u;
        foreach (var letter in name) hash = (hash ^ letter) * 16777619u;
        return $"{safe}_{hash:x8}";
    }

    private sealed class Document(ImportedModel model, GltfExportSettings settings)
    {
        private const int VertexTarget = 34962, IndexTarget = 34963;
        private const int UnsignedByte = 5121, UnsignedShort = 5123, UnsignedInt = 5125, Float = 5126;

        private readonly MemoryStream _buffer = new();
        private readonly JsonArray _views = [], _accessors = [], _textures = [], _samplers = [], _images = [];
        private readonly SortedSet<string> _extensions = new(StringComparer.Ordinal);
        // What follows the name of the model in the name of a file beside it, and who refers to it.
        private readonly Dictionary<string, (JsonObject Owner, byte[] Bytes)> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<object, int> _shared = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<MeshData, JsonObject> _streams = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<MeshData, int> _indices = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<(int Image, TextureSampling Sampling), int> _textureIndex = [];
        private readonly Dictionary<TextureSampling, int> _samplerIndex = [];
        private int _triangles, _vertices;

        public GltfExport Finish()
        {
            var root = new JsonObject
            {
                ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "Vultured" },
                ["scene"] = 0,
                ["scenes"] = new JsonArray(Scene()),
            };
            WriteImages();
            Put(root, "nodes", new JsonArray([.. model.Nodes.Select(Node)]));
            Put(root, "materials", new JsonArray([.. model.Materials.Select(Material)]));
            Put(root, "meshes", new JsonArray([.. model.Meshes.Select(Mesh)]));
            Put(root, "skins", new JsonArray([.. model.Skins.Select(Skin)]));
            Put(root, "animations", new JsonArray([.. model.Animations.Select(Animation)]));
            Put(root, "cameras", new JsonArray([.. model.Cameras.Select(Camera)]));
            Put(root, "textures", _textures);
            Put(root, "samplers", _samplers);
            Put(root, "images", _images);
            Put(root, "accessors", _accessors);
            Put(root, "bufferViews", _views);
            var extensions = new JsonObject();
            if (model.Lights.Count > 0) extensions[Use("KHR_lights_punctual")] = new JsonObject { ["lights"] = new JsonArray([.. model.Lights.Select(Light)]) };
            if (model.Variants.Count > 0)
                extensions[Use("KHR_materials_variants")] = new JsonObject
                {
                    ["variants"] = new JsonArray([.. model.Variants.Select(variant => new JsonObject { ["name"] = variant })]),
                };
            if (extensions.Count > 0) root["extensions"] = extensions;
            if (_extensions.Count > 0) root["extensionsUsed"] = new JsonArray([.. _extensions.Select(extension => JsonValue.Create(extension))]);

            var glb = settings.Container == GltfContainer.Glb;
            if (_buffer.Length > 0)
            {
                var buffer = new JsonObject { ["byteLength"] = _buffer.Length };
                if (!glb) Beside("", ".bin", buffer, _buffer.ToArray());
                root["buffers"] = new JsonArray(buffer);
            }
            var report = new GltfExportReport(model.Nodes.Count, model.Meshes.Count, _triangles, _vertices, model.Materials.Count, _images.Count,
                model.Skins.Count, model.Animations.Count, model.Cameras.Count, model.Lights.Count,
                0, model.Notes);
            return new(Named, settings.Container, FileName(model.Name, "model"), report);

            (byte[], Dictionary<string, byte[]>) Named(string stem)
            {
                foreach (var (rest, (owner, _)) in _files) owner["uri"] = stem + rest;
                return (glb ? Glb(root) : Json(root, indented: true), _files.ToDictionary(file => stem + file.Key, file => file.Value.Bytes, StringComparer.Ordinal));
            }
        }

        private static byte[] Json(JsonObject root, bool indented)
        {
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output, new() { Indented = indented })) root.WriteTo(writer);
            return output.ToArray();
        }

        private byte[] Glb(JsonObject root)
        {
            var json = Json(root, indented: false);
            var (jsonLength, binLength) = (Aligned(json.Length), Aligned((int)_buffer.Length));
            using var output = new MemoryStream();
            using var writer = new BinaryWriter(output);
            writer.Write(0x46546C67u); // glTF
            writer.Write(2u);
            writer.Write((uint)(12 + 8 + jsonLength + (binLength > 0 ? 8 + binLength : 0)));
            writer.Write((uint)jsonLength);
            writer.Write(0x4E4F534Au); // JSON
            writer.Write(json);
            for (var i = json.Length; i < jsonLength; i++) writer.Write((byte)' ');
            if (binLength > 0)
            {
                writer.Write((uint)binLength);
                writer.Write(0x004E4942u); // BIN
                writer.Write(_buffer.GetBuffer(), 0, (int)_buffer.Length);
                for (var i = (int)_buffer.Length; i < binLength; i++) writer.Write((byte)0);
            }
            writer.Flush();
            return output.ToArray();
        }

        private static int Aligned(int length) => length + 3 & ~3;

        private static void Put(JsonObject root, string name, JsonArray items)
        {
            if (items.Count > 0) root[name] = items;
        }

        private string Use(string extension)
        {
            _extensions.Add(extension);
            return extension;
        }

        private JsonObject Scene()
        {
            var scene = new JsonObject { ["name"] = model.Name };
            if (model.Roots.Count > 0) scene["nodes"] = Numbers(model.Roots);
            return scene;
        }

        private static JsonArray Numbers(IEnumerable<int> values) => new([.. values.Select(value => JsonValue.Create(value))]);
        private static JsonArray Numbers(params ReadOnlySpan<float> values)
        {
            var array = new JsonArray();
            foreach (var value in values) array.Add((JsonNode)value);
            return array;
        }

        private JsonObject Node(ImportedNode node)
        {
            var json = new JsonObject { ["name"] = node.Name };
            if (node.Translation != Vector3.Zero) json["translation"] = Numbers(node.Translation.X, node.Translation.Y, node.Translation.Z);
            var turn = Quaternion.Normalize(node.Rotation);
            if (!turn.IsIdentity) json["rotation"] = Numbers(turn.X, turn.Y, turn.Z, turn.W);
            if (node.Scale != Vector3.One) json["scale"] = Numbers(node.Scale.X, node.Scale.Y, node.Scale.Z);
            if (node.Children.Count > 0) json["children"] = Numbers(node.Children);
            if (node.Mesh >= 0) json["mesh"] = node.Mesh;
            if (node.Skin >= 0) json["skin"] = node.Skin;
            if (node.Camera >= 0) json["camera"] = node.Camera;
            if (node.MorphWeights.Count > 0) json["weights"] = Numbers([.. node.MorphWeights]);
            if (node.Light >= 0) json["extensions"] = new JsonObject { [Use("KHR_lights_punctual")] = new JsonObject { ["light"] = node.Light } };
            return json;
        }

        private JsonObject Mesh(ImportedMesh mesh)
        {
            var json = new JsonObject { ["name"] = mesh.Name, ["primitives"] = new JsonArray([.. mesh.Primitives.Select(Primitive)]) };
            var targets = mesh.Primitives.Count > 0 ? mesh.Primitives[0].MorphTargets : [];
            if (targets.Any(target => target.Name.Length > 0))
                json["extras"] = new JsonObject { ["targetNames"] = new JsonArray([.. targets.Select(target => (JsonNode)target.Name)]) };
            return json;
        }

        private JsonObject Primitive(ImportedPrimitive primitive)
        {
            var data = primitive.Data;
            if (data.Vertices.Count == 0 || data.Indices.Count < 3) throw new ArgumentException("A glTF mesh needs at least one triangle.");
            _triangles += data.Indices.Count / 3;
            _vertices += data.Vertices.Count;
            if (!_streams.TryGetValue(data, out var streams)) _streams[data] = streams = Streams(data);
            if (!_indices.TryGetValue(data, out var indices)) _indices[data] = indices = Indices(data);
            var json = new JsonObject { ["attributes"] = streams.DeepClone(), ["indices"] = indices };
            if (primitive.Material >= 0) json["material"] = primitive.Material;
            if (primitive.MorphTargets.Count > 0) json["targets"] = new JsonArray([.. primitive.MorphTargets.Select(Target)]);
            var mappings = primitive.VariantMaterials.Select((material, variant) => (material, variant)).Where(item => item.material >= 0)
                .GroupBy(item => item.material, item => item.variant)
                .Select(group => new JsonObject { ["material"] = group.Key, ["variants"] = Numbers(group) }).ToArray();
            if (mappings.Length > 0) json["extensions"] = new JsonObject { [Use("KHR_materials_variants")] = new JsonObject { ["mappings"] = new JsonArray(mappings) } };
            return json;
        }

        private JsonObject Streams(MeshData data)
        {
            var vertices = CollectionsMarshal.AsSpan(data.Vertices);
            var (positions, normals, uvs) = (new Vector3[vertices.Length], new Vector3[vertices.Length], new Vector2[vertices.Length]);
            var (tangents, colors) = (new Vector4[vertices.Length], new byte[vertices.Length * 4]);
            var (oriented, colored) = (true, false);
            for (var i = 0; i < vertices.Length; i++)
            {
                ref readonly var vertex = ref vertices[i];
                positions[i] = vertex.Position;
                normals[i] = vertex.Normal.LengthSquared() > 1e-12f ? Vector3.Normalize(vertex.Normal) : Vector3.UnitY;
                uvs[i] = vertex.TexCoord;
                var direction = vertex.Tangent.AsVector3();
                // The importer derives tangents again when the file has none, so incomplete ones are left out.
                oriented &= direction.LengthSquared() > 1e-12f && MathF.Abs(vertex.Tangent.W) == 1;
                tangents[i] = oriented ? new(Vector3.Normalize(direction), vertex.Tangent.W) : default;
                colored |= vertex.HasColor;
                var color = vertex.Color * 255;
                for (var channel = 0; channel < 4; channel++) colors[i * 4 + channel] = (byte)MathF.Round(color[channel]);
            }
            var streams = new JsonObject
            {
                ["POSITION"] = Vectors<Vector3>(positions, "VEC3", VertexTarget, bounds: true),
                ["NORMAL"] = Vectors<Vector3>(normals, "VEC3", VertexTarget),
                ["TEXCOORD_0"] = Vectors<Vector2>(uvs, "VEC2", VertexTarget),
            };
            if (oriented) streams["TANGENT"] = Vectors<Vector4>(tangents, "VEC4", VertexTarget);
            if (data.LightmapUvs is { } second && second.Length == vertices.Length) streams["TEXCOORD_1"] = Vectors<Vector2>(second, "VEC2", VertexTarget);
            if (colored) streams["COLOR_0"] = Accessor(colors, vertices.Length, UnsignedByte, "VEC4", VertexTarget, normalized: true);
            if (data.SkinWeights.Count == vertices.Length)
            {
                var joints = new ushort[vertices.Length * 4];
                var weights = new Vector4[vertices.Length];
                for (var i = 0; i < weights.Length; i++)
                {
                    var influence = data.SkinWeights[i];
                    var sum = Vector4.Dot(influence.Weights, Vector4.One);
                    weights[i] = sum > 1e-6f ? influence.Weights / sum : Vector4.UnitX;
                    // The format asks for joint 0 where the weight is 0.
                    for (var slot = 0; slot < 4; slot++) joints[i * 4 + slot] = weights[i][slot] > 0 ? influence.Joint(slot) : (ushort)0;
                }
                streams["JOINTS_0"] = Accessor(MemoryMarshal.AsBytes<ushort>(joints), vertices.Length, UnsignedShort, "VEC4", VertexTarget);
                streams["WEIGHTS_0"] = Vectors<Vector4>(weights, "VEC4", VertexTarget);
            }
            return streams;
        }

        private int Indices(MeshData data)
        {
            var indices = CollectionsMarshal.AsSpan(data.Indices)[..(data.Indices.Count / 3 * 3)];
            // The largest value of a type is the restart index, which a file cannot use.
            if (data.Vertices.Count >= ushort.MaxValue) return Accessor(MemoryMarshal.AsBytes(indices), indices.Length, UnsignedInt, "SCALAR", IndexTarget);
            var small = new ushort[indices.Length];
            for (var i = 0; i < small.Length; i++) small[i] = (ushort)indices[i];
            return Accessor(MemoryMarshal.AsBytes<ushort>(small), small.Length, UnsignedShort, "SCALAR", IndexTarget);
        }

        private JsonObject Target(ImportedMorphTarget target)
        {
            var json = new JsonObject();
            if (target.Positions.Length > 0) json["POSITION"] = Shared(target.Positions, () => Vectors<Vector3>(target.Positions, "VEC3", VertexTarget, bounds: true));
            if (target.Normals.Length > 0) json["NORMAL"] = Shared(target.Normals, () => Vectors<Vector3>(target.Normals, "VEC3", VertexTarget));
            if (target.Tangents.Length > 0) json["TANGENT"] = Shared(target.Tangents, () => Vectors<Vector3>(target.Tangents, "VEC3", VertexTarget));
            return json;
        }

        /// <summary>The accessor of an array that several meshes or clips hold, written once.</summary>
        private int Shared(object array, Func<int> write) => _shared.TryGetValue(array, out var index) ? index : _shared[array] = write();

        private int Vectors<T>(ReadOnlySpan<T> items, string type, int? target = null, bool bounds = false) where T : unmanaged
        {
            var index = Accessor(MemoryMarshal.AsBytes(items), items.Length, Float, type, target);
            if (!bounds) return index;
            var numbers = MemoryMarshal.Cast<T, float>(items);
            var size = numbers.Length / items.Length;
            var (low, high) = (new float[size], new float[size]);
            Array.Fill(low, float.PositiveInfinity);
            Array.Fill(high, float.NegativeInfinity);
            for (var i = 0; i < numbers.Length; i++)
            {
                if (!float.IsFinite(numbers[i])) throw new ArgumentException("A mesh to export has a position that is not finite.");
                low[i % size] = MathF.Min(low[i % size], numbers[i]);
                high[i % size] = MathF.Max(high[i % size], numbers[i]);
            }
            (_accessors[index]!["min"], _accessors[index]!["max"]) = (Numbers(low), Numbers(high));
            return index;
        }

        private int Accessor(ReadOnlySpan<byte> bytes, int count, int component, string type, int? target = null, bool normalized = false)
        {
            var accessor = new JsonObject { ["bufferView"] = View(bytes, target), ["componentType"] = component, ["count"] = count, ["type"] = type };
            if (normalized) accessor["normalized"] = true;
            _accessors.Add((JsonNode)accessor);
            return _accessors.Count - 1;
        }

        private int View(ReadOnlySpan<byte> bytes, int? target = null)
        {
            while (_buffer.Length % 4 != 0) _buffer.WriteByte(0);
            var view = new JsonObject { ["buffer"] = 0, ["byteOffset"] = _buffer.Length, ["byteLength"] = bytes.Length };
            if (target is { } use) view["target"] = use;
            if (_buffer.Length + bytes.Length > int.MaxValue - 4) throw new ArgumentException("The export is larger than 2 GB. Export it in parts, or with smaller textures.");
            _buffer.Write(bytes);
            _views.Add((JsonNode)view);
            return _views.Count - 1;
        }

        private void WriteImages()
        {
            var colors = model.Materials.SelectMany(material => new[] { material.BaseColorImage, material.EmissiveImage, material.LayerMaps?.SheenColor ?? -1 }).ToHashSet();
            for (var index = 0; index < model.Images.Count; index++)
            {
                var image = model.Images[index];
                var bytes = GltfImages.Encode(image.Content, settings, colors.Contains(index));
                var (type, extension) = GltfImages.IsPng(bytes) ? ("image/png", ".png") : ("image/jpeg", ".jpg");
                var json = new JsonObject { ["name"] = image.Name };
                if (settings.Embeds) (json["bufferView"], json["mimeType"]) = (View(bytes), type);
                else Beside($"_{FileName(Path.GetFileNameWithoutExtension(image.Name), "image")}", extension, json, bytes);
                _images.Add((JsonNode)json);
            }
        }

        private void Beside(string name, string extension, JsonObject owner, byte[] bytes)
        {
            var file = name + extension;
            for (var number = 2; _files.ContainsKey(file); number++) file = $"{name}_{number}{extension}";
            _files[file] = (owner, bytes);
        }

        private JsonObject? Texture(int image, TextureSampling? sampling, UvTransform uv, string? scaleName = null, float scale = 1)
        {
            if (image < 0) return null;
            var key = (image, sampling ?? TextureSampling.Default);
            if (!_textureIndex.TryGetValue(key, out var index))
            {
                _textures.Add((JsonNode)new JsonObject { ["source"] = image, ["sampler"] = Sampler(key.Item2) });
                _textureIndex[key] = index = _textures.Count - 1;
            }
            var json = new JsonObject { ["index"] = index };
            if (scaleName is not null && scale != 1) json[scaleName] = scale;
            if (uv with { Scroll = default } != UvTransform.Identity)
            {
                var transform = new JsonObject();
                if (uv.Offset != Vector2.Zero) transform["offset"] = Numbers(uv.Offset.X, uv.Offset.Y);
                if (uv.Rotation != 0) transform["rotation"] = uv.Rotation;
                if (uv.Tiling != Vector2.One) transform["scale"] = Numbers(uv.Tiling.X, uv.Tiling.Y);
                json["extensions"] = new JsonObject { [Use("KHR_texture_transform")] = transform };
            }
            return json;
        }

        private int Sampler(TextureSampling sampling)
        {
            if (_samplerIndex.TryGetValue(sampling, out var index)) return index;
            var point = sampling.Filter == TextureFilter.Point;
            var wrap = sampling.Wrap switch { TextureWrap.Clamp => 33071, TextureWrap.Mirror => 33648, _ => 10497 };
            _samplers.Add((JsonNode)new JsonObject
            {
                ["magFilter"] = point ? 9728 : 9729,
                ["minFilter"] = (point, sampling.Mipmaps) switch { (true, true) => 9984, (true, false) => 9728, (false, true) => 9987, _ => 9729 },
                ["wrapS"] = wrap, ["wrapT"] = wrap,
            });
            return _samplerIndex[sampling] = _samplers.Count - 1;
        }

        private JsonObject Material(ImportedMaterial material)
        {
            var layers = material.Layers;
            var maps = material.LayerMaps ?? new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1);
            JsonObject? Map(int image, string? scaleName = null, float scale = 1) => Texture(image, material.Sampling, material.Uv, scaleName, scale);

            var surface = new JsonObject();
            if (material.BaseColor != Vector4.One)
            {
                var color = Vector4.Clamp(material.BaseColor, Vector4.Zero, Vector4.One);
                surface["baseColorFactor"] = Numbers(color.X, color.Y, color.Z, color.W);
            }
            Set(surface, "baseColorTexture", Map(material.BaseColorImage));
            // The format's own defaults are 1, so a missing value is written as the engine's.
            surface["metallicFactor"] = Math.Clamp(material.Metallic ?? 0, 0, 1);
            surface["roughnessFactor"] = Math.Clamp(material.Roughness ?? 0.6f, 0, 1);
            Set(surface, "metallicRoughnessTexture", Map(material.MetallicRoughnessImage));

            var json = new JsonObject { ["name"] = material.Name, ["pbrMetallicRoughness"] = surface };
            Set(json, "normalTexture", Texture(material.NormalImage, material.Sampling, material.NormalUv ?? material.Uv, "scale", material.NormalStrength ?? 1));
            Set(json, "occlusionTexture", Map(material.OcclusionImage, "strength", Math.Clamp(material.OcclusionStrength ?? 1, 0, 1)));
            Set(json, "emissiveTexture", Map(material.EmissiveImage));
            if (material.AlphaMode != AlphaMode.Opaque) json["alphaMode"] = material.AlphaMode == AlphaMode.Mask ? "MASK" : "BLEND";
            if (material.AlphaMode == AlphaMode.Mask) json["alphaCutoff"] = MathF.Max(0, material.AlphaCutoff);
            if (layers.DoubleSided) json["doubleSided"] = true;

            var extensions = new JsonObject();
            var emission = Vector3.Max(material.EmissiveColor ?? Vector3.Zero, Vector3.Zero);
            var strength = MathF.Max(1, MathF.Max(emission.X, MathF.Max(emission.Y, emission.Z)));
            if (emission != Vector3.Zero) json["emissiveFactor"] = Color(emission / strength);
            if (strength > 1) extensions[Use("KHR_materials_emissive_strength")] = new JsonObject { ["emissiveStrength"] = strength };
            if (layers.ClearCoat > 0)
            {
                var coat = new JsonObject { ["clearcoatFactor"] = layers.ClearCoat, ["clearcoatRoughnessFactor"] = layers.ClearCoatRoughness };
                Set(coat, "clearcoatTexture", Map(maps.ClearCoat));
                Set(coat, "clearcoatRoughnessTexture", Map(maps.ClearCoatRoughness));
                Set(coat, "clearcoatNormalTexture", Map(maps.ClearCoatNormal, "scale", layers.ClearCoatNormalStrength));
                extensions[Use("KHR_materials_clearcoat")] = coat;
            }
            if (layers.SheenColor != Vector3.Zero)
            {
                var sheen = new JsonObject { ["sheenColorFactor"] = Color(layers.SheenColor), ["sheenRoughnessFactor"] = layers.SheenRoughness };
                Set(sheen, "sheenColorTexture", Map(maps.SheenColor));
                Set(sheen, "sheenRoughnessTexture", Map(maps.SheenRoughness));
                extensions[Use("KHR_materials_sheen")] = sheen;
            }
            if (layers.Anisotropy != 0)
            {
                // The format has no negative strength: the same highlight is the positive one turned a quarter.
                var anisotropy = new JsonObject
                {
                    ["anisotropyStrength"] = MathF.Abs(layers.Anisotropy),
                    ["anisotropyRotation"] = layers.AnisotropyRotation + (layers.Anisotropy < 0 ? MathF.PI / 2 : 0),
                };
                Set(anisotropy, "anisotropyTexture", Map(maps.Anisotropy));
                extensions[Use("KHR_materials_anisotropy")] = anisotropy;
            }
            if (layers.Transmission > 0 && layers.ThinTransmission)
                extensions[Use("KHR_materials_diffuse_transmission")] = new JsonObject { ["diffuseTransmissionFactor"] = layers.Transmission };
            else if (layers.Transmission > 0)
            {
                var transmission = new JsonObject { ["transmissionFactor"] = layers.Transmission };
                Set(transmission, "transmissionTexture", Map(maps.Transmission));
                extensions[Use("KHR_materials_transmission")] = transmission;
            }
            var absorbs = layers.AttenuationDistance is > 0 and < 1e30f && layers.AttenuationColor != Vector3.One;
            if (layers.Thickness > 0 || absorbs)
            {
                var volume = new JsonObject { ["thicknessFactor"] = layers.Thickness, ["attenuationColor"] = Color(layers.AttenuationColor) };
                if (layers.AttenuationDistance is > 0 and < 1e30f) volume["attenuationDistance"] = layers.AttenuationDistance;
                Set(volume, "thicknessTexture", Map(maps.Thickness));
                extensions[Use("KHR_materials_volume")] = volume;
            }
            if (layers.IndexOfRefraction != 1.5f) extensions[Use("KHR_materials_ior")] = new JsonObject { ["ior"] = MathF.Max(1, layers.IndexOfRefraction) };
            if (layers.Iridescence > 0)
            {
                var film = new JsonObject
                {
                    ["iridescenceFactor"] = layers.Iridescence, ["iridescenceIor"] = layers.IridescenceIndexOfRefraction,
                    ["iridescenceThicknessMinimum"] = layers.IridescenceThicknessMinimum, ["iridescenceThicknessMaximum"] = layers.IridescenceThicknessMaximum,
                };
                Set(film, "iridescenceTexture", Map(maps.Iridescence));
                Set(film, "iridescenceThicknessTexture", Map(maps.IridescenceThickness));
                extensions[Use("KHR_materials_iridescence")] = film;
            }
            if (extensions.Count > 0) json["extensions"] = extensions;
            return json;

            static void Set(JsonObject target, string name, JsonObject? value)
            {
                if (value is not null) target[name] = value;
            }
        }

        private static JsonArray Color(Vector3 color)
        {
            color = Vector3.Clamp(color, Vector3.Zero, Vector3.One);
            return Numbers(color.X, color.Y, color.Z);
        }

        private JsonObject Skin(ImportedSkin skin)
        {
            var matrices = skin.InverseBindMatrices.ToArray();
            // The format asks for an exact last row, which a matrix inverse only comes close to.
            for (var i = 0; i < matrices.Length; i++) (matrices[i].M14, matrices[i].M24, matrices[i].M34, matrices[i].M44) = (0, 0, 0, 1);
            return new()
            {
                ["name"] = skin.Name, ["joints"] = Numbers(skin.Joints),
                ["inverseBindMatrices"] = Shared(skin.InverseBindMatrices, () => Vectors<Matrix4x4>(matrices, "MAT4")),
            };
        }

        private JsonObject Animation(AnimationClip clip)
        {
            var (channels, samplers) = (new JsonArray(), new JsonArray());
            foreach (var channel in clip.Channels)
            {
                var output = channel switch
                {
                    VectorChannel vectors => Shared(vectors.Values, () => Vectors<Vector3>(vectors.Values, "VEC3")),
                    RotationChannel turns => Shared(turns.Values, () => Vectors<Quaternion>(
                        turns.Interpolation == AnimationInterpolation.CubicSpline ? turns.Values : [.. turns.Values.Select(Quaternion.Normalize)], "VEC4")),
                    MorphWeightChannel weights => Shared(weights.Values, () => Vectors<float>([.. weights.Values.SelectMany(value => value)], "SCALAR")),
                    _ => throw new NotSupportedException(),
                };
                samplers.Add((JsonNode)new JsonObject
                {
                    ["input"] = Shared(channel.Times, () => Vectors<float>(channel.Times, "SCALAR", bounds: true)),
                    ["output"] = output,
                    ["interpolation"] = channel.Interpolation switch { AnimationInterpolation.Step => "STEP", AnimationInterpolation.CubicSpline => "CUBICSPLINE", _ => "LINEAR" },
                });
                channels.Add((JsonNode)new JsonObject
                {
                    ["sampler"] = samplers.Count - 1,
                    ["target"] = new JsonObject
                    {
                        ["node"] = channel.TargetNode,
                        ["path"] = channel.Path switch { AnimationPath.Translation => "translation", AnimationPath.Rotation => "rotation", AnimationPath.Scale => "scale", _ => "weights" },
                    },
                });
            }
            return new() { ["name"] = clip.Name, ["channels"] = channels, ["samplers"] = samplers };
        }

        private static JsonObject Camera(ImportedCamera camera)
        {
            var json = new JsonObject { ["name"] = camera.Name };
            if (camera.FieldOfView > 0)
            {
                json["type"] = "perspective";
                json["perspective"] = new JsonObject { ["yfov"] = camera.FieldOfView, ["znear"] = camera.Near, ["zfar"] = camera.Far };
            }
            else
            {
                json["type"] = "orthographic";
                // The scene sets no width, which follows the window; the file needs one.
                json["orthographic"] = new JsonObject
                {
                    ["xmag"] = camera.OrthographicSize * 16 / 9, ["ymag"] = camera.OrthographicSize, ["znear"] = camera.Near, ["zfar"] = camera.Far,
                };
            }
            return json;
        }

        private static JsonObject Light(ImportedLight light)
        {
            // A color above 1 is not allowed, and is the same light as a stronger one.
            var peak = MathF.Max(1, MathF.Max(light.Color.X, MathF.Max(light.Color.Y, light.Color.Z)));
            var json = new JsonObject
            {
                ["name"] = light.Name, ["type"] = light.Type switch { LightType.Directional => "directional", LightType.Spot => "spot", _ => "point" },
                ["color"] = Color(light.Color / peak), ["intensity"] = light.Intensity * peak,
            };
            if (light.Range > 0 && light.Type != LightType.Directional) json["range"] = light.Range;
            if (light.Type == LightType.Spot)
            {
                var outer = Math.Clamp(light.OuterAngle, 1e-3f, MathF.PI / 2);
                json["spot"] = new JsonObject { ["innerConeAngle"] = Math.Clamp(light.InnerAngle, 0, outer * 0.999f), ["outerConeAngle"] = outer };
            }
            return json;
        }
    }
}
