using System.Buffers.Binary;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>
/// Rewrites a glTF document so that its compressed geometry reads as plain accessors: the decoded data goes to a buffer of its own,
/// <see cref="BufferName"/>, and the extensions leave the document. Images in WebP and KTX2 are kept apart, for the engine's own decoders.
/// </summary>
internal sealed class GltfDecompressor(JsonObject root, ReadOnlyMemory<byte> binaryChunk, Func<string, byte[]> readFile)
{
    public const string BufferName = "vultured-decoded.bin";
    public const string Draco = "KHR_draco_mesh_compression";
    public const string Quantization = "KHR_mesh_quantization";
    /// <summary>Two names of the same extension, the second of which allows newer streams.</summary>
    public static readonly string[] Meshopt = ["EXT_meshopt_compression", "KHR_meshopt_compression"];
    /// <summary>Extensions that give a texture an image in a format besides PNG and JPEG that is read.</summary>
    public static readonly string[] Images = ["KHR_texture_basisu", "EXT_texture_webp"];

    private readonly MemoryStream _decoded = new();
    private readonly Dictionary<int, ReadOnlyMemory<byte>> _buffers = [];
    private readonly HashSet<int> _filled = [];

    /// <summary>The content of <see cref="BufferName"/>, empty when nothing was compressed.</summary>
    public byte[] Decoded => _decoded.ToArray();
    /// <summary>The files of the images that are neither PNG nor JPEG, by index.</summary>
    public Dictionary<int, byte[]> OwnImages { get; } = [];
    /// <summary>The textures left without an image, because it is in a format that is not read, and that format.</summary>
    public List<(string Texture, string Format)> Unread { get; } = [];
    /// <summary>What the file is compressed with, for the report.</summary>
    public SortedSet<string> Compression { get; } = new(StringComparer.Ordinal);

    public void Run()
    {
        ReadImages();
        DecodeViews();
        DecodeDraco();
        if (_decoded.Length > 0) List(root, "buffers").Add(new JsonObject { ["byteLength"] = _decoded.Length, ["uri"] = BufferName });
        foreach (var name in (string[])[Draco, .. Meshopt, .. Images])
            foreach (var list in (string[])["extensionsUsed", "extensionsRequired"])
                if (root[list] is JsonArray names)
                {
                    names.RemoveAll(entry => (string?)entry == name);
                    if (names.Count == 0) root.Remove(list);
                }
        if ((root["extensionsUsed"] as JsonArray)?.Any(name => (string?)name == Quantization) == true) Compression.Add("quantized attributes");
    }

    private static JsonArray List(JsonObject owner, string name)
    {
        if (owner[name] is JsonArray list) return list;
        owner[name] = list = [];
        return list;
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? list) => (list as JsonArray ?? []).OfType<JsonObject>();

    private JsonObject At(string list, int index) =>
        (root[list] as JsonArray) is { } items && (uint)index < (uint)items.Count && items[index] is JsonObject item ? item
            : throw new InvalidDataException($"The glTF file names an entry of {list} that is not there.");

    private static int Number(JsonObject owner, string name, int otherwise = 0) => (int?)owner[name] ?? otherwise;

    /// <summary>The entry of an extension, which leaves the object it was in.</summary>
    private static JsonObject? TakeExtension(JsonObject owner, string name)
    {
        if (owner["extensions"] is not JsonObject extensions || extensions[name] is not JsonObject extension) return null;
        extensions.Remove(name);
        if (extensions.Count == 0) owner.Remove("extensions");
        return extension;
    }

    private ReadOnlyMemory<byte> Slice(int buffer, long offset, long length)
    {
        if (!_buffers.TryGetValue(buffer, out var data))
        {
            var uri = (string?)At("buffers", buffer)["uri"];
            _buffers[buffer] = data = uri is null ? binaryChunk : ReadUri(uri);
        }
        return offset >= 0 && length >= 0 && offset + length <= data.Length ? data.Slice((int)offset, (int)length)
            : throw new InvalidDataException("The glTF file ends before its data does.");
    }

    private ReadOnlyMemory<byte> View(int index)
    {
        var view = At("bufferViews", index);
        return Slice(Number(view, "buffer"), Number(view, "byteOffset"), Number(view, "byteLength"));
    }

