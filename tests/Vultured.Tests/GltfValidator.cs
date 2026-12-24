using System.Buffers.Binary;
using System.Text.Json;

namespace Vultured.Tests;

/// <summary>
/// The structural rules of glTF 2.0 that an exported file has to follow, read from the bytes with nothing of the exporter
/// or the importer: chunk lengths, buffer and accessor bounds, required fields, indices into every array and value ranges.
/// </summary>
internal static class GltfValidator
{
    private static readonly Dictionary<string, int> Components = new() { ["SCALAR"] = 1, ["VEC2"] = 2, ["VEC3"] = 3, ["VEC4"] = 4, ["MAT4"] = 16 };

    public static JsonElement Check(GltfExport export)
    {
        var errors = new List<string>();
        var (document, binary) = export.Container == GltfContainer.Glb ? ReadGlb(export.Main) : (JsonDocument.Parse(export.Main).RootElement, null);
        new Pass(document, binary, export.Files, errors).Run();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return document;
    }

    private static (JsonElement, byte[]?) ReadGlb(byte[] file)
    {
        uint At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset));
        Assert.Equal((0x46546C67u, 2u, (uint)file.Length), (At(0), At(4), At(8)));
        var length = (int)At(12);
        Assert.Equal((0x4E4F534Au, 0), (At(16), length % 4));
        var document = JsonDocument.Parse(file.AsMemory(20, length)).RootElement;
        var next = 20 + length;
        if (next == file.Length) return (document, null);
        var size = (int)At(next);
        Assert.Equal((0x004E4942u, 0, file.Length), (At(next + 4), size % 4, next + 8 + size));
        return (document, file[(next + 8)..]);
    }

    private sealed class Pass(JsonElement root, byte[]? binary, IReadOnlyDictionary<string, byte[]> files, List<string> errors)
    {
        private readonly HashSet<string> _used = [];

        private void Require(bool holds, string message)
        {
            if (!holds) errors.Add(message);
        }

        private static JsonElement[] List(JsonElement parent, string name) => parent.TryGetProperty(name, out var list) ? [.. list.EnumerateArray()] : [];
        private static int? Int(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) ? value.GetInt32() : null;
        private static float[] Floats(JsonElement parent, string name) => [.. List(parent, name).Select(value => value.GetSingle())];
        private int Count(string name) => List(root, name).Length;

        private void Index(JsonElement parent, string name, string target, string where, bool required = false)
        {
            if (Int(parent, name) is { } index) Require(index >= 0 && index < Count(target), $"{where}.{name} {index} is outside {target}[{Count(target)}]");
            else Require(!required, $"{where} has no {name}");
        }

        public void Run()
        {
            Require(root.GetProperty("asset").GetProperty("version").GetString() == "2.0", "asset.version is not 2.0");
            foreach (var property in root.EnumerateObject().Where(property => property.Value.ValueKind == JsonValueKind.Array))
                Require(property.Value.GetArrayLength() > 0, $"{property.Name} is empty");
            Each("buffers", Buffer);
            Each("bufferViews", View);
            Each("accessors", (accessor, at) => Accessor(accessor, at));
            Each("images", Image);
            Each("samplers", Sampler);
            Each("textures", (texture, at) => { Index(texture, "source", "images", at, required: true); Index(texture, "sampler", "samplers", at); });
            Each("materials", Material);
            Each("meshes", Mesh);
            Each("cameras", Camera);
            Each("skins", Skin);
            Each("nodes", Node);
            Each("animations", Animation);
            foreach (var scene in List(root, "scenes"))
                foreach (var node in List(scene, "nodes")) Require(node.GetInt32() < Count("nodes"), "a scene names a missing node");
            Index(root, "scene", "scenes", "the document");
            Tree();
            Extensions(root);
            var listed = List(root, "extensionsUsed").Select(name => name.GetString()!).ToHashSet();
            Require(listed.SetEquals(_used), $"extensionsUsed lists {string.Join(", ", listed)}, the document uses {string.Join(", ", _used)}");
        }

        private void Each(string name, Action<JsonElement, string> check)
        {
            var list = List(root, name);
            for (var index = 0; index < list.Length; index++) check(list[index], $"{name}[{index}]");
        }

        private void Buffer(JsonElement buffer, string at)
        {
            var length = buffer.GetProperty("byteLength").GetInt32();
            Require(length > 0, $"{at} is empty");
            Require(Bytes(buffer) is { } bytes && (buffer.TryGetProperty("uri", out _) ? bytes.Length == length : bytes.Length >= length && bytes.Length < length + 4),
                $"{at} says {length} bytes, which its data does not have");
        }

        private byte[]? Bytes(JsonElement buffer) => buffer.TryGetProperty("uri", out var uri) ? files.GetValueOrDefault(Uri.UnescapeDataString(uri.GetString()!)) : binary;

        private void View(JsonElement view, string at)
        {
            Index(view, "buffer", "buffers", at, required: true);
            var end = (long)(Int(view, "byteOffset") ?? 0) + view.GetProperty("byteLength").GetInt32();
            Require(view.GetProperty("byteLength").GetInt32() > 0 && end <= List(root, "buffers")[view.GetProperty("buffer").GetInt32()].GetProperty("byteLength").GetInt32(), $"{at} ends outside its buffer");
            if (Int(view, "target") is { } target) Require(target is 34962 or 34963, $"{at}.target is {target}");
        }

        private ReadOnlySpan<byte> Data(JsonElement accessor)
        {
            var view = List(root, "bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            var bytes = Bytes(List(root, "buffers")[view.GetProperty("buffer").GetInt32()])!;
            return bytes.AsSpan((Int(view, "byteOffset") ?? 0) + (Int(accessor, "byteOffset") ?? 0), view.GetProperty("byteLength").GetInt32());
        }

        private static int Size(int component) => component switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => 0 };

        private float[] Read(int index)
        {
            var accessor = List(root, "accessors")[index];
            var (component, count) = (accessor.GetProperty("componentType").GetInt32(), accessor.GetProperty("count").GetInt32() * Components[accessor.GetProperty("type").GetString()!]);
            var data = Data(accessor);
            var values = new float[count];
            for (var i = 0; i < count; i++)
                values[i] = component switch
                {
                    5126 => BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..]), 5125 => BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]),
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]), _ => data[i],
                };
            return values;
        }

        private void Accessor(JsonElement accessor, string at)
        {
            Index(accessor, "bufferView", "bufferViews", at, required: true);
            var (component, count, type) = (accessor.GetProperty("componentType").GetInt32(), accessor.GetProperty("count").GetInt32(), accessor.GetProperty("type").GetString()!);
            Require(count > 0 && Size(component) > 0 && Components.ContainsKey(type), $"{at} has count {count}, component {component}, type {type}");
            var view = List(root, "bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
            Require((Int(view, "byteOffset") ?? 0) % Size(component) == 0, $"{at} is not aligned");
            Require(count * Components[type] * Size(component) <= view.GetProperty("byteLength").GetInt32(), $"{at} ends outside its view");
            var values = Read(int.Parse(at["accessors[".Length..^1]));
            if (component == 5126) Require(values.All(float.IsFinite), $"{at} holds a number that is not finite");
            if (!accessor.TryGetProperty("min", out _)) return;
            var (low, high, size) = (Floats(accessor, "min"), Floats(accessor, "max"), Components[type]);
            for (var channel = 0; channel < size; channel++)
            {
                var column = values.Where((_, i) => i % size == channel).ToArray();
                Require(low[channel] == column.Min() && high[channel] == column.Max(), $"{at} has the wrong bounds in channel {channel}");
            }
        }

        private void Image(JsonElement image, string at)
        {
            if (image.TryGetProperty("uri", out var uri))
            {
                Require(files.TryGetValue(Uri.UnescapeDataString(uri.GetString()!), out var file) && (file[0] == 0x89 || file[0] == 0xFF), $"{at} names a missing file");
                return;
            }
            Index(image, "bufferView", "bufferViews", at, required: true);
            var start = Data(image)[0];
            Require(image.GetProperty("mimeType").GetString() == (start == 0x89 ? "image/png" : "image/jpeg"), $"{at} has the wrong MIME type");
        }

        private void Sampler(JsonElement sampler, string at) =>
            Require(Int(sampler, "magFilter") is null or 9728 or 9729 && Int(sampler, "minFilter") is null or 9728 or 9729 or (>= 9984 and <= 9987)
                && Int(sampler, "wrapS") is null or 10497 or 33071 or 33648 && Int(sampler, "wrapT") is null or 10497 or 33071 or 33648, $"{at} has an unknown mode");

        private void Material(JsonElement material, string at)
        {
            Textures(material, at);
            var surface = material.GetProperty("pbrMetallicRoughness");
            foreach (var name in new[] { "metallicFactor", "roughnessFactor" })
                if (surface.TryGetProperty(name, out var factor)) Require(factor.GetSingle() is >= 0 and <= 1, $"{at}.{name} is outside 0 to 1");
            Require(Floats(surface, "baseColorFactor").Concat(Floats(material, "emissiveFactor")).All(value => value is >= 0 and <= 1), $"{at} has a color outside 0 to 1");
            if (material.TryGetProperty("alphaMode", out var mode)) Require(mode.GetString() is "OPAQUE" or "MASK" or "BLEND", $"{at} has an unknown alpha mode");
            Require(!material.TryGetProperty("alphaCutoff", out _) || mode.GetString() == "MASK", $"{at} has a cutoff without a mask");
        }

        private void Textures(JsonElement element, string at)
        {
            foreach (var property in element.EnumerateObject().Where(property => property.Value.ValueKind == JsonValueKind.Object))
            {
                if (property.Name.EndsWith("Texture", StringComparison.Ordinal)) Index(property.Value, "index", "textures", $"{at}.{property.Name}", required: true);
                Textures(property.Value, $"{at}.{property.Name}");
            }
        }

        private int AccessorCount(int accessor) => List(root, "accessors")[accessor].GetProperty("count").GetInt32();

        private void Mesh(JsonElement mesh, string at)
        {
            Require(List(mesh, "primitives").Length > 0, $"{at} has no primitives");
            var targets = List(mesh, "primitives").Select(primitive => List(primitive, "targets").Length).Distinct().Count();
            Require(targets == 1, $"the primitives of {at} have different numbers of targets");
            foreach (var primitive in List(mesh, "primitives"))
            {
                Index(primitive, "material", "materials", at);
                Index(primitive, "indices", "accessors", at, required: true);
                var attributes = primitive.GetProperty("attributes").EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetInt32());
                Require(attributes.ContainsKey("POSITION"), $"{at} has no positions");
                var count = AccessorCount(attributes["POSITION"]);
                Require(List(root, "accessors")[attributes["POSITION"]].TryGetProperty("min", out _), $"the positions of {at} have no bounds");
                Require(attributes.Values.All(accessor => AccessorCount(accessor) == count), $"{at} has streams of different lengths");
                var indices = Read(primitive.GetProperty("indices").GetInt32());
                Require(indices.Length % 3 == 0 && indices.All(index => index < count), $"{at} has an index outside its {count} vertices");
                foreach (var target in List(primitive, "targets"))
                    Require(target.EnumerateObject().All(item => AccessorCount(item.Value.GetInt32()) == count), $"{at} has a target of another length");
                foreach (var name in new[] { "NORMAL", "TANGENT" })
                    if (attributes.TryGetValue(name, out var accessor))
                        Require(Read(accessor).Chunk(name == "NORMAL" ? 3 : 4).All(value => MathF.Abs(value[0] * value[0] + value[1] * value[1] + value[2] * value[2] - 1) < 1e-3f), $"{at} has a {name} that is not a unit vector");
                Require(attributes.ContainsKey("JOINTS_0") == attributes.ContainsKey("WEIGHTS_0"), $"{at} has joints without weights");
                if (attributes.TryGetValue("WEIGHTS_0", out var weights)) Require(Read(weights).Chunk(4).All(value => MathF.Abs(value.Sum() - 1) < 1e-3f), $"{at} has weights that do not add up to 1");
            }
        }

        private void Camera(JsonElement camera, string at)
        {
            var kind = camera.GetProperty("type").GetString()!;
            var lens = camera.GetProperty(kind);
            Require(kind == "perspective" ? lens.GetProperty("yfov").GetSingle() > 0 && lens.GetProperty("znear").GetSingle() > 0
                : lens.GetProperty("xmag").GetSingle() != 0 && lens.GetProperty("ymag").GetSingle() != 0, $"{at} has no field of view");
            Require(lens.GetProperty("zfar").GetSingle() > lens.GetProperty("znear").GetSingle(), $"{at} has no depth");
        }

        private void Skin(JsonElement skin, string at)
        {
            var joints = List(skin, "joints").Select(joint => joint.GetInt32()).ToArray();
            Require(joints.Length > 0 && joints.Distinct().Count() == joints.Length && joints.All(joint => joint < Count("nodes")), $"{at} has wrong joints");
            if (Int(skin, "inverseBindMatrices") is not { } matrices) return;
            Require(AccessorCount(matrices) >= joints.Length, $"{at} has too few matrices");
            Require(Read(matrices).Chunk(16).All(matrix => (matrix[3], matrix[7], matrix[11], matrix[15]) == (0, 0, 0, 1)), $"{at} has a matrix that is not affine");
        }

        private void Node(JsonElement node, string at)
        {
            Index(node, "mesh", "meshes", at);
            Index(node, "skin", "skins", at);
            Index(node, "camera", "cameras", at);
            foreach (var child in List(node, "children")) Require(child.GetInt32() < Count("nodes"), $"{at} has a missing child");
            if (Floats(node, "rotation") is { Length: > 0 } turn) Require(MathF.Abs(turn.Sum(value => value * value) - 1) < 1e-4f, $"{at} has a rotation that is not a unit quaternion");
            if (Int(node, "skin") is { } skin && Int(node, "mesh") is { } mesh)
                foreach (var primitive in List(List(root, "meshes")[mesh], "primitives"))
                {
                    var joints = primitive.GetProperty("attributes").TryGetProperty("JOINTS_0", out var accessor) ? Read(accessor.GetInt32()) : [];
                    Require(joints.Length > 0 && joints.Max() < List(List(root, "skins")[skin], "joints").Length, $"{at} has a joint outside its skin");
                }
        }

        /// <summary>Every node has at most one parent, and none is below itself.</summary>
        private void Tree()
        {
            var parents = new Dictionary<int, int>();
            var nodes = List(root, "nodes");
            for (var index = 0; index < nodes.Length; index++)
                foreach (var child in List(nodes[index], "children")) Require(parents.TryAdd(child.GetInt32(), index), $"nodes[{child}] has two parents");
            for (var index = 0; index < nodes.Length; index++)
            {
                var (at, steps) = (index, 0);
                while (parents.TryGetValue(at, out var parent) && steps++ <= nodes.Length) at = parent;
                Require(steps <= nodes.Length, $"nodes[{index}] is below itself");
            }
            foreach (var scene in List(root, "scenes"))
                foreach (var node in List(scene, "nodes")) Require(!parents.ContainsKey(node.GetInt32()), "a scene names a node that has a parent");
        }

        private void Animation(JsonElement animation, string at)
        {
            var samplers = List(animation, "samplers");
            Require(List(animation, "channels").Length > 0 && samplers.Length > 0, $"{at} is empty");
            var targets = new HashSet<(int, string)>();
            foreach (var channel in List(animation, "channels"))
            {
                var target = channel.GetProperty("target");
                Index(target, "node", "nodes", at, required: true);
                var path = target.GetProperty("path").GetString()!;
                Require(targets.Add((target.GetProperty("node").GetInt32(), path)), $"{at} moves the {path} of a node twice");
                var sampler = samplers[channel.GetProperty("sampler").GetInt32()];
                var (input, output) = (sampler.GetProperty("input").GetInt32(), sampler.GetProperty("output").GetInt32());
                var times = Read(input);
                Require(List(root, "accessors")[input].TryGetProperty("min", out _) && times[0] >= 0 && times.Zip(times.Skip(1)).All(pair => pair.First < pair.Second), $"{at} has key times out of order");
                var keys = times.Length * (sampler.GetProperty("interpolation").GetString() == "CUBICSPLINE" ? 3 : 1);
                Require(path == "weights" ? AccessorCount(output) % keys == 0 : AccessorCount(output) == keys, $"{at} has {AccessorCount(output)} values for {keys} keys");
                Require(List(root, "accessors")[output].GetProperty("type").GetString() == path switch { "rotation" => "VEC4", "weights" => "SCALAR", _ => "VEC3" }, $"{at} has the wrong type for {path}");
            }
        }

        private void Extensions(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Extensions(item);
            if (element.ValueKind != JsonValueKind.Object) return;
            foreach (var property in element.EnumerateObject())
            {
                if (property.Name == "extensions") _used.UnionWith(property.Value.EnumerateObject().Select(extension => extension.Name));
                Extensions(property.Value);
            }
        }
    }
}
