using System.Numerics;

namespace Vultured.Tests;

public sealed class DynamicLayersTests
{
    private static readonly DynamicLayer Patchy = new() { Name = "Patchy", Coverage = 0.9f, Pattern = LayerPattern.Splotches, Seed = 7 };
    private static readonly DynamicLayer Clear = new() { Name = "Clear", Color = Vector4.One, Roughness = 0.6f };
    private static readonly PaintBrush Add = new(1, 1, 1, Vector4.One);
    private static readonly PaintBrush Remove = new(1, 1, 1, Vector4.One, PaintBlendMode.Erase);

    private static (Node Node, DynamicLayerSurface Surface) Surface(MeshData mesh, DynamicLayersSettings? settings = null, Scene? scene = null)
    {
        var node = new Node("Layered");
        scene?.Root.Add(node);
        node.AddMeshRenderer(new Mesh(null, mesh, MeshUsage.Static));
        node.Components = node.Components! with { DynamicLayers = settings ?? new DynamicLayersSettings { Resolution = 128, Layers = [Clear] } };
        return (node, node.Runtime.DynamicLayers!);
    }

    /// <summary>Two quads side by side in space (x in −1..0 and 0..1, facing +Y) whose UVs sit in opposite corners of the texture.</summary>
    private static MeshData TwoIslands()
    {
        var mesh = new MeshData();
        void Quad(float x0, Vector2 uv0)
        {
            var first = (uint)mesh.Vertices.Count;
            for (var i = 0; i < 4; i++)
            {
                var corner = new Vector2(i % 2, i / 2);
                mesh.Vertices.Add(new Vertex(new Vector3(x0 + corner.X, 0, corner.Y - 0.5f), Vector3.UnitY, uv0 + corner * 0.4f, new Vector4(1, 0, 0, 1)));
            }
            mesh.Indices.AddRange([first, first + 2, first + 1, first + 1, first + 2, first + 3]);
        }
        Quad(-1, new Vector2(0.05f, 0.05f));
        Quad(0, new Vector2(0.55f, 0.55f));
        return mesh;
    }

    private static byte Alpha(DynamicTexture texture, SurfaceTexels texels, int index)
    {
        var (x, y) = texels.Texel(index);
        return texture.Rgba[(y * texture.Width + x) * 4 + 3];
    }

    private static float Recount(DynamicTexture texture, SurfaceTexels texels)
    {
        long sum = 0;
        for (var i = 0; i < texels.Count; i++) sum += Alpha(texture, texels, i);
        return (float)(sum / (255.0 * texels.Count));
    }

