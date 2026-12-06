using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Silk.NET.Vulkan;

namespace Vultured.Tests;

public sealed class NativeAssetTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("vultured-native-assets-");
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", name);

    private ProjectAssets CreateProject()
    {
        var assets = _project.CreateSubdirectory("Assets");
        return new ProjectAssets(assets.FullName);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("tga")]
    [InlineData("bmp")]
    public void RasterImportPreservesMipsAndColorSpace(string extension)
    {
        var texture = Assert.IsType<TextureAsset>(RoundTrip(AssetImporterRegistry.CreateDefault().Import(Fixture("swatch." + extension))));
        Assert.Equal((32, 32, 6, Format.BC7SrgbBlock, true), texture.Describe());
        using var stream = texture.Open();
        var texels = CookedTexture.ReadData(stream).DecodeBase().Data;
        Assert.NotEqual(texels[..4], texels[32..36]);
    }

    [Fact]
    public void HdrAndWavePreserveDynamicRangeAndSamples()
    {
        var registry = AssetImporterRegistry.CreateDefault();
        var hdr = Assert.IsType<HdrTextureAsset>(RoundTrip(registry.Import(Fixture("radiance.hdr"))));
        Assert.Equal((2, 1), (hdr.Width, hdr.Height));
        Assert.Equal(2, hdr.LinearRgba[0]);
        Assert.Equal(1, hdr.LinearRgba[1]);
        var audio = Assert.IsType<AudioAsset>(RoundTrip(registry.Import(Fixture("pulse.wav"))));
        Assert.Equal((1, 8000, 4), (audio.Pcm.Channels, audio.Pcm.SampleRate, audio.Pcm.Frames));
        Assert.Equal(new short[] { 0, 2000, -2000, 0 }, audio.Pcm.Samples);
    }

    [Fact]
    public void GltfAndObjRoundTripWithTheSameBoundsAndTrianglePositions()
    {
        var registry = AssetImporterRegistry.CreateDefault();
        var gltf = Assert.IsType<ModelAsset>(RoundTrip(registry.Import(Fixture("pyramid.gltf")))).Model;
        var obj = Assert.IsType<ModelAsset>(RoundTrip(registry.Import(Fixture("pyramid.obj")))).Model;
        var expected = Assert.Single(Assert.Single(gltf.Meshes).Primitives);
        var actual = Assert.Single(Assert.Single(obj.Meshes).Primitives);
        Assert.Equal(expected.Bounds, actual.Bounds);
        Assert.Equal(expected.Data.Vertices.Select(v => v.Position), actual.Data.Vertices.Select(v => v.Position));
        Assert.Equal(expected.Data.Vertices.Select(v => v.TexCoord), actual.Data.Vertices.Select(v => v.TexCoord));
        Assert.Equal(0, actual.Material);
        Assert.Equal(0, Assert.Single(obj.Materials).BaseColorImage);
        Assert.True(CookedTexture.IsKtx2(Assert.Single(obj.Images).Content));
    }

    [Fact]
    public void GlbImportAndNativeFormatPreserveSkinClipsAndMorphStreams()
    {
        var file = Path.Combine(_project.FullName, "ribbon.glb");
        File.WriteAllBytes(file, SkinnedGltfFixture.Glb(includeMorph: true));
        var source = Assert.IsType<ModelAsset>(AssetImporterRegistry.CreateDefault().Import(file)).Model;
        var result = Assert.IsType<ModelAsset>(RoundTrip(new ModelAsset(source))).Model;
        Assert.All(Assert.Single(result.Meshes[0].Primitives[0].MorphTargets).Positions,
            delta => Assert.Equal(new Vector3(0.1f, 0, 0), delta));
        Assert.Equal(0.25f, Assert.Single(result.Nodes.Single(node => node.Name == "Ribbon").MorphWeights));
        var morph = Assert.IsType<MorphWeightChannel>(result.Animations[0].Channels.Single(channel => channel.Path == AnimationPath.MorphWeights));
        Assert.Equal(new[] { 0.25f, 1f }, morph.Values.Select(weights => Assert.Single(weights)));
        Assert.Equal(source.Meshes[0].Primitives[0].Data.SkinWeights, result.Meshes[0].Primitives[0].Data.SkinWeights);
        Assert.Equal(source.Skins[0].Joints, result.Skins[0].Joints);
        Assert.Equal(source.Skins[0].InverseBindMatrices, result.Skins[0].InverseBindMatrices);
    }

    [Fact]
    public void ObjTriangulatesConcaveFacesWithNegativeIndicesAndOriginalWinding()
    {
        var file = Path.Combine(_project.FullName, "concave.obj");
        File.WriteAllText(file, """
            # clockwise when seen from +Z
            v 0 0 0
            v 0 2 0
            v 1 1 0
            v 2 2 0
            v 2 0 0
            f -5 -4 -3 -2 -1
            """);
        var mesh = ObjImporter.Read(file).Meshes[0].Primitives[0].Data;
        Assert.Equal(9, mesh.Indices.Count);
        var area = 0f;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[(int)mesh.Indices[i]].Position;
            var b = mesh.Vertices[(int)mesh.Indices[i + 1]].Position;
            var c = mesh.Vertices[(int)mesh.Indices[i + 2]].Position;
            var winding = Vector3.Cross(b - a, c - a).Z;
            Assert.True(winding < 0);
            area -= winding * 0.5f;
        }
        Assert.Equal(3, area, 5);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(-Vector3.UnitZ, vertex.Normal));
    }

    [Theory]
    [InlineData("1 0 3")]
    [InlineData("1 2 -4")]
    [InlineData("1/1 2 3")]
    [InlineData("1 2")]
    public void ObjRejectsInvalidFaces(string corners)
    {
        var file = Path.Combine(_project.FullName, "bad.obj");
        File.WriteAllText(file, $"v 0 0 0\nv 1 0 0\nv 0 1 0\nf {corners}\n");
        Assert.Throws<InvalidDataException>(() => ObjImporter.Read(file));
    }

    [Fact]
    public void MigrationMoveAndSettingsKeepGuidAndInvalidateCache()
    {
        var assets = CreateProject();
        const string key = "test.png";
        File.Copy(Fixture("swatch.png"), assets.TextureFile(key));
        File.WriteAllText(assets.TextureFile(key + ProjectAssets.ImportExtension), """{ "srgb": false }""");
        var original = assets.Metadata(key);
        Assert.False(original.Settings.Srgb);
        var first = assets.Cook(key);
        Assert.Equal(first, assets.Cook(key));
        assets.SetImportSettings(key, original.Settings with { Srgb = true, Lossless = true });
        var second = assets.Cook(key);
        Assert.NotEqual(first, second);
        assets.NewFolder("", "Moved");
        const string moved = "Moved/renamed.png";
        assets.MoveAsset(key, moved);
        Assert.Equal(original.Guid, assets.Metadata(moved).Guid);
        Assert.Equal(second, assets.Cook(moved));
        var loaded = Assert.IsType<TextureAsset>(assets.LoadImported(original.Guid));
        Assert.Equal(Format.R8G8B8A8Srgb, loaded.Describe().Format);
        Assert.Equal(loaded.Ktx2, Assert.IsType<TextureAsset>(assets.LoadImported(moved)).Ktx2);
    }

    [Fact]
    public void ObjCacheIncludesMtlAndTextureDependencies()
    {
        var assets = CreateProject();
        var key = assets.Import(Fixture("pyramid.obj"), null);
        var first = assets.Cook(key);
        Assert.Equal(first, assets.Cook(key));
        var mtl = assets.TextureFile("pyramid.mtl");
        File.WriteAllText(mtl, File.ReadAllText(mtl).Replace("Kd 1 1 1", "Kd 0.2 0.3 0.4"));
        var changed = assets.Cook(key);
        Assert.NotEqual(first, changed);
        File.Copy(Fixture("swatch.png"), assets.TextureFile("checker.png"), overwrite: true);
        Assert.NotEqual(changed, assets.Cook(key));
        Assert.Equal(new Vector4(0.2f, 0.3f, 0.4f, 1), Assert.IsType<ModelAsset>(assets.LoadImported(key)).Model.Materials[0].BaseColor);
    }

    [Fact]
    public void PackLoadsEveryNativeKindWithoutSourceFiles()
    {
        var assets = CreateProject();
        var keys = new[]
        {
            assets.Import(Fixture("pyramid.obj"), null), assets.ImportImage(Fixture("swatch.jpg"), null),
            assets.ImportImage(Fixture("radiance.hdr"), null), assets.ImportAudio(Fixture("pulse.wav"), null),
            "surface.material.json",
        };
        assets.WriteMaterial(keys[^1], new SurfaceSettings { BaseColor = new(0.1f, 0.2f, 0.3f, 1) }, overwrite: false);
        var entries = keys.ToDictionary(key => ProjectAssets.NativeEntry(key), key => assets.Cook(key));
        var index = assets.AssetIndex(keys);
        var indexFile = Path.Combine(_project.FullName, ProjectAssets.NativeIndexEntry);
        File.WriteAllText(indexFile, JsonSerializer.Serialize(index));
        entries.Add(ProjectAssets.NativeIndexEntry, indexFile);
        var packFile = Path.Combine(_project.FullName, "assets.pack");
        AssetPack.Write(packFile, entries, default);
        using var pack = new AssetPack(packFile);
        var packaged = new ProjectAssets(_project.CreateSubdirectory("Player").FullName, pack);
        Assert.Empty(packaged.ListFiles());
        Assert.IsType<ModelAsset>(packaged.LoadImported(index.Single(entry => entry.Value == keys[0]).Key));
        using var texture = packaged.OpenTexture(keys[1], true)!;
        Assert.Equal(6, CookedTexture.ReadData(texture).Levels.Length);
        Assert.Equal(2, packaged.ReadHdr(keys[2]).Width);
        Assert.Equal(4, packaged.ReadAudio(keys[3]).Frames);
        Assert.Equal(0.3f, packaged.ReadMaterial(keys[4]).BaseColor.Z);
    }

    private static NativeAsset RoundTrip(NativeAsset asset)
    {
        using var stream = new MemoryStream();
        NativeAssetFile.Write(stream, asset);
        stream.Position = 0;
        return NativeAssetFile.Read(stream);
    }

    public void Dispose() => _project.Delete(recursive: true);
}
