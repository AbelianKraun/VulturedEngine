using System.Numerics;

namespace Vultured.Tests;

public class GltfImporterTests
{
    internal static string PyramidPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "Sandbox", "Assets", "pyramid.gltf");
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("samples/Sandbox/Assets/pyramid.gltf not found above the test binaries.");
    }

    private static readonly Lazy<ImportedModel> Pyramid = new(() => GltfImporter.Import(PyramidPath()));

    [Fact]
    public void Pyramid_hierarchy_has_a_scaled_rotated_child()
    {
        var model = Pyramid.Value;

        Assert.Equal("pyramid", model.Name);
        Assert.Equal([0], model.Roots);
        Assert.Equal(2, model.Nodes.Count);

        var body = model.Nodes[0];
        Assert.Equal("Pyramid", body.Name);
        Assert.Equal(-1, body.Parent);
        Assert.Equal([1], body.Children);

        var tip = model.Nodes[1];
        Assert.Equal("Tip", tip.Name);
        Assert.Equal(0, tip.Parent);
        Assert.Equal(new Vector3(0, 1.15f, 0), tip.Translation);
        Assert.Equal(new Vector3(0.35f), tip.Scale);
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4), tip.Rotation)) > 0.9999f);
    }

    [Fact]
    public void Pyramid_meshes_have_eighteen_vertices_and_normals()
    {
        var model = Pyramid.Value;

        Assert.Equal(2, model.Meshes.Count);
        foreach (var mesh in model.Meshes)
        {
            var primitive = Assert.Single(mesh.Primitives);
            Assert.Equal(18, primitive.Data.Vertices.Count);
            Assert.Equal(18, primitive.Data.Indices.Count);
            // The second mesh ships without normals; the importer generates them.
            Assert.All(primitive.Data.Vertices, v => Assert.True(MathF.Abs(v.Normal.Length() - 1) < 1e-3f));
        }
        Assert.Equal(0, model.Meshes[0].Primitives[0].Material);
        Assert.Equal(1, model.Meshes[1].Primitives[0].Material);
    }

    [Fact]
    public void Pyramid_materials_carry_factors_and_texture_references()
    {
        var model = Pyramid.Value;

        var checker = model.Materials[0];
        Assert.Equal("Checker", checker.Name);
        Assert.Equal(Vector4.One, checker.BaseColor);
        Assert.Equal(0, checker.BaseColorImage);
        Assert.Equal(-1, checker.NormalImage);

        var gold = model.Materials[1];
        Assert.Equal("Gold", gold.Name);
        Assert.Equal(new Vector4(1f, 0.75f, 0.2f, 1f), gold.BaseColor);
        Assert.Equal(-1, gold.BaseColorImage);
        Assert.Equal(AlphaMode.Opaque, gold.AlphaMode);
    }

    [Fact]
    public void Advanced_extensions_import_factors_and_map_references()
    {
        var gltf = SharpGLTF.Schema2.ModelRoot.Load(PyramidPath());
        var material = gltf.CreateMaterial("Layered");
        material.InitializePBRMetallicRoughness("ClearCoat", "Sheen", "Anisotropy", "Transmission", "Volume", "Iridescence");
        var texture = gltf.LogicalTextures[0];
        material.FindChannel("ClearCoat")!.Value.SetFactor("ClearCoatFactor", 0.8f);
        material.FindChannel("ClearCoatRoughness")!.Value.SetFactor("RoughnessFactor", 0.22f);
        material.FindChannel("ClearCoatNormal")!.Value.SetFactor("NormalScale", 0.6f);
        var sheen = material.FindChannel("SheenColor")!.Value;
        sheen.Color = new Vector4(0.9f, 0.25f, 0.4f, 1);
        material.FindChannel("SheenRoughness")!.Value.SetFactor("RoughnessFactor", 0.4f);
        material.FindChannel("Anisotropy")!.Value.SetFactor("AnisotropyStrength", 0.68f);
        material.FindChannel("Anisotropy")!.Value.SetFactor("AnisotropyRotation", 1.2f);
        material.FindChannel("Transmission")!.Value.SetFactor("TransmissionFactor", 0.9f);
        material.FindChannel("VolumeThickness")!.Value.SetFactor("ThicknessFactor", 0.42f);
        var attenuation = material.FindChannel("VolumeAttenuation")!.Value;
        attenuation.Color = new Vector4(0.5f, 0.9f, 0.3f, 1);
        material.FindChannel("VolumeAttenuation")!.Value.SetFactor("AttenuationDistance", 2f);
        material.FindChannel("Iridescence")!.Value.SetFactor("IridescenceFactor", 0.5f);
        material.FindChannel("Iridescence")!.Value.SetFactor("IndexOfRefraction", 1.36f);
        material.FindChannel("IridescenceThickness")!.Value.SetFactor("Minimum", 130);
        material.FindChannel("IridescenceThickness")!.Value.SetFactor("Maximum", 260);
        material.IndexOfRefraction = 1.65f;
        foreach (var channel in material.Channels.Where(c => c.Key is "ClearCoat" or "ClearCoatRoughness"
                     or "ClearCoatNormal" or "SheenColor" or "SheenRoughness" or "Anisotropy"
                     or "Transmission" or "VolumeThickness" or "Iridescence" or "IridescenceThickness"))
            channel.SetTexture(0, texture);

        var imported = GltfImporter.Import(gltf, "layers").Materials[^1];
        Assert.Equal(new MaterialLayers
        {
            ClearCoat = 0.8f, ClearCoatRoughness = 0.22f, ClearCoatNormalStrength = 0.6f,
            SheenColor = new Vector3(0.9f, 0.25f, 0.4f), SheenRoughness = 0.4f,
            Anisotropy = 0.68f, AnisotropyRotation = 1.2f,
            Transmission = 0.9f, Thickness = 0.42f, IndexOfRefraction = 1.65f,
            AttenuationColor = new Vector3(0.5f, 0.9f, 0.3f), AttenuationDistance = 2, ObjectSpaceThickness = true,
            Iridescence = 0.5f, IridescenceIndexOfRefraction = 1.36f,
            IridescenceThicknessMinimum = 130, IridescenceThicknessMaximum = 260,
        }, imported.Layers);
        Assert.Equal(new ImportedLayerMaps(0, 0, 0, 0, 0, 0, 0, 0, 0, 0), imported.LayerMaps);
        Assert.False(Pyramid.Value.Materials[0].Layers.HasLightingLayers);
    }

    [Fact]
    public void Pyramid_image_bytes_are_a_png()
    {
        var image = Assert.Single(Pyramid.Value.Images);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], image.Content[..4]);
    }

    [Fact]
    public void Pyramid_has_no_skins_or_animations()
    {
        Assert.Empty(Pyramid.Value.Skins);
        Assert.Empty(Pyramid.Value.Animations);
    }
}
