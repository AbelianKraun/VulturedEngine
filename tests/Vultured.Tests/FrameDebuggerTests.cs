using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Silk.NET.Vulkan;
using Vultured.Editor;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>What a frame capture says, without a graphics card.</summary>
public sealed class FrameReportTests
{
    private static FrameDraw Draw(string target, int instances = 1, params Node[] nodes) =>
        new() { Pipeline = "mesh", Targets = [new(target, 64, 32)], Instances = instances, Triangles = 12 * instances, Nodes = nodes };

    /// <summary>A shadow map, a view with two passes, and the window outside every pass.</summary>
    private static FrameReport Small(out List<FrameDrawKey> keys)
    {
        var builder = new FrameReportBuilder();
        keys = [];
        var shadow = builder.BeginPass("Shadow 0");
        keys.Add(builder.Add(Draw("Shadow map 0", 3), "unused"));
        builder.EndPass(shadow);
        var view = builder.BeginPass("View");
        var opaque = builder.BeginPass("Opaque");
        keys.Add(builder.Add(Draw("Colour", 3), "unused"));
        keys.Add(builder.Add(Draw("Colour"), "unused"));
        builder.EndPass(opaque);
        keys.Add(builder.Add(Draw("Colour"), "unused"));
        var again = builder.BeginPass("Shadow 0");
        keys.Add(builder.Add(Draw("Shadow map 0"), "unused"));
        builder.EndPass(again);
        builder.EndPass(view);
        keys.Add(builder.Add(Draw("Window"), "Window"));
        keys.Add(builder.Add(new() { Kind = FrameDrawKind.Dispatch, Pipeline = "blur" }, "blur"));
        builder.SetTime(opaque, 1.25f);
        return builder.Build(64, 32);
    }

    [Fact]
    public void Passes_nest_and_draws_keep_the_order_of_the_frame()
    {
        var frame = Small(out _);

        Assert.Equal(["Shadow 0", "View", "Window", "blur"], frame.Passes.Select(pass => pass.Name));
        Assert.Equal(["Shadow 0", "View", "Opaque", "Shadow 0", "Window", "blur"], frame.AllPasses.Select(pass => pass.Name));
        Assert.Equal(Enumerable.Range(0, 7), frame.Draws.Select(draw => draw.Index));
        Assert.Equal([1, 2, 3, 4], frame.Find("View")!.AllDraws.Select(draw => draw.Index));
        Assert.Equal([3], frame.Find("View")!.Draws.Select(draw => draw.Index));
        Assert.Equal((6, 120), (frame.DrawCalls, frame.Triangles));
        Assert.Equal("Opaque", frame.PassOf(frame.Draws[2])!.Name);
        Assert.Contains("\n    Opaque: 1.250 ms, 2 draw calls, 48 triangles", frame.ToString());
        Assert.Contains("\n  blur: 0 draw calls, 0 triangles, 1 dispatches and copies", frame.ToString());
    }

    [Fact]
    public void A_draw_is_found_again_by_the_key_it_was_recorded_with()
    {
        var frame = Small(out var keys);
        Assert.Equal(keys, frame.Draws.Select(draw => FrameReportBuilder.KeyOf(frame, draw.Index)!.Value));
        Assert.Equal(new FrameDrawKey("Shadow 0", 1, 0), keys[4]);
        Assert.Null(FrameReportBuilder.KeyOf(frame, 7));
    }

    [Fact]
    public void Copies_that_follow_each_other_are_one_step()
    {
        var builder = new FrameReportBuilder();
        var pass = builder.BeginPass("Hi-Z");
        for (var mip = 0; mip < 5; mip++) builder.Add(new() { Kind = FrameDrawKind.Copy, Pipeline = "Mips" }, "Copies");
        builder.Add(new() { Kind = FrameDrawKind.Copy, Pipeline = "Copy" }, "Copies");
        builder.EndPass(pass);
        var frame = builder.Build(1, 1);
        Assert.Equal([("Mips", 5), ("Copy", 1)], frame.Draws.Select(draw => (draw.Pipeline, draw.Instances)));
        Assert.Equal(0, frame.DrawCalls);
    }