    private byte[] ReadUri(string uri) => !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? readFile(uri)
        : uri.IndexOf(";base64,", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? Convert.FromBase64String(uri[(at + 8)..])
        : throw new InvalidDataException("The glTF file has a data URI that is not base64.");

    /// <summary>Damaged data fails in many ways inside a decoder. They all become one that says where.</summary>
    private static T Decode<T>(string what, Func<T> decode)
    {
        try { return decode(); }
        catch (Exception error) when (error is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException or EndOfStreamException)
        {
            throw new InvalidDataException($"{what} cannot be decoded. {(error is InvalidDataException ? error.Message : "Its data is damaged.")}", error);
        }
    }

    private int Append(ReadOnlySpan<byte> data)
    {
        while (_decoded.Length % 4 != 0) _decoded.WriteByte(0);
        if (_decoded.Length + data.Length > int.MaxValue / 2) throw new NotSupportedException("The file has more than 1 GB of compressed geometry.");
        var at = (int)_decoded.Length;
        _decoded.Write(data);
        return at;
    }

    /// <summary>The buffer that <see cref="Run"/> adds at the end.</summary>
    private int DecodedBuffer => field == 0 ? field = List(root, "buffers").Count : field;

    private void ReadImages()
    {
        var images = root["images"] as JsonArray ?? [];
        foreach (var (texture, index) in Objects(root["textures"]).Select((texture, index) => (texture, index)))
        {
            // A PNG or JPEG beside the compressed image is the better source: it has not lost anything to the compression.
            foreach (var name in Images)
                if (TakeExtension(texture, name) is { } extension && texture["source"] is null) texture["source"] = extension["source"]?.DeepClone();
            // SharpGLTF prefers the image of an extension that is not read here, such as DDS, and stops at one it cannot read.
            string? unread = null;
            foreach (var name in (texture["extensions"] as JsonObject)?.Where(other => (other.Value as JsonObject)?["source"] is not null).Select(other => other.Key).ToArray() ?? [])
            {
                TakeExtension(texture, name);
                unread ??= name;
            }
            if (Number(texture, "source", -1) is var source && (uint)source < (uint)images.Count && images[source] is JsonObject own && !IsRead(TypeOf(own)))
            {
                unread ??= TypeOf(own);
                texture.Remove("source");
            }
            if (texture["source"] is null && unread is not null) Unread.Add(((string?)texture["name"] ?? $"Texture {index}", unread));
        }
        var used = Objects(root["textures"]).Select(texture => Number(texture, "source", -1)).ToHashSet();
        for (var index = 0; index < images.Count; index++)
        {
            if (images[index] is not JsonObject image) continue;
            var (uri, type) = ((string?)image["uri"], TypeOf(image));
            if (IsRead(type) && type is not ("image/webp" or "image/ktx2")) continue;
            if (used.Contains(index))
            {
                var content = uri is null ? View(Number(image, "bufferView", -1)).ToArray() : ReadUri(uri);
                OwnImages[index] = content;
                Compression.Add(Decode($"The image '{(string?)image["name"] ?? $"Image {index}"}'", () => Describe(content)));
            }
            // SharpGLTF reads a white pixel in its place, so that no index changes.
            images[index] = new JsonObject { ["name"] = (string?)image["name"], ["uri"] = "data:image/png;base64," + Convert.ToBase64String(GltfImporter.BlankImage) };
        }
        Compression.Remove("");
    }

    /// <summary>The media type of an image, from its file name when it has none, or empty.</summary>
    private static string TypeOf(JsonObject image) => ((string?)image["mimeType"] ?? ((string?)image["uri"] is not { } uri ? "" : uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? uri[5..Math.Max(5, uri.IndexOf(';'))]
        : Path.GetExtension(uri).ToLowerInvariant() switch { ".webp" => "image/webp", ".ktx2" => "image/ktx2", ".dds" => "image/vnd-ms.dds", ".avif" => "image/avif", _ => "" })).ToLowerInvariant();

    /// <summary>Whether an image can be decoded. One without a type may be, and says so when it is read.</summary>
    private static bool IsRead(string type) => type is "image/png" or "image/jpeg" or "image/jpg" or "image/webp" or "image/ktx2" || !type.StartsWith("image/", StringComparison.Ordinal);

    private static string Describe(byte[] image) => WebP.Is(image) ? WebP.ReadSize(image).Lossless ? "WebP lossless textures" : "WebP textures"
        : BasisTexture.Is(image) ? $"KTX2 {BasisTexture.ReadInfo(image).Name} textures" : CookedTexture.IsKtx2(image) ? "KTX2 textures" : "";

    private void DecodeViews()
    {
        var views = Objects(root["bufferViews"]).ToArray();
        var packedViews = new HashSet<int>();
        for (var index = 0; index < views.Length; index++)
            foreach (var name in Meshopt)
            {
                if (TakeExtension(views[index], name) is not { } packed) continue;
                var data = Decode($"The buffer view {index}", () => Vultured.Meshopt.Decode(
                    Slice(Number(packed, "buffer"), Number(packed, "byteOffset"), Number(packed, "byteLength")).Span,
                    Number(packed, "count"), Number(packed, "byteStride"), (string?)packed["mode"] ?? "", (string?)packed["filter"]));
                views[index]["buffer"] = DecodedBuffer;
                views[index]["byteOffset"] = Append(data);
                views[index]["byteLength"] = data.Length;
                packedViews.Add(index);
                Compression.Add("meshopt geometry");
            }
        // The limits in the file are those of the values before a filter rounded them.
        foreach (var accessor in Objects(root["accessors"]))
            if (packedViews.Contains(Number(accessor, "bufferView", -1)))
            {
                accessor.Remove("min");
                accessor.Remove("max");
            }
        // A buffer that only says where the data would be without the compression has no file.
        foreach (var buffer in Objects(root["buffers"]))
            foreach (var name in Meshopt)
                if (TakeExtension(buffer, name) is not null && buffer["uri"] is null)
                {
                    buffer["byteLength"] = 4;
                    buffer["uri"] = "data:application/octet-stream;base64,AAAAAA==";
                }
    }

    private void DecodeDraco()
    {
        var meshes = new Dictionary<int, DracoMesh>();
        // The accessors made for a compressed mesh: other primitives can share it, with materials of their own.
        var made = new Dictionary<(int View, int Attribute, int Accessor), int>();
        foreach (var (mesh, meshIndex) in Objects(root["meshes"]).Select((mesh, index) => (mesh, index)))
            foreach (var primitive in Objects(mesh["primitives"]))
            {
                var name = $"The mesh '{(string?)mesh["name"] ?? $"Mesh {meshIndex}"}'";
                if (TakeExtension(primitive, Draco) is { } extension)
                {
                    var view = Number(extension, "bufferView", -1);
                    if (!meshes.TryGetValue(view, out var decoded)) meshes[view] = decoded = Decode(name, () => DracoMesh.Decode(View(view)));
                    var attributes = primitive["attributes"] as JsonObject ?? [];
                    var weights = WeightScales(decoded, extension["attributes"] as JsonObject ?? []);
                    foreach (var (semantic, id) in extension["attributes"] as JsonObject ?? [])
                    {
                        var attribute = decoded.Attributes.FirstOrDefault(item => item.Id == (int?)id)
                            ?? throw new InvalidDataException($"{name} has no {semantic} in its Draco data.");
                        attributes[semantic] = Store(view, attribute.Id, Number(attributes, semantic, -1), $"{name} has a {semantic} that does not fit its accessor.",
                            accessor => WriteAttribute(accessor, decoded, attribute, semantic, weights));
                    }
                    if (primitive["indices"] is null)
                    {
                        List(root, "accessors").Add(new JsonObject { ["componentType"] = 5125, ["type"] = "SCALAR" });
                        primitive["indices"] = List(root, "accessors").Count - 1;
                    }
                    primitive["indices"] = Store(view, -1, Number(primitive, "indices"), "", accessor => WriteIndices(accessor, decoded));
                    // Strips are decoded to triangles.
                    primitive.Remove("mode");
                    Compression.Add("Draco geometry");
                }
                CheckData(primitive, name);
            }

        int Store(int view, int attribute, int accessor, string mismatch, Action<JsonObject> write)
        {
            if (made.TryGetValue((view, attribute, accessor), out var stored)) return stored;
            var target = At("accessors", accessor);
            stored = accessor;
            if (!_filled.Add(accessor))
            {
                // Two compressed meshes that share an accessor's description need one each.
                List(root, "accessors").Add(target = target.DeepClone().AsObject());
                stored = List(root, "accessors").Count - 1;
                _filled.Add(stored);
            }
            foreach (var old in (string[])["byteOffset", "min", "max", "sparse"]) target.Remove(old);
            try { write(target); }
            catch (FormatException error) { throw new InvalidDataException(mismatch, error); }
            return made[(view, attribute, accessor)] = stored;
        }
    }

    /// <summary>Stops at geometry without data, which would import as an empty mesh: an extension that is not read holds it.</summary>
    private void CheckData(JsonObject primitive, string name)
    {
        var accessors = new[] { (primitive["attributes"] as JsonObject)?["POSITION"], primitive["indices"] }.OfType<JsonNode>().Select(index => At("accessors", (int)index));
        if (accessors.All(accessor => accessor["bufferView"] is not null || accessor["sparse"] is not null || Number(accessor, "count") == 0)) return;
        var extensions = (primitive["extensions"] as JsonObject)?.Select(extension => extension.Key).Where(key => key != "KHR_materials_variants").ToArray() ?? [];
        throw new NotSupportedException(extensions.Length == 0 ? $"{name} has no vertex data in the file."
            : $"{name} has its vertex data in {string.Join(", ", extensions)}, which Vultured does not read. Export the file without it.");
    }

    private void SetView(JsonObject accessor, byte[] data, int count, int stride, bool isStride)
    {
        var views = List(root, "bufferViews");
        var view = new JsonObject { ["buffer"] = DecodedBuffer, ["byteOffset"] = Append(data), ["byteLength"] = data.Length };
        if (isStride) view["byteStride"] = stride;
        views.Add(view);
        accessor["bufferView"] = views.Count - 1;
        accessor["count"] = count;
    }

    private void WriteIndices(JsonObject accessor, DracoMesh mesh)
    {
        var data = new byte[mesh.Indices.Length * 4];
        for (var i = 0; i < mesh.Indices.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(i * 4), mesh.Indices[i]);
        accessor["componentType"] = 5125;
        SetView(accessor, data, mesh.Indices.Length, 4, false);
    }

    /// <summary>What brings the sum of the weights of each point back to 1: they lose it to the quantization.</summary>
    private static double[] WeightScales(DracoMesh mesh, JsonObject attributes)
    {
        var scales = new double[mesh.PointCount];
        foreach (var (semantic, id) in attributes)
            if (IsWeights(semantic) && mesh.Attributes.FirstOrDefault(item => item.Id == (int?)id) is { } weights)
                for (var point = 0; point < scales.Length; point++)
                    for (var component = 0; component < weights.Components; component++)
                        scales[point] += weights.Values[weights.ValueOfPoint[point] * weights.Components + component];
        foreach (ref var scale in scales.AsSpan()) scale = scale > 0 ? 1 / scale : 1;
        return scales;
    }

    private static bool IsWeights(string semantic) => semantic.StartsWith("WEIGHTS_", StringComparison.Ordinal);

    /// <summary>Makes a direction of length 1 again, and its handedness exactly 1 or -1.</summary>
    private static void RepairTangent(Span<double> tangent)
    {
        var length = Math.Sqrt(tangent[0] * tangent[0] + tangent[1] * tangent[1] + tangent[2] * tangent[2]);
        for (var i = 0; i < 3 && length > 0; i++) tangent[i] /= length;
        tangent[3] = tangent[3] < 0 ? -1 : 1;
    }

    private void WriteAttribute(JsonObject accessor, DracoMesh mesh, DracoAttribute attribute, string semantic, double[] weightScales)
    {
        var components = (string?)accessor["type"] switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 0 };
        if (components != attribute.Components) throw new FormatException();
        var type = Number(accessor, "componentType");
        var size = type switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new FormatException() };
        // Vertex data starts at multiples of four bytes.
        var stride = size * components + 3 & ~3;
        var data = new byte[mesh.PointCount * stride];
        var (minimum, maximum) = (new double[components], new double[components]);
        Array.Fill(minimum, double.MaxValue);
        Array.Fill(maximum, double.MinValue);
        Span<double> values = stackalloc double[4];
        for (var point = 0; point < mesh.PointCount; point++)
        {
            attribute.Values.AsSpan(attribute.ValueOfPoint[point] * components, components).CopyTo(values);
            if (type == 5126 && IsWeights(semantic))
                foreach (ref var weight in values) weight *= weightScales[point];
            if (type == 5126 && semantic == "TANGENT" && components == 4) RepairTangent(values);
            for (var component = 0; component < components; component++)
            {
                var value = values[component];
                var target = data.AsSpan(point * stride + component * size);
                switch (type)
                {
                    case 5120: target[0] = (byte)(sbyte)value; break;
                    case 5121: target[0] = (byte)value; break;
                    case 5122: BinaryPrimitives.WriteInt16LittleEndian(target, (short)value); break;
                    case 5123: BinaryPrimitives.WriteUInt16LittleEndian(target, (ushort)value); break;
                    case 5125: BinaryPrimitives.WriteUInt32LittleEndian(target, (uint)value); break;
                    default: BinaryPrimitives.WriteSingleLittleEndian(target, (float)value); break;
                }
                (minimum[component], maximum[component]) = (Math.Min(minimum[component], value), Math.Max(maximum[component], value));
            }
        }
        SetView(accessor, data, mesh.PointCount, stride, stride != size * components);
        if (semantic != "POSITION" || mesh.PointCount == 0) return;
        accessor["min"] = new JsonArray([.. minimum.Select(value => JsonValue.Create((float)value))]);
        accessor["max"] = new JsonArray([.. maximum.Select(value => JsonValue.Create((float)value))]);
    }
}