    [Fact]
    public void Settings_validation_rejects_bad_values()
    {
        new DynamicLayersSettings().Validate();
        new DynamicLayersSettings { Layers = [Patchy, Clear, Patchy, Clear, Patchy] }.Validate();
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Resolution = 32 }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Resolution = 4096 }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Layers = [Patchy, Clear, Patchy, Clear, Patchy, Clear] }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Layers = [Clear with { Color = new(float.NaN, 0, 0, 1) }] }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Layers = [Clear with { Coverage = 2 }] }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Layers = [Clear with { Tiling = 0 }] }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Layers = [Clear with { Texture = "" }] }.Validate());
        Assert.Throws<ArgumentException>(() => new DynamicLayersSettings { Uv = (SurfaceUvSet)9 }.Validate());
    }

    [Fact]
    public void Settings_survive_a_scene_round_trip()
    {
        var scene = new Scene();
        var settings = new DynamicLayersSettings
        {
            Resolution = 256, Uv = SurfaceUvSet.Lightmap,
            Layers = [Patchy with { Texture = "Textures/grime.png", Tiling = 6, Opacity = 0.8f }, Clear],
        };
        scene.Root.Add(new Node("Layered") { Components = new() { DynamicLayers = settings } });
        var json = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(json, _ => null, _ => null).Root.Children[0].Components!.DynamicLayers!;
        Assert.Equal(settings.Resolution, loaded.Resolution);
        Assert.Equal(settings.Uv, loaded.Uv);
        Assert.Equal(settings.Layers, loaded.Layers);
        Assert.Contains("\"dynamicLayers\"", json);
    }

    [Fact]
    public void Layers_start_from_their_coverage_with_a_white_tint()
    {
        var (_, surface) = Surface(MeshData.Plane(2), new DynamicLayersSettings
        {
            Resolution = 64, Layers = [Clear with { Coverage = 0.5f }, Patchy, Clear with { Coverage = 1 }],
        });
        Assert.Equal(3, surface.Layers.Count);
        Assert.Equal(0.5f, surface.Layers[0].Coverage, 2);
        Assert.InRange(surface.Layers[1].Coverage, 0.6f, 1);
        Assert.Equal(1, surface.Layers[2].Coverage);
        Assert.Equal(64 * 64, surface.Texels.Count);
        var texture = surface.Layers[0].Texture;
        Assert.True(texture.IsSrgb);
        Assert.Equal(new byte[] { 255, 255, 255, 128 }, texture.Rgba[..4].ToArray());
        Assert.Same(surface.Layers[1], surface.Layer("Patchy"));
    }

    [Fact]
    public void Splotches_depend_only_on_the_seed()
    {
        var settings = new DynamicLayersSettings { Resolution = 64, Layers = [Patchy] };
        var a = Surface(MeshData.Sphere(), settings).Surface.Layers[0].Texture.Rgba.ToArray();
        var b = Surface(MeshData.Sphere(), settings).Surface.Layers[0].Texture.Rgba.ToArray();
        var c = Surface(MeshData.Sphere(), settings with { Layers = [Patchy with { Seed = 8 }] }).Surface.Layers[0].Texture.Rgba.ToArray();
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        // Uneven: some texels well below and some at full coverage.
        var alphas = Enumerable.Range(0, a.Length / 4).Select(i => a[i * 4 + 3]).Where(v => v > 0).ToArray();
        Assert.Contains(alphas, v => v < 150);
        Assert.Contains(alphas, v => v == 255);
    }

    [Fact]
    public void A_sphere_stamp_changes_only_texels_inside_its_radius_and_reports_the_change()
    {
        var (_, surface) = Surface(MeshData.Plane(2));
        var texels = surface.Texels;
        var texture = surface.Layers[0].Texture;
        var change = texture.PaintSphere(texels, new Vector3(0.3f, 0, 0.2f), 0.4f, Add);
        Assert.True(change > 0);
        for (var i = 0; i < texels.Count; i++)
        {
            var distance = Vector3.Distance(texels.Position(i), new Vector3(0.3f, 0, 0.2f));
            if (distance > 0.4f) Assert.Equal(0, Alpha(texture, texels, i));
            else if (distance < 0.39f) Assert.Equal(255, Alpha(texture, texels, i));
        }
        Assert.Equal(change, texture.AverageAlpha(texels), 4);
        Assert.Equal(0, texture.PaintSphere(texels, new Vector3(5, 5, 5), 0.4f, Add));
    }

    [Fact]
    public void A_sphere_stamp_crosses_a_uv_seam_but_a_uv_stamp_does_not()
    {
        var (_, surface) = Surface(TwoIslands(), new DynamicLayersSettings { Resolution = 128, Uv = SurfaceUvSet.Uv0, Layers = [Clear] });
        var texels = surface.Texels;
        Assert.Equal(SurfaceUvSource.Uv0, surface.UvSource);
        var texture = surface.Layers[0].Texture;
        texture.PaintSphere(texels, Vector3.Zero, 0.3f, Add);
        bool Covered(Func<Vector3, bool> side) => Enumerable.Range(0, texels.Count).Any(i => side(texels.Position(i)) && Alpha(texture, texels, i) > 0);
        Assert.True(Covered(p => p.X < 0));
        Assert.True(Covered(p => p.X > 0));

        // The same spot as a UV stamp covers one island only: the other lies across the texture.
        var uv = new DynamicTexture(128, 128);
        uv.PaintAt(new Vector2(0.45f, 0.25f), new PaintBrush(10, 1, 1, Vector4.One));
        Assert.Contains(Enumerable.Range(0, texels.Count), i => texels.Position(i).X < 0 && Alpha(uv, texels, i) > 0);
        Assert.DoesNotContain(Enumerable.Range(0, texels.Count), i => texels.Position(i).X > 0 && Alpha(uv, texels, i) > 0);
    }

    [Fact]
    public void Gutter_texels_copy_the_island_border()
    {
        var (_, surface) = Surface(TwoIslands(), new DynamicLayersSettings { Resolution = 128, Layers = [Clear] });
        var texture = surface.Layers[0].Texture;
        texture.PaintSphere(surface.Texels, new Vector3(-1, 0, 0), 0.5f, Add);
        // The first island's left edge is at U = 0.05: texels just outside it carry the stamp too.
        var x = (int)(0.05f * 128) - 2;
        var y = (int)(0.25f * 128);
        Assert.False(surface.Texels.Contains(x, y));
        Assert.Equal(255, texture.Rgba[(y * 128 + x) * 4 + 3]);
    }

    [Fact]
    public void Hardness_shapes_the_falloff_and_alpha_clamps()
    {
        var (_, surface) = Surface(MeshData.Plane(2));
        var texels = surface.Texels;
        var texture = surface.Layers[0].Texture;
        texture.PaintSphere(texels, Vector3.Zero, 0.8f, new PaintBrush(1, 0, 1, Vector4.One));
        int Near(float distance) => Enumerable.Range(0, texels.Count).MinBy(i => MathF.Abs(texels.Position(i).Length() - distance));
        Assert.True(Alpha(texture, texels, Near(0.05f)) > 240);
        var middle = Alpha(texture, texels, Near(0.4f));
        Assert.InRange(middle, 60, 200);
        Assert.True(Alpha(texture, texels, Near(0.7f)) < middle);

        for (var i = 0; i < 4; i++) texture.PaintSphere(texels, Vector3.Zero, 0.8f, Add);
        Assert.Equal(255, Alpha(texture, texels, Near(0.05f)));
        for (var i = 0; i < 4; i++) texture.PaintSphere(texels, Vector3.Zero, 2, Remove);
        Assert.Equal(0, texture.AverageAlpha(texels));
    }

    [Fact]
    public void Faint_stamps_add_up_instead_of_rounding_away()
    {
        var (_, surface) = Surface(MeshData.Plane(2), new DynamicLayersSettings { Resolution = 64, Layers = [Clear with { Coverage = 1 }] });
        var texture = surface.Layers[0].Texture;
        var faint = new PaintBrush(1, 1, 0.01f, Vector4.One, PaintBlendMode.Erase);
        for (var i = 0; i < 400; i++) texture.PaintSphere(surface.Texels, Vector3.Zero, 3, faint);
        // 0.99^400 ≈ 0.018; rounding to the nearest byte alone would have stopped near 50/255.
        Assert.InRange(texture.AverageAlpha(surface.Texels), 0.005f, 0.04f);
    }

    [Fact]
    public void Average_alpha_matches_a_recount_through_every_kind_of_change()
    {
        var (_, surface) = Surface(MeshData.Sphere(), new DynamicLayersSettings { Resolution = 128, Layers = [Patchy] });
        var texels = surface.Texels;
        var texture = surface.Layers[0].Texture;
        Assert.Equal(Recount(texture, texels), texture.AverageAlpha(texels), 5);
        texture.PaintSphere(texels, new Vector3(0, 0.5f, 0), 0.4f, Remove);
        texture.PaintSphere(texels, new Vector3(0.5f, 0, 0), 0.3f, new PaintBrush(1, 0.5f, 0.7f, new Vector4(1, 0, 0, 1)));
        texture.PaintAt(new Vector2(0.3f, 0.6f), new PaintBrush(9, 0.4f, 1, new Vector4(0, 1, 0, 1)));
        texture.PaintStroke(new Vector2(0.3f, 0.6f), new Vector2(0.7f, 0.4f), new PaintBrush(5, 0.4f, 1, Vector4.One, PaintBlendMode.Erase));
        texture.SetPixels(new TexelRect(10, 10, 2, 1), [1, 2, 3, 200, 4, 5, 6, 0]);
        Assert.Equal(Recount(texture, texels), texture.AverageAlpha(texels), 5);
        long whole = 0;
        for (var i = 3; i < texture.Rgba.Length; i += 4) whole += texture.Rgba[i];
        Assert.Equal(whole / (255f * 128 * 128), texture.AverageAlpha(), 5);
    }

    [Fact]
    public void A_colour_stamp_tints_and_covers_and_erasing_returns_to_zero()
    {
        var (_, surface) = Surface(MeshData.Plane(2));
        var texture = surface.Layers[0].Texture;
        surface.PaintSphere(0, Vector3.Zero, 0.3f, new PaintBrush(1, 1, 1, new Vector4(1, 0, 0, 1)));
        var (x, y) = surface.Texels.Texel(Enumerable.Range(0, surface.Texels.Count).MinBy(i => surface.Texels.Position(i).Length()));
        var pixel = texture.Rgba.Slice((y * 128 + x) * 4, 4).ToArray();
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixel);
        Assert.True(surface.Layers[0].Coverage > 0);
        surface.PaintSphere(0, Vector3.Zero, 0.5f, Remove);
        Assert.Equal(0, surface.Layers[0].Coverage);
        surface.Reset();
        Assert.Equal(0, surface.Layers[0].Coverage);
        Assert.Equal(255, texture.Rgba[(y * 128 + x) * 4 + 1]);
    }

    [Fact]
    public void A_directed_stamp_skips_texels_facing_away()
    {
        var (_, surface) = Surface(MeshData.Cube(), new DynamicLayersSettings { Resolution = 128, Layers = [Clear] });
        var texture = surface.Layers[0].Texture;
        // A thin slab: brush along −Y reaches the top face but not the bottom one 1 m below, though both are in reach.
        texture.PaintSphere(surface.Texels, new Vector3(0, 0, 0), 2f, Add, direction: -Vector3.UnitY);
        var texels = surface.Texels;
        Assert.Contains(Enumerable.Range(0, texels.Count), i => texels.Position(i).Y > 0.49f && Alpha(texture, texels, i) == 255);
        Assert.DoesNotContain(Enumerable.Range(0, texels.Count), i => texels.Position(i).Y < -0.49f && Alpha(texture, texels, i) > 0);
    }

    [Fact]
    public void Non_uniform_scale_measures_the_brush_in_world_space()
    {
        var (node, surface) = Surface(MeshData.Plane(2));
        node.Transform.Scale = new Vector3(4, 1, 1);
        surface.PaintSphere(0, Vector3.Zero, 0.4f, Add);
        var texels = surface.Texels;
        var texture = surface.Layers[0].Texture;
        var covered = Enumerable.Range(0, texels.Count).Where(i => Alpha(texture, texels, i) == 255).Select(texels.Position).ToArray();
        // 0.4 world units along x is 0.1 in object space; along z it stays 0.4.
        Assert.InRange(covered.Max(p => p.X), 0.07f, 0.1f);
        Assert.InRange(covered.Max(p => p.Z), 0.36f, 0.4f);
    }

    [Fact]
    public void A_world_ray_finds_the_surface_where_the_node_now_stands()
    {
        var (node, surface) = Surface(TwoIslands());
        node.Transform.Position = new Vector3(0, 1, 0);
        node.Transform.Scale = new Vector3(2);
        var down = new Ray(new Vector3(0.5f, 3, 0.2f), -Vector3.UnitY);

        Assert.True(surface.Raycast(down, 5, out var point));
        Assert.True(Vector3.Distance(new Vector3(0.5f, 1, 0.2f), point) < 1e-4f);
        Assert.False(surface.Raycast(down, 1.5f, out _));
        Assert.True(surface.Raycast(new Ray(new Vector3(0.5f, -1, 0.2f), Vector3.UnitY), 5, out _));
        Assert.False(surface.Raycast(new Ray(new Vector3(2.5f, 3, 0.2f), -Vector3.UnitY), 5, out _));

        node.Transform.Position = new Vector3(0, 2, 0);
        Assert.True(surface.Raycast(down, 5, out point));
        Assert.Equal(2, point.Y, 4);
    }

    [Fact]
    public void Overlapping_uvs_are_unwrapped_into_unique_charts()
    {
        var (_, cube) = Surface(MeshData.Cube());
        Assert.Equal(SurfaceUvSource.Unwrapped, cube.UvSource);
        Assert.NotNull(cube.Texels.Remapped);
        Assert.Equal(cube.Texels.Remapped!.Vertices.Count, cube.Texels.Uvs.Length);
        Assert.True(cube.Texels.Count > 128 * 128 / 3, $"{cube.Texels.Count} texels");
        var texture = cube.Layers[0].Texture;
        texture.PaintSphere(cube.Texels, new Vector3(0.5f, 0.5f, 0.5f), 0.3f, Add);
        var faces = Enumerable.Range(0, cube.Texels.Count).Where(i => Alpha(texture, cube.Texels, i) == 255)
            .Select(cube.Texels.Position).Select(p => MathF.Abs(p.X - 0.5f) < 1e-3f ? 0 : MathF.Abs(p.Y - 0.5f) < 1e-3f ? 1 : MathF.Abs(p.Z - 0.5f) < 1e-3f ? 2 : 3)
            .Distinct().Count();
        Assert.Equal(3, faces);

        var (_, forced) = Surface(MeshData.Cube(), new DynamicLayersSettings { Resolution = 64, Uv = SurfaceUvSet.Uv0, Layers = [Clear] });
        Assert.Equal(SurfaceUvSource.Uv0, forced.UvSource);
        Assert.Null(forced.Texels.Remapped);
        Assert.Equal(SurfaceUvSource.Uv0, Surface(MeshData.Sphere()).Surface.UvSource);
    }

    [Fact]
    public void A_texel_map_for_any_mesh_serves_a_plain_dynamic_texture()
    {
        var texels = SurfaceTexels.Create(MeshData.Plane(2), 32, 16);
        Assert.Equal((32, 16), (texels.Width, texels.Height));
        Assert.Equal(32 * 16, texels.Count);
        var texture = new DynamicTexture(32, 16);
        texture.PaintSphere(texels, Vector3.Zero, 0.5f, Add);
        Assert.True(texture.AverageAlpha(texels) > 0);
        Assert.Throws<ArgumentException>(() => texture.PaintSphere(SurfaceTexels.Create(MeshData.Plane(2), 16, 16), Vector3.Zero, 0.5f, Add));
        Assert.Throws<ArgumentException>(() => SurfaceTexels.Create(MeshData.Plane(2), 16, 16, SurfaceUvSet.Lightmap));
        Assert.Throws<ArgumentException>(() => SurfaceTexels.Create(MeshData.Plane(2), 16, 16, SurfaceUvSet.Auto));
    }

    [Fact]
    public void Only_touched_rectangles_are_queued_for_upload()
    {
        var region = new DirtyRegion();
        region.Add(new TexelRect(0, 0, 4, 4));
        region.Add(new TexelRect(120, 120, 8, 8));
        region.Add(new TexelRect(3, 3, 4, 4));
        Assert.Equal(2, region.Rects.Count);
        Assert.Contains(new TexelRect(0, 0, 7, 7), region.Rects);
        for (var i = 0; i < 6; i++) region.Add(new TexelRect(20 * i + 10, 60, 2, 2));
        Assert.Equal(DirtyRegion.MaxRects, region.Rects.Count);
        Assert.True(region.Rects.Sum(r => (long)r.Width * r.Height) < 128 * 128 / 4);

        // A stamp reports the rectangle it touched, gutters included, and nothing when it misses.
        var (_, surface) = Surface(MeshData.Plane(2));
        var texture = surface.Layers[0].Texture;
        var version = texture.Version;
        texture.PaintSphere(surface.Texels, new Vector3(-1, 0, -1), 0.1f, Add);
        Assert.True(texture.Version > version);
        var touched = texture.LastChange;
        Assert.True(touched is { X: 0, Y: 0, Width: <= 12, Height: <= 12 }, touched.ToString());
        version = texture.Version;
        texture.PaintSphere(surface.Texels, new Vector3(5, 5, 5), 0.1f, Add);
        Assert.Equal(version, texture.Version);
    }

    [Fact]
    public void Scene_lists_the_surfaces_a_sphere_reaches_under_a_root()
    {
        var scene = new Scene();
        var car = scene.Root.Add(new Node("Car"));
        var (left, _) = Surface(MeshData.Plane(2), scene: scene);
        var (right, _) = Surface(MeshData.Plane(2), scene: scene);
        var (far, _) = Surface(MeshData.Plane(2), scene: scene);
        car.Add(left);
        car.Add(right);
        left.Transform.Position = new Vector3(-1, 0, 0);
        right.Transform.Position = new Vector3(1, 0, 0);
        far.Transform.Position = new Vector3(0, 0, 10);
        var reached = scene.DynamicLayerSurfaces(Vector3.Zero, 0.5f, car).ToArray();
        Assert.Equal([left.Runtime.DynamicLayers!, right.Runtime.DynamicLayers!], reached);
        var change = reached.Sum(surface => surface.PaintSphere(0, Vector3.Zero, 0.5f, Add));
        Assert.True(change > 0);
        Assert.Empty(scene.DynamicLayerSurfaces(new Vector3(0, 0, 10), 0.5f, car));
        Assert.Equal(3, scene.DynamicLayerSurfaces().Count());
    }

    [Fact]
    public void A_behaviour_adds_draws_reads_replaces_and_removes_layers()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Ball"));
        node.AddMeshRenderer(new Mesh(null, MeshData.Sphere(), MeshUsage.Static));
        var services = FluidTests.Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(node, new DynamicLayersScript());

        var surface = services.GetDynamicLayers(node);
        Assert.Same(script.Surface, surface);
        Assert.InRange(script.CoverageAtStart, 0.6f, 0.95f);
        scripts.Update(new Time());
        Assert.True(script.Removed > 0);
        Assert.True(surface!.Layers[0].Coverage < script.CoverageAtStart);
        Assert.True(surface.Layers[1].Coverage > 0);

        scripts.Update(new Time());
        Assert.Single(services.GetDynamicLayers(node)!.Layers);
        Assert.Equal(1, services.GetDynamicLayers(node)!.Layers[0].Coverage);

        scripts.Update(new Time());
        Assert.Null(services.GetDynamicLayers(node));
        Assert.Null(node.Components!.DynamicLayers);
        Assert.True(script.FirstTexture.IsDisposed);
    }

    [Fact]
    public void A_node_without_a_mesh_has_no_surface()
    {
        var node = new Node("Empty") { Components = new() { DynamicLayers = new() } };
        Assert.Null(node.Runtime.DynamicLayers);
        node.AddMeshRenderer(new Mesh(null, MeshData.Plane(), MeshUsage.Static));
        Assert.NotNull(node.Runtime.DynamicLayers);
    }

    /// <summary>Example script: adds two layers to its ball, erases and paints them in 3D, then swaps the settings and removes them.</summary>
    private sealed class DynamicLayersScript : Behaviour
    {
        private int _frame;
        public DynamicLayerSurface Surface { get; private set; } = null!;
        public DynamicTexture FirstTexture { get; private set; } = null!;
        public float CoverageAtStart { get; private set; }
        public float Removed { get; private set; }

        public override void Start()
        {
            Node.Components = Node.Components! with
            {
                DynamicLayers = new DynamicLayersSettings { Resolution = 128, Layers = [Patchy, Clear] },
            };
            Surface = App.GetDynamicLayers(Node)!;
            FirstTexture = Surface.Layers[0].Texture;
            CoverageAtStart = Surface.Layers[0].Coverage;
        }

        public override void Update(Time time)
        {
            switch (_frame++)
            {
                case 0:
                    var top = Node.WorldMatrix.Translation + new Vector3(0, 0.5f, 0);
                    foreach (var surface in Scene.DynamicLayerSurfaces(top, 0.3f))
                        Removed += surface.PaintSphere(0, top, 0.3f, new PaintBrush(1, 0.6f, 1, Vector4.One, PaintBlendMode.Erase));
                    Surface.Layers[1].Texture.PaintSphere(Surface.Texels, Node.WorldMatrix, top, 0.2f, new PaintBrush(1, 0.5f, 1, new Vector4(0.9f, 0.8f, 0.1f, 1)));
                    break;
                case 1:
                    Node.Components = Node.Components! with
                    {
                        DynamicLayers = Node.Components.DynamicLayers! with { Layers = [Patchy with { Pattern = LayerPattern.Uniform, Coverage = 1 }] },
                    };
                    break;
                default:
                    Node.Components = Node.Components! with { DynamicLayers = null };
                    break;
            }
        }
    }
}