    [Theory]
    [InlineData(PrimitiveTopology.TriangleList, 36, 12)]
    [InlineData(PrimitiveTopology.TriangleStrip, 4, 2)]
    [InlineData(PrimitiveTopology.TriangleStrip, 0, 0)]
    [InlineData(PrimitiveTopology.LineList, 36, 0)]
    public void Triangles_follow_the_topology(PrimitiveTopology topology, uint vertices, long triangles) =>
        Assert.Equal(triangles, FrameRecorder.Triangles(topology, vertices));

    [Fact]
    public void A_batch_says_why_it_was_split()
    {
        var mesh = (Mesh)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Mesh));
        var other = (Mesh)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Mesh));
        GC.SuppressFinalize(mesh);
        GC.SuppressFinalize(other);
        var item = new RenderItem(mesh, null!, Matrix4x4.Identity);
        Assert.Null(DrawBatching.SplitReason(item, item));
        Assert.Equal("another mesh", DrawBatching.SplitReason(item, item with { Mesh = other }));
        Assert.Equal("other layers", DrawBatching.SplitReason(item, item with { LayerMask = 2 }));
    }

    [Fact]
    public void A_command_finds_the_image_by_draw_pass_target_or_texture()
    {
        var frame = Small(out _);
        Assert.Equal(6 - 1, FrameChoice.Find(frame, null, null, null, null).Draw.Index);
        Assert.Equal(4, FrameChoice.Find(frame, null, null, "shadow map 0", null).Draw.Index);
        Assert.Equal(0, FrameChoice.Find(frame, 0, null, null, null).Draw.Index);
        Assert.Equal(2, FrameChoice.Find(frame, null, "opaque", null, null).Draw.Index);
        Assert.Contains("Shadow 0, View, Opaque", Assert.Throws<ArgumentException>(() => FrameChoice.Find(frame, null, "Nope", null, null)).Message);
        Assert.Contains("Colour", Assert.Throws<ArgumentException>(() => FrameChoice.Find(frame, 1, null, "Depth", null)).Message);
        Assert.Throws<ArgumentException>(() => FrameChoice.Find(frame, 70, null, null, null));
    }

    [Fact]
    public void The_page_tells_the_browser_player_its_passes()
    {
        var frame = WebFrame.Read("""
            [{ "name": "Volumetric fog", "draws": [{ "kind": "Dispatch", "pipeline": "Vultured Web fog", "instances": 1, "triangles": 0, "indirect": false }] },
             { "name": "Scene", "draws": [{ "kind": "Draw", "pipeline": "Vultured Web mesh", "instances": 3, "triangles": 36, "indirect": false }] }]
            """, 320, 180);
        Assert.Equal(["Volumetric fog", "Scene"], frame.Passes.Select(pass => pass.Name));
        Assert.Equal((320, 180, 1, 36), (frame.Width, frame.Height, frame.DrawCalls, frame.Triangles));
        Assert.Equal(["fog", "mesh"], frame.Draws.Select(draw => draw.Pipeline));
        Assert.Null(frame.GpuMs);
    }

    [Fact]
    public void A_depth_picture_spreads_what_was_drawn_and_leaves_out_the_cleared_part()
    {
        float[] depth = [0.5f, 0.75f, 1, 1];
        var picture = new FramePicture("Depth", "D32Sfloat", 2, 2, true, MemoryMarshal.AsBytes<float>(depth).ToArray());

        var view = picture.View();

        Assert.Equal(new PictureView(PictureChannel.Rgb, 0.5f, 0.75f), view);
        Assert.Equal([0, 255, 255, 255], picture.ToRgba(view).Where((_, index) => index % 4 == 0).Select(value => (int)value));
    }

    [Fact]
    public void A_picture_shows_a_channel_a_range_and_encodes_light()
    {
        Half[] pixels = [(Half)0.5f, (Half)4, (Half)(-1), (Half)0.25f];
        var picture = new FramePicture("Bloom", "R16G16B16A16Sfloat", 1, 1, false, MemoryMarshal.AsBytes<Half>(pixels).ToArray());

        Assert.Equal([128, 255, 0, 255], picture.ToRgba(new()));
        Assert.Equal([64, 64, 64, 255], picture.ToRgba(new(PictureChannel.A)));
        Assert.Equal([128, 128, 128, 255], picture.ToRgba(new(PictureChannel.G, 0, 8)));
        Assert.True(picture.View().Gamma);
        Assert.Equal(188, picture.ToRgba(picture.View())[0]);
        Assert.False(picture.View(PictureChannel.G).Gamma);
        Assert.Equal((-1, 4), picture.Range(PictureChannel.Rgb));
        Assert.Equal(new PictureView(PictureChannel.Rgb, -1, 4, true), picture.Fit(new(PictureChannel.Rgb, 0, 9, true)));
    }
}

