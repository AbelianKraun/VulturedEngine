using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class TextureMappingTests
{
    private static Vector2 Apply(Vector4 rows, Vector2 offset, Vector2 uv) =>
        new Vector2(rows.X * uv.X + rows.Y * uv.Y, rows.Z * uv.X + rows.W * uv.Y) + offset;

    private static void Near(Vector2 expected, Vector2 actual) =>
        Assert.True(Vector2.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");

    [Fact]
    public void A_quarter_turn_is_counter_clockwise_after_the_tiling_and_before_the_offset()
    {
        var uv = new UvTransform { Tiling = new(2, 3), Offset = new(0.1f, 0.2f), Rotation = MathF.PI / 2 };
        // V grows down the image, so counter-clockwise takes +U to -V.
        Near(new(0.1f, 0.2f - 2), Vector2.Transform(Vector2.UnitX, uv.ToMatrix()));
        Near(new(0.1f + 3, 0.2f), Vector2.Transform(Vector2.UnitY, uv.ToMatrix()));
        Assert.Equal(Matrix3x2.Identity, UvTransform.Identity.ToMatrix(12));
    }

    [Fact]
    public void Scroll_adds_to_the_offset_and_stays_exact_after_a_long_session()
    {
        var uv = new UvTransform { Offset = new(0.25f, 0), Scroll = new(0.5f, -0.25f) };
        Near(new(0.75f, -0.25f), Vector2.Transform(Vector2.Zero, uv.ToMatrix(1)));
        const double day = 86400;
        Near(new(0.75f, -0.25f), Vector2.Transform(Vector2.Zero, uv.ToMatrix(day + 1)));
        // An offset without scroll keeps its value, which a clamped texture needs.
        Assert.Equal(5, new UvTransform { Offset = new(5, 0) }.ToMatrix(day).M31);
    }

    [Fact]
    public void The_normal_maps_own_transform_applies_to_the_mesh_uv()
    {
        var shared = new UvTransform { Tiling = new(3, 2), Offset = new(0.3f, 0.1f), Rotation = 0.7f, Scroll = new(0.2f, 0) };
        var own = new UvTransform { Tiling = new(8, 8), Offset = new(0.5f, 0), Rotation = -0.4f };
        var packed = TextureMapping.Pack(shared, own, TextureProjection.Uv, 1, 4, 2.5);
        var uv = new Vector2(0.37f, 0.81f);
        var sampled = Apply(packed.Uv, new(packed.Offset.X, packed.Offset.Y), uv);
        Near(Vector2.Transform(uv, shared.ToMatrix(2.5)), sampled);
        Near(Vector2.Transform(uv, own.ToMatrix(2.5)), Apply(packed.NormalUv, new(packed.Offset.Z, packed.Offset.W), sampled));
        // Without one, or with a shared transform that cannot be undone, the normal map follows the other maps.
        Assert.Equal(new Vector4(1, 0, 0, 1), TextureMapping.Pack(shared, null, TextureProjection.Uv, 1, 4, 0).NormalUv);
        Assert.Equal(new Vector4(1, 0, 0, 1),
            TextureMapping.Pack(new UvTransform { Tiling = Vector2.Zero }, own, TextureProjection.Uv, 1, 4, 0).NormalUv);
    }

    [Fact]
    public void Triplanar_settings_are_packed_within_their_limits()
    {
        Assert.Equal(TextureMapping.Identity, TextureMapping.Pack(UvTransform.Identity, null, TextureProjection.Uv, 2, 4, 9));
        Assert.Equal(new Vector4(2, 0.5f, 6, 0),
            TextureMapping.Pack(UvTransform.Identity, null, TextureProjection.TriplanarObject, 2, 6, 0).Triplanar);
        var broken = TextureMapping.Pack(new UvTransform { Rotation = float.NaN }, null, TextureProjection.TriplanarWorld, 0, 900, 0);
        Assert.Equal((1f, TextureMapping.MaxSharpness), (broken.Triplanar.X, broken.Triplanar.Z));
        Assert.Equal(1000, broken.Triplanar.Y, 1);
        Assert.Equal(new Vector4(1, 0, 0, 1), broken.Uv);
    }

    [Fact]
    public void A_behaviour_changes_the_mapping_a_material_draws_with()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Rock", null, new Material(null!, null, Vector4.One, default)));
        using var scripts = new ScriptSession(scene, null!, null!, null);
        var script = scripts.Add(node, new MapRock());
        var material = node.MeshRenderer!.Material!;

        var started = Renderer.Mapping(material, 0);
        Assert.Equal(new Vector4(4, 0, 0, 2), started.Uv);
        Assert.Equal(0, started.Triplanar.X);

        scripts.Update(new Time());
        var updated = Renderer.Mapping(material, 1);
        Assert.Equal(new Vector4(1, 2, 8, 0), updated.Triplanar);
        Assert.Equal(0.25f, updated.Offset.X);
        Assert.Equal(new Vector4(2, 0, 0, 4), updated.NormalUv);

        Assert.True(scripts.Remove(script));
        Assert.Equal(TextureMapping.Identity, Renderer.Mapping(material, 1));
    }

    private sealed class MapRock : Behaviour
    {
        public override void Start() => Node.MeshRenderer!.Material!.Uv = new() { Tiling = new(4, 2) };

        public override void Update(Time time)
        {
            var material = Node.MeshRenderer!.Material!;
            material.Uv = material.Uv with { Scroll = new(0.25f, 0) };
            material.NormalUv = new UvTransform { Tiling = new(8, 8) };
            material.Projection = TextureProjection.TriplanarWorld;
            material.TriplanarScale = 0.5f;
            material.TriplanarSharpness = 8;
        }

        public override void Stop()
        {
            var material = Node.MeshRenderer!.Material!;
            (material.Uv, material.NormalUv, material.Projection) = (UvTransform.Identity, null, TextureProjection.Uv);
        }
    }

    [Fact]
    public void A_painted_surface_reads_its_paint_where_the_strokes_landed()
    {
        var painted = (Mapped with { Projection = TextureProjection.TriplanarWorld }).AtMeshUvs();
        var packed = ShadingConstants.Mapping(painted, 3);
        Assert.Equal((new Vector4(1, 0, 0, 1), Vector4.Zero), (packed.Uv, packed.Triplanar));
        Assert.Equal(Vector2.Zero, new Vector2(packed.Offset.X, packed.Offset.Y));
        Assert.Equal((Mapped.NormalUvTiling, Mapped.Roughness), (painted.NormalUvTiling, painted.Roughness));
    }

    private static readonly SurfaceSettings Mapped = new()
    {
        Projection = TextureProjection.TriplanarObject, TriplanarScale = 2.5f, TriplanarSharpness = 12,
        UvTiling = new(3, 2), UvOffset = new(0.1f, 0.2f), UvRotation = 0.5f, UvScroll = new(0, 0.3f),
        SeparateNormalUv = true, NormalUvTiling = new(9, 9), NormalUvOffset = new(0.4f, 0), NormalUvRotation = 1, NormalUvScroll = new(1, 0),
    };
    private static readonly string[] Fields =
        [.. typeof(SurfaceSettings).GetProperties().Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
            .Where(name => name.StartsWith("uv", StringComparison.Ordinal) || name.StartsWith("normalUv", StringComparison.Ordinal)
                || name.StartsWith("triplanar", StringComparison.Ordinal) || name is "projection" or "separateNormalUv")];

    [Fact]
    public void Scenes_keep_the_mapping_and_older_scenes_draw_as_before()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Mapped") { Components = new NodeComponents { Surface = Mapped } });
        scene.Root.Add(new Node("Older") { Components = new NodeComponents { Surface = new() } });
        var document = JsonNode.Parse(SceneSerializer.Save(scene))!;
        var older = document["root"]!["children"]![1]!["components"]!["surface"]!.AsObject();
        Assert.Equal(12, Fields.Length);
        foreach (var name in Fields) Assert.True(older.Remove(name), name);
        var copy = SceneSerializer.Load(document.ToJsonString(), _ => null, _ => null);
        Assert.Equal(Mapped, copy.Root.Children[0].Components!.Surface);
        Assert.Equal(TextureMapping.Identity, ShadingConstants.Mapping(copy.Root.Children[1].Components!.Surface!, 3));
    }

    [Fact]
    public void Cooked_materials_keep_the_mapping_and_older_ones_draw_as_before()
    {
        using var cooked = new MemoryStream();
        NativeAssetFile.Write(cooked, new MaterialAsset(Mapped));
        cooked.Position = 0;
        Assert.Equal(Mapped, ((MaterialAsset)NativeAssetFile.Read(cooked)).Surface);

        const int header = 9; // Magic, version and kind, then the settings as JSON.
        var settings = JsonNode.Parse(cooked.ToArray().AsSpan(header))!.AsObject();
        foreach (var name in Fields) Assert.True(settings.Remove(char.ToUpperInvariant(name[0]) + name[1..]), name);
        using var older = new MemoryStream();
        older.Write(cooked.ToArray().AsSpan(0, header));
        older.Write(JsonSerializer.SerializeToUtf8Bytes(settings));
        older.Position = 0;
        var surface = ((MaterialAsset)NativeAssetFile.Read(older)).Surface;
        Assert.Equal(TextureMapping.Identity, ShadingConstants.Mapping(surface, 3));
    }

    [Fact]
    public void Triplanar_surfaces_take_no_height_relief_in_the_browser_either()
    {
        var surface = new SurfaceSettings { DisplacementMode = DisplacementMode.Parallax };
        Assert.Equal(1, ShadingConstants.Relief(surface, hasHeightMap: true).W);
        Assert.Equal(default, ShadingConstants.Relief(surface with { Projection = TextureProjection.TriplanarWorld }, hasHeightMap: true));
    }

    [Fact]
    public void Gltf_texture_transforms_are_read_into_the_material()
    {
        var gltf = SharpGLTF.Schema2.ModelRoot.Load(GltfImporterTests.PyramidPath());
        var texture = gltf.LogicalTextures[0];
        SharpGLTF.Schema2.Material Textured(string name, params string[] channels)
        {
            var material = gltf.CreateMaterial(name);
            material.InitializePBRMetallicRoughness();
            foreach (var channel in channels) material.FindChannel(channel)!.Value.SetTexture(0, texture);
            return material;
        }

        var tiled = Textured("Tiled", "BaseColor", "Normal", "MetallicRoughness");
        foreach (var channel in new[] { "BaseColor", "Normal", "MetallicRoughness" })
            tiled.FindChannel(channel)!.Value.SetTransform(new(0.25f, 0.5f), new(4, 2), 0.6f);
        var detailed = Textured("Detailed", "Normal", "BaseColor");
        detailed.FindChannel("Normal")!.Value.SetTransform(Vector2.Zero, new(8, 8), 0);
        var glow = Textured("Glow", "Emissive");
        glow.FindChannel("Emissive")!.Value.SetTransform(new(0.5f, 0), Vector2.One, 0);

        var materials = GltfImporter.Import(gltf, "mapped").Materials.ToDictionary(material => material.Name);
        var expected = new UvTransform { Tiling = new(4, 2), Offset = new(0.25f, 0.5f), Rotation = 0.6f };
        Assert.Equal((expected, null), (materials["Tiled"].Uv, materials["Tiled"].NormalUv));
        Assert.Equal((UvTransform.Identity, new UvTransform { Tiling = new(8, 8) }), (materials["Detailed"].Uv, materials["Detailed"].NormalUv));
        Assert.Equal(new UvTransform { Offset = new(0.5f, 0) }, materials["Glow"].Uv);

        // The library that reads the files builds the same matrix from the same three values.
        var reference = tiled.FindChannel("BaseColor")!.Value.TextureTransform!.Matrix;
        var uv = new Vector2(0.3f, 0.7f);
        Near(Vector2.Transform(uv, reference), Vector2.Transform(uv, materials["Tiled"].Uv.ToMatrix()));

        using var cooked = new MemoryStream();
        NativeAssetFile.Write(cooked, new ModelAsset(GltfImporter.Import(gltf, "mapped")));
        cooked.Position = 0;
        var model = ((ModelAsset)NativeAssetFile.Read(cooked)).Model;
        Assert.Equal(expected, model.Materials.Single(material => material.Name == "Tiled").Uv);
        Assert.Equal(new UvTransform { Tiling = new(8, 8) }, model.Materials.Single(material => material.Name == "Detailed").NormalUv);
        Assert.Equal(UvTransform.Identity, model.Materials[0].Uv);
    }

    [Fact]
    public void The_editor_labels_the_fields_and_rejects_values_that_cannot_draw()
    {
        var type = ComponentEditing.Find("material");
        Assert.Equal("UV rotation (°)", ComponentEditing.FieldLabel(type, "uvRotation"));
        Assert.True(ComponentEditing.InDegrees(type, "normalUvRotation"));
        Assert.Equal("Triplanar tile size (m)", ComponentEditing.FieldLabel(type, "triplanarScale"));
        Assert.Equal("Triplanar world", ComponentEditing.FieldLabel(nameof(TextureProjection.TriplanarWorld)));

        var directory = Path.Combine(Path.GetTempPath(), $"vultured-mapping-{Guid.NewGuid():N}");
        try
        {
            var assets = new ProjectAssets(Directory.CreateDirectory(Path.Combine(directory, "Assets")).FullName);
            assets.ValidateMaterial(Mapped);
            Assert.Throws<ArgumentException>(() => assets.ValidateMaterial(Mapped with { TriplanarScale = 0 }));
            Assert.Throws<ArgumentException>(() => assets.ValidateMaterial(Mapped with { TriplanarSharpness = 65 }));
            Assert.Throws<ArgumentException>(() => assets.ValidateMaterial(Mapped with { UvTiling = new(float.PositiveInfinity, 1) }));
            Assert.Throws<ArgumentException>(() => assets.ValidateMaterial(Mapped with { Projection = (TextureProjection)9 }));
        }
        finally { Directory.Delete(directory, true); }
    }
}
