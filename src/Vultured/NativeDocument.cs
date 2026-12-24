using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>Versioned binary representation of the scene and model schemas.</summary>
internal static partial class NativeDocument
{
    private const int Magic = 0x31434F44; // DOC1
    private enum Tag : byte { Null, False, True, Integer, Unsigned, Number, Text, Array, Object }

    [JsonSourceGenerationOptions(IncludeFields = true)]
    [JsonSerializable(typeof(ModelHeader))]
    private sealed partial class ModelJson : JsonSerializerContext;

    public static void WriteModel(Stream stream, ImportedModel model)
    {
        var meshes = model.Meshes.Select(mesh => new MeshHeader(mesh.Name, mesh.Primitives.Select(p => p.Material).ToArray())
        {
            MorphCounts = mesh.Primitives.Select(p => p.MorphTargets.Count).ToArray(),
            MorphNames = mesh.Primitives.Any(p => p.MorphTargets.Count > 0)
                ? mesh.Primitives.Select(p => p.MorphTargets.Select(target => target.Name).ToArray()).ToArray() : null,
            Colors = mesh.Primitives.Select(p => p.Data.Vertices.Any(vertex => vertex.HasColor)).ToArray(),
            VariantMaterials = model.Variants.Count == 0 ? null : mesh.Primitives.Select(p => p.VariantMaterials.ToArray()).ToArray(),
            LightmapUvs = mesh.Primitives.Any(p => p.Data.LightmapUvs is not null)
                ? mesh.Primitives.Select(p => p.Data.LightmapUvs).ToArray() : null,
            Lods = mesh.Primitives.Any(p => p.Data.Lods.Count > 0)
                ? mesh.Primitives.Select(p => p.Data.Lods.Select(lod => new LodHeader(lod.Indices.Length, lod.Error, lod.ScreenSize)).ToArray()).ToArray() : null,
        }).ToArray();
        var images = model.Images.Select(image => image.Name).ToArray();
        Write(stream, JsonSerializer.SerializeToElement(new ModelHeader(model with { Meshes = [], Images = [] }, meshes, images), ModelJson.Default.ModelHeader));
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        foreach (var image in model.Images)
        {
            writer.Write(image.Content.Length);
            writer.Write(image.Content);
        }
        foreach (var primitive in model.Meshes.SelectMany(mesh => mesh.Primitives))
        {
            var mesh = primitive.Data;
            writer.Write(mesh.Vertices.Count);
            foreach (var vertex in mesh.Vertices)
            {
                writer.Write(vertex.Position.X); writer.Write(vertex.Position.Y); writer.Write(vertex.Position.Z);
                writer.Write(vertex.Normal.X); writer.Write(vertex.Normal.Y); writer.Write(vertex.Normal.Z);
                writer.Write(vertex.TexCoord.X); writer.Write(vertex.TexCoord.Y);
                writer.Write(vertex.Tangent.X); writer.Write(vertex.Tangent.Y); writer.Write(vertex.Tangent.Z); writer.Write(vertex.Tangent.W);
            }
            if (mesh.Vertices.Any(vertex => vertex.HasColor))
                foreach (var vertex in mesh.Vertices)
                {
                    var color = vertex.Color * 255;
                    writer.Write((byte)MathF.Round(color.X)); writer.Write((byte)MathF.Round(color.Y));
                    writer.Write((byte)MathF.Round(color.Z)); writer.Write((byte)MathF.Round(color.W));
                }
            writer.Write(mesh.Indices.Count);
            foreach (var index in mesh.Indices) writer.Write(index);
            writer.Write(mesh.SkinWeights.Count);
            foreach (var weights in mesh.SkinWeights)
            {
                writer.Write(weights.J0); writer.Write(weights.J1); writer.Write(weights.J2); writer.Write(weights.J3);
                writer.Write(weights.Weights.X); writer.Write(weights.Weights.Y); writer.Write(weights.Weights.Z); writer.Write(weights.Weights.W);
            }
            foreach (var morph in primitive.MorphTargets)
            {
                WriteDeltas(morph.Positions);
                WriteDeltas(morph.Normals);
                WriteDeltas(morph.Tangents);
            }
            foreach (var lod in mesh.Lods)
                foreach (var index in lod.Indices) writer.Write(index);
        }

        void WriteDeltas(System.Numerics.Vector3[] values)
        {
            writer.Write(values.Length);
            foreach (var delta in values)
            {
                writer.Write(delta.X);
                writer.Write(delta.Y);
                writer.Write(delta.Z);
            }
        }
    }

