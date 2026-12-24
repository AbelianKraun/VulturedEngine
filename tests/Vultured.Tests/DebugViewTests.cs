using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class DebugViewTests
{
    private sealed class Inspect(View corner) : Behaviour
    {
        private int _frames;

        public override void Start()
        {
            Scene.Rendering.DebugView = DebugView.Normals;
            Scene.Views.Add(corner);
        }

        public override void Update(Time time)
        {
            if (++_frames == 2) corner.DebugView = DebugView.Lit;
        }

        public override void Stop() => Scene.Rendering.DebugView = DebugView.Lit;
    }

    [Fact]
    public void A_script_shows_a_debug_view_in_the_scene_and_keeps_one_view_lit()
    {
        var scene = new Scene();
        var corner = new View(new Camera());
        using (var session = new ScriptSession(scene, null!, null!, null))
        {
            session.Add(scene.Root, new Inspect(corner));
            var time = new Time { FixedStep = 1f / 60f };
            Frame();
            Assert.Equal(DebugView.Normals, DebugViews.Resolve(null, null, scene.Rendering));
            Assert.Equal(DebugView.Normals, DebugViews.Resolve(null, corner, scene.Rendering));
            Frame();
            Assert.Equal(DebugView.Normals, DebugViews.Resolve(null, null, scene.Rendering));
            Assert.Equal(DebugView.Lit, DebugViews.Resolve(null, corner, scene.Rendering));
            // A run started for a capture wins over both.
            Assert.Equal(DebugView.Depth, DebugViews.Resolve(DebugView.Depth, corner, scene.Rendering));

            void Frame()
            {
                time.Advance(1.0 / 60);
                session.Update(time);
            }
        }
        Assert.Equal(DebugView.Lit, scene.Rendering.DebugView);
    }

    [Fact]
    public void A_scene_does_not_save_its_debug_view()
    {
        var scene = new Scene();
        scene.Rendering.DebugView = DebugView.Overdraw;
        Assert.Equal(DebugView.Lit, SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Rendering.DebugView);
    }

    [Theory]
    [InlineData("LitWireframe", DebugView.LitWireframe)]
    [InlineData("lit-wireframe", DebugView.LitWireframe)]
    [InlineData("lightcomplexity", DebugView.LightComplexity)]
    public void Names_ignore_case_and_dashes(string text, DebugView expected) => Assert.Equal(expected, DebugViews.Parse(text));

    [Theory]
    [InlineData("bump")]
    [InlineData("99")]
    public void An_unknown_name_lists_the_known_ones(string text) =>
        Assert.Contains("ShadowCascades", Assert.Throws<ArgumentException>(() => DebugViews.Parse(text)).Message);

    /// <summary>The shaders receive the enum as a number, so a value moved in one place must move in the others.</summary>
    [Theory]
    [InlineData("src/Vultured/Shaders/surface_lighting.glsl")]
    [InlineData("src/Vultured.Web/wwwroot/mesh.wgsl")]
    public void The_shaders_number_the_views_as_the_enum_does(string file)
    {
        var constants = Regex.Matches(File.ReadAllText(Path.Combine(Root(), file)), @"const (?:int )?DEBUG_(\w+) = (\d+);");
        Assert.True(constants.Count >= 8);
        foreach (Match constant in constants)
            Assert.Equal(int.Parse(constant.Groups[2].Value), (int)DebugViews.Parse(constant.Groups[1].Value));
        if (file.EndsWith(".wgsl", StringComparison.Ordinal))
            Assert.Equal(constants.Select(constant => DebugViews.Parse(constant.Groups[1].Value)).Order(),
                Enum.GetValues<DebugView>().Where(view => view != DebugView.Lit && view.ForBrowser() == view));
    }

    [Fact]
    public void The_command_line_asks_the_run_for_a_debug_view()
    {
        var flags = new Dictionary<string, string?> { ["--debug-view"] = "mip-level" };
        Assert.Equal(DebugView.MipLevel, LaunchOptions.Create("Game", flags, null).DebugView);
        Assert.Null(LaunchOptions.Create("Game", new Dictionary<string, string?>(), null).DebugView);
    }

    [Fact]
    public async Task The_scene_view_operation_changes_only_what_it_is_given()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-scene-view-");
        try
        {
            var project = new Workspace(folder.FullName);
            project.Initialize("View", demo: false);
            var camera = Guid.NewGuid();
            await Call(project, new { debugView = "normals", pinnedCamera = camera.ToString(), appView = true });
            await Call(project, new { previewWidth = 480 });
            Assert.Equal(new SceneViewState { DebugView = DebugView.Normals, PinnedCamera = camera, AppView = true, PreviewWidth = 480 },
                new SceneViewFile(project).Read());

            await Call(project, new { pinnedCamera = "" });
            Assert.Null(new SceneViewFile(project).Read().PinnedCamera);
            await Assert.ThrowsAsync<ArgumentException>(() => Call(project, new { debugView = "bump" }));
            await Assert.ThrowsAsync<ArgumentException>(() => Call(project, new { previewWidth = 5 }));
            Assert.Equal(DebugView.Normals, new SceneViewFile(project).Read().DebugView);
        }
        finally { folder.Delete(recursive: true); }

        static Task<object> Call(Workspace project, object arguments) =>
            new EditorTools(project).Execute("scene_view", JsonSerializer.SerializeToElement(arguments), CancellationToken.None);
    }

    [Fact]
    public void A_run_with_a_debug_view_neither_saves_it_nor_takes_over_the_saved_one()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-scene-view-");
        try
        {
            var file = new SceneViewFile(new Workspace(folder.FullName));
            file.Write(new() { DebugView = DebugView.Overdraw, AppView = true });
            Assert.Equal(new SceneViewState(), SceneViewState.AtStart(file, automated: true, null));
            Assert.Equal(DebugView.Overdraw, SceneViewState.AtStart(file, automated: false, null).DebugView);

            var state = SceneViewState.AtStart(file, automated: false, DebugView.Normals);
            Assert.Equal((DebugView.Normals, true), (state.DebugView, state.AppView));
            file.Save(state with { AppView = false }, DebugView.Normals);
            Assert.Equal(new SceneViewState { DebugView = DebugView.Overdraw }, file.Read());
            file.Save(state with { DebugView = DebugView.Depth }, null);
            Assert.Equal(DebugView.Depth, file.Read().DebugView);
        }
        finally { folder.Delete(recursive: true); }

        // Lit is a request like any other: the scene may show another view by itself.
        Assert.Equal(["--debug-view", "Lit"], RenderCapture.DebugViewArguments(DebugView.Lit));
        Assert.Empty(RenderCapture.DebugViewArguments(null));
    }

    [Fact]
    public void A_damaged_scene_view_file_gives_the_defaults()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-scene-view-");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "Library"));
            File.WriteAllText(Path.Combine(folder.FullName, "Library", "SceneView.json"), "{ \"debugView\": ");
            Assert.Equal(new SceneViewState(), new SceneViewFile(new Workspace(folder.FullName)).Read());
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void The_preview_shows_the_selected_camera_until_another_is_pinned()
    {
        var scene = new Scene();
        var first = scene.CreateCamera("First", Vector3.Zero, -Vector3.UnitZ, new CameraSettings { Main = true });
        var second = scene.CreateCamera("Second", Vector3.UnitX, Vector3.Zero, new CameraSettings());
        var other = scene.Root.Add(new Node("Other"));
        var state = new SceneViewState();
        Assert.Same(first, state.PreviewNode(scene.Root, first.Id));
        Assert.Null(state.PreviewNode(scene.Root, other.Id));

        var pinned = state with { PinnedCamera = second.Id };
        Assert.Same(second, pinned.PreviewNode(scene.Root, other.Id));
        Assert.Same(second, pinned.PreviewNode(scene.Root, first.Id));
        Assert.Null((pinned with { CameraPreview = false }).PreviewNode(scene.Root, first.Id));

        // Another scene, or a deleted camera, leaves the preview to the selection.
        second.Parent!.Remove(second);
        Assert.Same(first, pinned.PreviewNode(scene.Root, first.Id));
    }

    [Theory]
    [InlineData(320, 16f / 9, 1000, 800, 320, 180)]
    [InlineData(1600, 2, 1000, 800, 600, 300)]
    [InlineData(1600, 1, 1000, 500, 300, 300)]
    public void The_preview_keeps_the_cameras_proportions_and_leaves_room_for_the_scene(
        float width, float aspect, float viewWidth, float viewHeight, float expectedWidth, float expectedHeight) =>
        Assert.Equal(new Vector2(expectedWidth, expectedHeight),
            SceneViewState.PreviewSize(width, aspect, new Vector2(viewWidth, viewHeight)));

    private static string Root([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
