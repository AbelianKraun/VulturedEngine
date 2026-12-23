using System.Numerics;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Reflection probes changed from scripts: where they count, where a reflection looks, when pictures are taken and how they are stored.</summary>
public sealed class ReflectionProbeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("vultured-probes-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>A hall with a closet in it, whose probes a script makes, changes and takes away.</summary>
    private sealed class Rooms : Behaviour
    {
        public ReflectionProbe Hall = null!, Closet = null!;

        public override void Start()
        {
            Hall = Create("Hall", new(0, 1, 0), new() { Size = new(10, 4, 10), BlendDistance = 2 });
            Closet = Create("Closet", new(3, 1, 0), new() { Size = new(2, 4, 2), BlendDistance = 1 });
        }

        private ReflectionProbe Create(string name, Vector3 position, ReflectionProbeSettings settings) =>
            App.GetReflectionProbe(Scene.CreateReflectionProbe(name, position, settings))!;
    }

    private static (Scene Scene, AppServices App, Rooms Rooms, ScriptSession Scripts) Stage()
    {
        var scene = new Scene();
        var app = FluidTests.Services(scene);
        var scripts = new ScriptSession(scene, null!, app, null);
        return (scene, app, scripts.Add(scene.Root, new Rooms()), scripts);
    }

    private static (string, float)[] At(AppServices app, Vector3 position) =>
        [.. app.GetReflectionProbes(position).Select(item => (item.Probe.Node.Name, MathF.Round(item.Weight, 3)))];

    [Fact]
    public void A_script_creates_moves_changes_and_removes_the_probes_that_surfaces_reflect()
    {
        var (_, app, rooms, scripts) = Stage();
        using var _ = scripts;
        // Of equal priorities the smaller volume counts first, and the larger one fills what it leaves.
        Assert.Equal([("Closet", 1f)], At(app, new(3, 1, 0)));
        Assert.Equal([("Closet", 0.51f), ("Hall", 0.49f)], At(app, new(1.5f, 1, 0)));
        Assert.Equal([("Hall", 1f)], At(app, new(-5, 1, 0))); // A wall on the boundary is inside.
        Assert.Equal(0.505f, rooms.Hall.WeightAt(new(-6, 1, 0)), 4); // The sky takes the other half.
        Assert.Empty(At(app, new(-8, 1, 0)));

        rooms.Hall.Settings = rooms.Hall.Settings with { Priority = 1 };
        Assert.Equal([("Hall", 1f)], At(app, new(3, 1, 0)));
        rooms.Hall.Node.Transform.Position = new(-20, 1, 0);
        Assert.Equal([("Closet", 1f)], At(app, new(3, 1, 0)));
        rooms.Closet.Settings = rooms.Closet.Settings with { Shape = ReflectionProbeShape.Sphere, Radius = 1, BlendDistance = 0 };
        Assert.Empty(At(app, new(3.9f, 1.9f, 0)));
        Assert.Single(At(app, new(3.9f, 1, 0)));
        rooms.Closet.Node.Visible = false;
        Assert.Empty(At(app, new(3, 1, 0)));
        rooms.Closet.Node.Visible = true;
        rooms.Closet.Node.Components = rooms.Closet.Node.Components! with { ReflectionProbe = null };
        Assert.Null(app.GetReflectionProbe(rooms.Closet.Node));
        Assert.Empty(At(app, new(3, 1, 0)));

        Assert.Throws<ArgumentException>(() => rooms.Hall.Settings = rooms.Hall.Settings with { Resolution = 100 });
    }

    [Fact]
    public void Box_projection_looks_at_the_point_of_the_wall_that_the_reflection_meets()
    {
        var settings = new ReflectionProbeSettings { Size = new(4, 2, 4) };
        var world = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(10, 0, 0);
        var probe = GpuReflectionProbe.Create(settings, world)!.Value;
        // From the corner of the floor straight up: the ceiling above the corner, not the one above the probe.
        Vector3 corner = new(11.5f, -1, 1.5f);
        var hit = Vector3.Transform(probe.Direction(corner, Vector3.UnitY), world);
        Assert.Equal(0, Vector3.Distance(new(11.5f, 1, 1.5f), hit), 4);

        var flat = GpuReflectionProbe.Create(settings with { BoxProjection = false }, world)!.Value;
        Assert.Equal(0, Vector3.Distance(Vector3.UnitY, Vector3.TransformNormal(flat.Direction(corner, Vector3.UnitY), world)), 4);

        // A box of its own, twice as high.
        var tall = GpuReflectionProbe.Create(settings with { ProjectionSize = new(4, 4, 4) }, world)!.Value;
        Assert.Equal(2, tall.Direction(corner, Vector3.UnitY).Y, 4);
    }

    [Fact]
    public void Pictures_are_taken_whole_at_first_and_then_within_the_face_budget()
    {
        var (scene, _, rooms, scripts) = Stage();
        using var _ = scripts;
        var probes = new ReflectionProbes();
        var queue = new ReflectionProbeQueue();
        List<ReflectionProbe> drawn = [];
        var now = 0.0;
        int Frame(int budget, bool inView = true)
        {
            var faces = queue.Plan(probes.Refresh([scene]), now, budget, _ => inView);
            for (var i = 0; i < faces; i++)
            {
                var current = queue.Current!;
                if (queue.Drawn(now)) drawn.Add(current);
            }
            now += 0.1;
            return faces;
        }

        // Both first, even without a budget; then one more round, in which the rooms' metal shows them.
        Assert.Equal((6, 6, 0), (Frame(0), Frame(0), Frame(0)));
        Assert.Equal((4, 2, 4, 2, 0), (Frame(4), Frame(4), Frame(4), Frame(4), Frame(4)));
        Assert.Equal((2, 2), (rooms.Hall.CaptureCount, rooms.Closet.CaptureCount));

        rooms.Hall.Capture();
        Assert.Equal(0, Frame(0));
        Assert.Equal((5, 1, 0), (Frame(5), Frame(5), Frame(5)));
        Assert.Equal((rooms.Hall, 3), (drawn[^1], rooms.Hall.CaptureCount));

        // Another resolution needs a new picture; another intensity does not.
        rooms.Hall.Settings = rooms.Hall.Settings with { Intensity = 0.5f };
        Assert.Equal(0, Frame(6));
        rooms.Hall.Settings = rooms.Hall.Settings with { Resolution = 64 };
        Assert.Equal((6, 0), (Frame(6), Frame(6)));

        rooms.Closet.Settings = rooms.Closet.Settings with { Mode = ReflectionProbeMode.Realtime, UpdateRate = 2 };
        now += 1;
        Assert.Equal(0, Frame(6, inView: false));
        var before = rooms.Closet.CaptureCount;
        for (var i = 0; i < 20; i++) Frame(6);
        Assert.Equal(4, rooms.Closet.CaptureCount - before); // Two seconds at two pictures per second.
    }

    [Fact]
    public void Colours_keep_their_value_in_the_stored_format()
    {
        foreach (var color in new Vector3[] { new(1, 0.5f, 0.25f), new(0.01f, 0.02f, 0.005f), new(300, 2, 0), new(0.9999f), default })
        {
            var stored = ReflectionPicture.Unpack(ReflectionPicture.Pack(color));
            var step = MathF.Max(color.X, MathF.Max(color.Y, color.Z)) / 256;
            Assert.True(Vector3.Distance(color, stored) <= step, $"{color} became {stored}");
        }
        Assert.Equal(new Vector3(65408, 0, 0), ReflectionPicture.Unpack(ReflectionPicture.Pack(new(float.PositiveInfinity, float.NaN, -1))));
    }

    [Fact]
    public void A_bake_is_stored_beside_the_scene_and_loaded_with_it()
    {
        var project = new Workspace(_folder);
        project.Initialize("Probes", demo: false);
        var file = project.Load("Main");
        var node = file.Scene.CreateReflectionProbe("Room", new(1, 2, 3), new() { Resolution = 16, Priority = 3, LayerMask = 5 });
        file.Scene.Rendering.ReflectionProbeFaceBudget = 3;
        var texels = Enumerable.Range(0, ReflectionPicture.TexelCount(16)).Select(i => (uint)i * 7919).ToArray();
        using var bytes = new MemoryStream();
        new ReflectionBake([new(BakeIds.Of(node), 16, texels)]).Write(bytes);
        var key = project.SaveBake("Main", "probes", bytes.ToArray());
        file.Scene.Baking = file.Scene.Baking with { ReflectionAsset = key };
        project.Save("Main", file.Scene, file.Revision);

        var loaded = project.Load("Main").Scene;
        Assert.Equal(3, loaded.Rendering.ReflectionProbeFaceBudget);
        var probe = loaded.Root.Find("Room")!.Runtime.ReflectionProbe!;
        Assert.Equal(node.Components!.ReflectionProbe, probe.Settings);
        Assert.Contains(key, BakeAssets.References(loaded.Baking)); // What an export packs.
        // The probe finds its picture by its node.
        new ReflectionProbes().Refresh([loaded]);
        Assert.Equal((16, true), (probe.Baked!.Size, probe.Baked.Texels.AsSpan().SequenceEqual(texels)));

        Assert.Throws<InvalidDataException>(() => ReflectionBake.Read(Compressed([2, 0, 0, 0, 0, 0, 0, 0])));
    }

    private static MemoryStream Compressed(byte[] bytes)
    {
        var stream = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(stream, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(bytes);
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void The_web_build_report_names_probes_that_reflect_something_else_in_the_browser()
    {
        var scene = new Scene();
        var node = scene.CreateReflectionProbe("Room", default, new() { Mode = ReflectionProbeMode.Realtime });
        string[] Warnings() => [.. BuildReport.WebWarnings(new("Main", scene, "")).Where(item => item.NodeId == node.Id).Select(item => item.Message)];
        Assert.Equal(2, Warnings().Length);
        scene.Reflections = new([new(BakeIds.Of(node), 16, new uint[ReflectionPicture.TexelCount(16)])]);
        Assert.Contains("baked picture", Assert.Single(Warnings()));
        node.Components = new() { ReflectionProbe = new() };
        Assert.Empty(Warnings());

        // A probe added after the bake has no picture in it. A hidden one is never baked.
        node = scene.CreateReflectionProbe("New", default, new());
        Assert.Contains("Bake", Assert.Single(Warnings()));
        node.Visible = false;
        Assert.Empty(Warnings());
    }

    [Theory]
    [InlineData("radius", "Box", false)]
    [InlineData("size", "Box", true)]
    [InlineData("radius", "Sphere", true)]
    [InlineData("updateRate", "Box", false)]
    public void The_inspector_shows_the_settings_that_the_shape_and_mode_use(string field, string shape, bool shown)
    {
        var type = ComponentEditing.Find("reflectionProbe");
        var settings = type.Serialize(new ReflectionProbeSettings());
        settings["shape"] = shape;
        Assert.Equal(shown, EditorApp.ShowsField(new Node("Room"), type, field, settings));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(-1, 1, 1)]
    [InlineData(1, -1, 1)]
    [InlineData(1, 1, -1)]
    [InlineData(-2, 1, -3)]
    public void The_volume_of_a_mirrored_object_stays_where_its_box_is(float x, float y, float z)
    {
        var world = Matrix4x4.CreateScale(x, y, z) * Matrix4x4.CreateRotationY(0.7f) * Matrix4x4.CreateTranslation(1, 2, 3);
        var settings = new ReflectionProbeSettings { Size = new(4, 2, 4), Offset = new(3, 5, 1), ProjectionSize = new(4, 2, 4), ProjectionOffset = new(3, 5, 1), BlendDistance = 0 };
        var probe = GpuReflectionProbe.Create(settings, world)!.Value;
        Assert.Equal(1, probe.Weight(Vector3.Transform(settings.Offset, world)));
        Assert.Equal(1, probe.Weight(Vector3.Transform(settings.Offset + new Vector3(1.9f, -0.9f, 1.9f), world)));
        Assert.Equal(0, probe.Weight(Vector3.Transform(-settings.Offset, world)));

        // From the centre straight up: the middle of the ceiling.
        var centre = Vector3.Transform(settings.ProjectionOffset, world);
        var hit = probe.Direction(centre, Vector3.UnitY);
        var seen = world.Translation + hit.X * probe.AxisX.AsVector3() + hit.Y * probe.AxisY.AsVector3() + hit.Z * probe.AxisZ.AsVector3();
        Assert.Equal(0, Vector3.Distance(centre + Vector3.UnitY, seen), 3);
    }
}