/// <summary>Captures of a game that runs.</summary>
public sealed class FrameDebuggerTests : GameTestProject
{
    /// <summary>Three cubes of one material and a sphere before a camera.</summary>
    private Workspace Scene(string? tests)
    {
        var project = Project(tests);
        project.Edit("Main", null, scene =>
        {
            var camera = scene.Root.Children.First(node => node.Components?.Camera is not null);
            foreach (var node in scene.Root.Children.ToArray())
                if (node != camera && node != scene.SunNode) scene.Root.Remove(node);
            camera.Transform.Position = new(0, 0, 8);
            camera.Transform.Rotation = Quaternion.Identity;
            camera.Behaviours.Clear();
            for (var x = -1; x <= 1; x++) Add("builtin:Cube", $"Box {x + 2}", x * 2);
            return Add("builtin:Sphere", "Ball", 0, 2);

            Node Add(string mesh, string name, float x, float y = 0) => scene.Root.Add(new Node(name)
            {
                Components = new() { MeshRenderer = new() { Mesh = mesh, Material = "builtin:Default" } }, Transform = { Position = new(x, y, 0) },
            });
        });
        return project;
    }

    [GraphicsFact]
    public async Task A_small_scene_gives_the_same_passes_and_draws_every_time()
    {
        var project = Scene(null);

        var first = (await Call(project, "frame_capture", new { frames = 5, output = "Captures/last.png", pass = "Opaque" })).GetProperty("frame");
        var second = (await Call(project, "frame_capture", new { frames = 5, output = "Captures/depth.png", pass = "Opaque", target = "Depth" })).GetProperty("frame");

        var passes = first.GetProperty("passes").EnumerateArray().ToArray();
        string[] order = ["Shadow 0", "Shadow 1", "Shadow 2", "Shadow 3", "Opaque", "Sky composite", "Bloom", "Tone map"];
        Assert.Equal(order, passes.Select(pass => pass.GetProperty("name").GetString()).Where(order.Contains));
        var draws = passes.Single(pass => pass.GetProperty("name").GetString() == "Opaque").GetProperty("draws").EnumerateArray().ToArray();
        Assert.Equal([("builtin:Cube", 3, 36), ("builtin:Sphere", 1, 1024)], draws.Select(draw =>
            (draw.GetProperty("mesh").GetString(), draw.GetProperty("instances").GetInt32(), draw.GetProperty("triangles").GetInt32())).Order());
        Assert.Equal(["Box 1", "Box 2", "Box 3"], draws.Single(draw => draw.GetProperty("instances").GetInt32() == 3).GetProperty("nodes").EnumerateArray()
            .Select(node => node.GetProperty("name").GetString()).Order());
        Assert.Equal("another mesh", draws[1].GetProperty("splitReason").GetString());
        Assert.Equal("Opaque", draws[1].GetProperty("state").GetProperty("blend").GetString());

        Assert.Equal(first.GetProperty("drawCalls").GetInt32(), second.GetProperty("drawCalls").GetInt32());
        Assert.Equal(Outline(first), Outline(second));

        // The ball and the boxes are near, and the sky was cleared to the far end.
        var picture = Picture.Load(Path.Combine(project.PathOnDisk, "Captures/depth.png"));
        Assert.Equal((first.GetProperty("width").GetInt32(), first.GetProperty("height").GetInt32()), (picture.Width, picture.Height));
        Assert.True(Red(picture, 0.5f, 0.5f) < 200, "The middle box is nearer than the sky.");
        Assert.Equal(255, Red(picture, 0.02f, 0.02f));

        // The state and textures belong to the draw that was shown, which differs only in how much is listed.
        static string[] Outline(JsonElement frame) => [.. frame.GetProperty("passes").EnumerateArray().Select(pass =>
            $"{pass.GetProperty("name")} {pass.GetProperty("drawCalls")} {pass.GetProperty("triangles")}")];
        static int Red(Picture picture, float x, float y) => picture.Rgba[((int)(y * picture.Height) * picture.Width + (int)(x * picture.Width)) * 4];
    }