    /// <param name="reopen">Opens the same stream again at its start, so the images can stream; null reads them only now.</param>
    public static ImportedModel ReadModel(Stream stream, Func<Stream>? reopen = null)
    {
        var header = JsonSerializer.Deserialize(Read(stream), ModelJson.Default.ModelHeader)
            ?? throw new InvalidDataException("Missing cooked model header.");
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        var images = header.Images.Select(name =>
        {
            var bytes = new byte[Count(reader)];
            var offset = stream.CanSeek ? stream.Position : -1;
            stream.ReadExactly(bytes);
            return new ImportedImage(name, bytes) { Reopen = reopen is null || offset < 0 ? null : () => Reopen(reopen, offset) };
        }).ToArray();
        return header.Model with
        {
            Images = images,
            Meshes = header.Meshes.Select(mesh =>
                new ImportedMesh(mesh.Name, mesh.Materials.Select((material, index) =>
                    ReadPrimitive(material, mesh.MorphCounts?[index] ?? 0, mesh.LightmapUvs?[index], mesh.Colors?[index] ?? false, mesh.MorphNames?[index],
                        mesh.Lods?[index] ?? [])
                        with { VariantMaterials = mesh.VariantMaterials?[index] ?? [] }).ToArray())).ToArray(),
        };

        static Stream Reopen(Func<Stream> open, long offset)
        {
            var file = open();
            file.Position = offset;
            return file;
        }

        ImportedPrimitive ReadPrimitive(int material, int morphCount, Vector2[]? lightmapUvs, bool colors, string[]? morphNames, LodHeader[] lods)
        {
            var mesh = new MeshData { LightmapUvs = lightmapUvs };
            var count = Count(reader);
            for (var i = 0; i < count; i++)
                mesh.Vertices.Add(new(new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                    new(reader.ReadSingle(), reader.ReadSingle()),
                    new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())));
            for (var i = 0; colors && i < count; i++)
                mesh.Vertices[i] = mesh.Vertices[i] with { Color = new Vector4(reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte()) / 255 };
            count = Count(reader);
            for (var i = 0; i < count; i++) mesh.Indices.Add(reader.ReadUInt32());
            count = Count(reader);
            for (var i = 0; i < count; i++)
                mesh.SkinWeights.Add(new(reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadUInt16(),
                    new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())));
            if (morphCount is < 0 or > 100_000) throw new InvalidDataException("Invalid morph target count.");
            var morphTargets = new ImportedMorphTarget[morphCount];
            for (var i = 0; i < morphTargets.Length; i++)
                morphTargets[i] = new(ReadDeltas(), ReadDeltas(), ReadDeltas()) { Name = i < morphNames?.Length ? morphNames[i] : "" };
            foreach (var lod in lods)
            {
                if (lod.Indices is < 0 or > 100_000_000 || lod.Indices % 3 != 0) throw new InvalidDataException("Invalid level of detail size.");
                var indices = new uint[lod.Indices];
                for (var i = 0; i < indices.Length; i++) indices[i] = reader.ReadUInt32();
                mesh.Lods.Add(new(indices, lod.Error, lod.ScreenSize));
            }
            return new(mesh, material) { MorphTargets = morphTargets };

