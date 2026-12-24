using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StbImageSharp;
using Vultured.Editor;
using static Vultured.Tests.CompressedImageTests;

namespace Vultured.Tests;

/// <summary>
/// Models with compressed geometry and textures, against the same model without compression.
/// <c>tools/gen-compressed-models.py</c> writes the files with the reference encoders.
/// </summary>
public sealed class CompressedModelTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured compressed ");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public CompressedModelTests()
    {
        _project = new(Path.Combine(_root.FullName, "Game"));
        _project.Initialize("Game", demo: false);
        _assets = new(_project.Assets);
        _assets.NewFolder("", "Models");
    }

    public void Dispose() => _root.Delete(recursive: true);

    private async Task<JsonElement> Call(string operation, object arguments)
    {
        var json = JsonSerializer.SerializeToElement(arguments, Workspace.Json);
        return JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(operation, json, CancellationToken.None), Workspace.Json);
    }

    /// <summary>A .glb with changes to its document and its buffer.</summary>
    private string Write(string source, string name, Action<JsonObject, byte[]> edit)
    {
        var file = File.ReadAllBytes(Fixture(source));
        var length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
        var document = JsonNode.Parse(file.AsSpan(20, length))!.AsObject();
        var binary = file[(20 + length + 8)..];
        edit(document, binary);
        var text = Encoding.UTF8.GetBytes(document.ToJsonString());
        Array.Resize(ref text, text.Length + 3 & ~3);
        for (var i = text.Length - 1; text[i] == 0; i--) text[i] = (byte)' ';
        using var stream = File.Create(Path.Combine(_root.FullName, name));
        using var writer = new BinaryWriter(stream);
        writer.Write("glTF"u8);
        writer.Write(2);
        writer.Write(28 + text.Length + binary.Length);
        writer.Write(text.Length);
        writer.Write("JSON"u8);
        writer.Write(text);
        writer.Write(binary.Length);
        writer.Write("BIN\0"u8);
        writer.Write(binary);
        return stream.Name;
    }

    private static (Vertex[] Vertices, int[] Indices, ImportedPrimitive Part) Ring(string path)
    {
        var model = GltfImporter.Import(path);
        var node = model.Nodes.First(node => node.Name == "Ring");
        var part = Assert.Single(model.Meshes[node.Mesh].Primitives);
        var vertices = part.Data.Vertices.ToArray();
        // Quantized positions get their size from the bind matrices.
        var bind = model.Skins[node.Skin].InverseBindMatrices[0];
        foreach (ref var vertex in vertices.AsSpan()) vertex = vertex with { Position = Vector3.Transform(vertex.Position, bind) };
        return (vertices, [.. part.Data.Indices.Select(index => (int)index)], part);
    }

    [Theory]
    [InlineData("draco.glb", "Draco geometry")]
    [InlineData("draco-sequential.glb", "Draco geometry")]
    [InlineData("quantized.glb", "quantized attributes")]
    [InlineData("meshopt.glb", "meshopt geometry", "quantized attributes")]
    [InlineData("meshopt-khr.glb", "meshopt geometry", "quantized attributes")]
    public void Compressed_geometry_is_the_plain_geometry(string file, params string[] compression)
    {
        var (expected, expectedIndices, plain) = Ring(Fixture("plain.gltf"));

        var (vertices, indices, part) = Ring(Fixture(file));

        // Encoders order the vertices and triangles anew, so each vertex looks for the one it was.
        var original = vertices.Select(vertex => Enumerable.Range(0, expected.Length).MinBy(i =>
            Vector3.DistanceSquared(expected[i].Position, vertex.Position) + Vector2.DistanceSquared(expected[i].TexCoord, vertex.TexCoord))).ToArray();
        for (var i = 0; i < vertices.Length; i++)
        {
            var (vertex, source) = (vertices[i], expected[original[i]]);
            Assert.True(Vector3.Distance(source.Position, vertex.Position) < 5e-4f, $"position {i}: {vertex.Position} for {source.Position}");
            Assert.True(Vector3.Distance(source.Normal, vertex.Normal) < 0.02f, $"normal {i}: {vertex.Normal} for {source.Normal}");
            Assert.True(Vector2.Distance(source.TexCoord, vertex.TexCoord) < 1e-3f, $"UV {i}: {vertex.TexCoord} for {source.TexCoord}");
            Assert.True(Vector4.Distance(source.Color, vertex.Color) < 0.02f, $"color {i}: {vertex.Color} for {source.Color}");
        }
        Assert.Equal(Triangles(expectedIndices, index => index), Triangles(indices, index => original[index]));
        Assert.Equal(plain.Data.SkinWeights.Count, expected.Length);
        for (var i = 0; i < vertices.Length; i++)
        {
            var (skin, source) = (part.Data.SkinWeights[i], plain.Data.SkinWeights[original[i]]);
            Assert.Equal((source.J0, source.J1, source.J2, source.J3), (skin.J0, skin.J1, skin.J2, skin.J3));
            Assert.True(Vector4.Distance(source.Weights, skin.Weights) < 2e-3f, $"weights {i}: {skin.Weights} for {source.Weights}");
        }
        Assert.Equal(compression, ModelReport.Read(Fixture(file)).Compression);

        // Each triangle from its lowest vertex on, so that the winding counts and the first corner does not.
        static (int, int, int)[] Triangles(int[] indices, Func<int, int> vertex) =>
            [.. indices.Select(vertex).Chunk(3).Select(t => t[0] < t[1] && t[0] < t[2] ? (t[0], t[1], t[2]) : t[1] < t[2] ? (t[1], t[2], t[0]) : (t[2], t[0], t[1])).Order()];
    }

    [Fact]
    public void Primitives_that_share_a_compressed_mesh_import_both()
    {
        var path = Write("draco.glb", "shared.glb", (document, _) =>
        {
            var primitives = document["meshes"]![0]!["primitives"]!.AsArray();
            primitives.Add(primitives[0]!.DeepClone());
        });

        var mesh = GltfImporter.Import(path).Meshes[0];

        Assert.Equal(2, mesh.Primitives.Count);
        Assert.Equal(mesh.Primitives[0].Data.Vertices, mesh.Primitives[1].Data.Vertices);
        Assert.Equal(mesh.Primitives[0].Data.Indices, mesh.Primitives[1].Data.Indices);
    }

    [Theory]
    [InlineData("webp.glb", 8, "WebP lossless textures", "WebP textures")]
    [InlineData("ktx2.glb", 4, "KTX2 ETC1S textures", "KTX2 UASTC textures")]
    public void Compressed_textures_show_the_picture(string file, int tolerance, params string[] compression)
    {
        var expected = ImageResult.FromMemory(File.ReadAllBytes(Fixture("picture.png")), ColorComponents.RedGreenBlueAlpha);

        var model = GltfImporter.Import(Fixture(file));

        Assert.Equal(2, model.Images.Count);
        Assert.Equal([0, 1], model.Materials.Select(material => material.BaseColorImage));
        foreach (var image in model.Images)
        {
            using var stream = new MemoryStream(image.Content);
            var actual = CookedTexture.ReadImage(stream);
            Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
            // Lossy WebP blurs the edges of the flat squares, so only their middle counts.
            for (var y = 3; y < 32; y += 8)
                for (var x = 3; x < 32; x += 8)
                    for (var at = (y * 32 + x) * 4; at < (y * 32 + x) * 4 + 4; at++)
                        Assert.True(Math.Abs(expected.Data[at] - actual.Data[at]) <= (image.Name is "Lossy" or "ETC1S" ? tolerance : 0), $"{image.Name} at {x}, {y}: {actual.Data[at]} for {expected.Data[at]}");
        }
        var report = ModelReport.Read(Fixture(file));
        Assert.Equal(compression, report.Compression);
        Assert.All(report.Textures, texture => Assert.Equal((32, 32), (texture.Width, texture.Height)));
        Assert.DoesNotContain(report.Notes, note => note.Kind == ModelNoteKind.Warning);
    }

    [Fact]
    public async Task The_editor_tools_name_the_compression_and_import_the_model()
    {
        var report = await Call("asset_model_report", new { source = Fixture("draco.glb") });
        Assert.Equal(["Draco geometry"], report.GetProperty("compression").EnumerateArray().Select(item => item.GetString()!));

        foreach (var file in (string[])["draco.glb", "meshopt.glb", "webp.glb", "ktx2.glb"])
            await Call("asset_import_file", new { source = Fixture(file), folder = "Models" });

        Assert.Equal(912, _assets.Read("Models/draco.glb").Meshes[0].Primitives[0].Data.Indices.Count);
        Assert.Equal(912, _assets.Read("Models/meshopt.glb").Meshes[0].Primitives[0].Data.Indices.Count);
        foreach (var file in (string[])["Models/webp.glb", "Models/ktx2.glb"])
            // What the game and the web player load is a cooked texture like any other.
            Assert.All(_assets.Read(file).Images, image => Assert.True(CookedTexture.IsKtx2(image.Content) && !BasisTexture.Is(image.Content)));
        Assert.DoesNotContain((await Call("problems_list", new { })).GetProperty("problems").EnumerateArray(), problem => problem.TryGetProperty("asset", out _));
    }

    [Fact]
    public async Task Damaged_data_and_unknown_compression_are_problems_that_name_the_cause()
    {
        var damaged = Write("draco.glb", "damaged.glb", (document, binary) =>
        {
            var view = document["bufferViews"]![(int)document["meshes"]![0]!["primitives"]![0]!["extensions"]!["KHR_draco_mesh_compression"]!["bufferView"]!]!;
            binary.AsSpan((int)view["byteOffset"]! + 40, 200).Fill(0xFF);
        });
        // The extension is only used, not required, and holds all of the geometry.
        var unknown = Write("draco.glb", "unknown.glb", (document, _) =>
        {
            document.Remove("extensionsRequired");
            document["extensionsUsed"] = new JsonArray("EXT_new_compression");
            document["meshes"]![0]!["primitives"]![0]!["extensions"] = new JsonObject { ["EXT_new_compression"] = new JsonObject() };
        });
        Assert.Contains("'Ring'", Assert.Throws<InvalidDataException>(() => GltfImporter.Import(damaged)).Message);
        Assert.Contains("EXT_new_compression", Assert.Throws<NotSupportedException>(() => GltfImporter.Import(unknown)).Message);

        // Files that a teammate put in the folder, past the import dialog.
        foreach (var path in (string[])[damaged, unknown]) File.Copy(path, Path.Combine(_project.Assets, "Models", Path.GetFileName(path)));
        var problems = (await Call("problems_list", new { })).GetProperty("problems").EnumerateArray().Select(problem => problem.GetProperty("message").GetString()!).ToArray();

        Assert.Contains(problems, message => message.Contains("'Ring' cannot be decoded"));
        Assert.Contains(problems, message => message.Contains("EXT_new_compression"));
    }

    [Theory]
    [InlineData("draco.glb")]
    [InlineData("draco-sequential.glb")]
    [InlineData("meshopt.glb")]
    [InlineData("meshopt-khr.glb")]
    [InlineData("webp.glb")]
    [InlineData("ktx2.glb")]
    public void Damaged_files_fail_with_a_message_or_import(string file)
    {
        var random = new Random(1);
        for (var round = 0; round < 60; round++)
        {
            var path = Write(file, "damaged.glb", (_, binary) =>
            {
                for (var i = 0; i < 4; i++) binary[random.Next(binary.Length)] = (byte)random.Next(256);
            });
            try
            {
                foreach (var image in GltfImporter.Import(path).Images)
                {
                    using var stream = new MemoryStream(image.Content);
                    CookedTexture.ReadImage(stream);
                }
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or InvalidOperationException || error.GetType().Namespace == "SharpGLTF.Validation") { }
        }
    }
}