    [GraphicsFact]
    public async Task An_image_of_an_earlier_draw_lacks_what_came_later()
    {
        var project = Scene(null);
        var frame = (await Call(project, "frame_capture", new { frames = 5 })).GetProperty("frame");
        var draws = frame.GetProperty("passes").EnumerateArray().Single(pass => pass.GetProperty("name").GetString() == "Opaque").GetProperty("draws").EnumerateArray()
            .Select(draw => draw.GetProperty("index").GetInt32()).ToArray();

        await Call(project, "frame_capture", new { frames = 5, output = "Captures/first.png", draw = draws[0], target = "Depth", min = 0, max = 1 });
        await Call(project, "frame_capture", new { frames = 5, output = "Captures/second.png", draw = draws[1], target = "Depth", min = 0, max = 1 });

        var (first, second) = (Covered("first"), Covered("second"));
        Assert.True(first > 0 && second > first * 1.2, $"{first} pixels after the first draw and {second} after the second.");
        var error = await Assert.ThrowsAsync<ArgumentException>(() => Call(project, "frame_capture", new { frames = 5, output = "Captures/none.png", target = "Nothing" }));
        Assert.Contains("There are Shadow map 0", error.Message);

        int Covered(string name)
        {
            var pixels = Picture.Load(Path.Combine(project.PathOnDisk, $"Captures/{name}.png")).Rgba;
            return Enumerable.Range(0, pixels.Length / 4).Count(pixel => pixels[pixel * 4] < 255);
        }
    }

    [GraphicsFact]
    public async Task A_script_reads_the_frame_it_changed()
    {
        var project = Scene("""
                [Test] public async Task Hidden_box_is_not_drawn()
                {
                    await Frames(5);
                    var before = (await App.CaptureFrame()).Find("Opaque");
                    Find("Box 2").Visible = false;
                    await Frames(2);
                    var frame = await App.CaptureFrame();
                    var after = frame.Find("Opaque");
                    Assert.Equal(4, before.AllDraws.Sum(draw => draw.Instances));
                    Assert.Equal(3, after.AllDraws.Sum(draw => draw.Instances));
                    Assert.Equal(before.Triangles - 12, after.Triangles);
                    Assert.False(frame.Draws.Any(draw => draw.Nodes.Contains(Find("Box 2"))));
                    Assert.Equal("builtin:Cube", after.AllDraws.First(draw => draw.Nodes.Contains(Find("Box 1"))).Mesh);
                }
            """);

        var test = Assert.Single((await GameTestRunner.Run(project, new(), CancellationToken.None)).Tests);

        Assert.True(test.Passed, test.Message);
    }
}