            System.Numerics.Vector3[] ReadDeltas()
            {
                var deltas = Count(reader);
                if (deltas != 0 && deltas != mesh.Vertices.Count) throw new InvalidDataException("Invalid morph stream size.");
                var result = new System.Numerics.Vector3[deltas];
                for (var i = 0; i < result.Length; i++)
                    result[i] = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                return result;
            }
        }
    }

    /// <summary>The notes of a cooked model, without its geometry and images.</summary>
    public static IReadOnlyList<ModelNote> ReadNotes(Stream stream) =>
        JsonSerializer.Deserialize(Read(stream), ModelJson.Default.ModelHeader)?.Model.Notes ?? [];

    private sealed record MeshHeader(string Name, int[] Materials)
    {
        public int[]? MorphCounts { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[][]? MorphNames { get; init; }
        public bool[]? Colors { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int[][]? VariantMaterials { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Vector2[]?[]? LightmapUvs { get; init; }
        /// <summary>The levels of detail of each part, whose indices follow the part's other streams.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public LodHeader[][]? Lods { get; init; }
    }
    private sealed record LodHeader(int Indices, float Error, float ScreenSize);
    private sealed record ModelHeader(ImportedModel Model, MeshHeader[] Meshes, string[] Images);

    internal static void Write(Stream stream, JsonElement root)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        Element(root);
        void Element(JsonElement item)
        {
            switch (item.ValueKind)
            {
                case JsonValueKind.Null: writer.Write((byte)Tag.Null); break;
                case JsonValueKind.False: writer.Write((byte)Tag.False); break;
                case JsonValueKind.True: writer.Write((byte)Tag.True); break;
                case JsonValueKind.String: writer.Write((byte)Tag.Text); writer.Write(item.GetString()!); break;
                case JsonValueKind.Number when item.TryGetInt64(out var integer):
                    writer.Write((byte)Tag.Integer); writer.Write(integer); break;
                case JsonValueKind.Number when item.TryGetUInt64(out var unsigned):
                    writer.Write((byte)Tag.Unsigned); writer.Write(unsigned); break;
                case JsonValueKind.Number: writer.Write((byte)Tag.Number); writer.Write(item.GetDouble()); break;
                case JsonValueKind.Array:
                    writer.Write((byte)Tag.Array);
                    writer.Write(item.GetArrayLength());
                    foreach (var child in item.EnumerateArray()) Element(child);
                    break;
                case JsonValueKind.Object:
                    writer.Write((byte)Tag.Object);
                    writer.Write(item.EnumerateObject().Count());
                    foreach (var property in item.EnumerateObject())
                    {
                        writer.Write(property.Name);
                        Element(property.Value);
                    }
                    break;
                default: throw new InvalidDataException();
            }
        }
    }

    internal static byte[] Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != Magic) throw new InvalidDataException("Unknown cooked document version.");
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer);
        Element(0);
        writer.Flush();
        return buffer.ToArray();

        void Element(int depth)
        {
            if (depth > 64) throw new InvalidDataException("Cooked document is too deeply nested.");
            switch ((Tag)reader.ReadByte())
            {
                case Tag.Null: writer.WriteNullValue(); break;
                case Tag.False: writer.WriteBooleanValue(false); break;
                case Tag.True: writer.WriteBooleanValue(true); break;
                case Tag.Text: writer.WriteStringValue(reader.ReadString()); break;
                case Tag.Integer: writer.WriteNumberValue(reader.ReadInt64()); break;
                case Tag.Unsigned: writer.WriteNumberValue(reader.ReadUInt64()); break;
                case Tag.Number: writer.WriteNumberValue(reader.ReadDouble()); break;
                case Tag.Array:
                    writer.WriteStartArray();
                    for (int i = 0, count = Count(reader); i < count; i++) Element(depth + 1);
                    writer.WriteEndArray();
                    break;
                case Tag.Object:
                    writer.WriteStartObject();
                    for (int i = 0, count = Count(reader); i < count; i++)
                    {
                        writer.WritePropertyName(reader.ReadString());
                        Element(depth + 1);
                    }
                    writer.WriteEndObject();
                    break;
                default: throw new InvalidDataException("Invalid cooked document tag.");
            }
        }
    }

    private static int Count(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        return count is >= 0 and <= 100_000_000 ? count : throw new InvalidDataException("Invalid cooked collection size.");
    }
}
