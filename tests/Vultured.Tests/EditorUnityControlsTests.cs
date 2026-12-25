using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The Unity-style shortcut map and Scene View navigation.</summary>
public sealed class EditorUnityControlsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-unity-controls-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Default_shortcuts_are_unitys_and_every_command_has_one_distinct_binding()
    {
        var preferences = new EditorPreferences();
        var expected = new Dictionary<EditorCommand, EditorShortcut>
        {
            [EditorCommand.ViewTool] = new(ImGuiKey.Q),
            [EditorCommand.MoveTool] = new(ImGuiKey.W),
            [EditorCommand.RotateTool] = new(ImGuiKey.E),
            [EditorCommand.ScaleTool] = new(ImGuiKey.R),
            [EditorCommand.RectTool] = new(ImGuiKey.T),
            [EditorCommand.TransformTool] = new(ImGuiKey.Y),
            [EditorCommand.Focus] = new(ImGuiKey.F),
            [EditorCommand.FollowSelection] = new(ImGuiKey.F, Shift: true),
            [EditorCommand.TogglePivot] = new(ImGuiKey.Z),
            [EditorCommand.ToggleSpace] = new(ImGuiKey.X),
            [EditorCommand.Duplicate] = new(ImGuiKey.D, Ctrl: true),
            [EditorCommand.NewEmpty] = new(ImGuiKey.N, Ctrl: true, Shift: true),
            [EditorCommand.ToggleActive] = new(ImGuiKey.A, Shift: true, Alt: true),
            [EditorCommand.PlayStop] = new(ImGuiKey.P, Ctrl: true),
            [EditorCommand.PauseResume] = new(ImGuiKey.P, Ctrl: true, Shift: true),
            [EditorCommand.Step] = new(ImGuiKey.P, Ctrl: true, Alt: true),
            [EditorCommand.AlignWithView] = new(ImGuiKey.F, Ctrl: true, Shift: true),
            [EditorCommand.MoveToView] = new(ImGuiKey.F, Ctrl: true, Alt: true),
            [EditorCommand.SnapToGrid] = new(ImGuiKey.Backslash, Ctrl: true),
            [EditorCommand.Delete] = new(ImGuiKey.Delete),
            [EditorCommand.Rename] = new(ImGuiKey.F2),
            [EditorCommand.Save] = new(ImGuiKey.S, Ctrl: true),
            [EditorCommand.Undo] = new(ImGuiKey.Z, Ctrl: true),
            [EditorCommand.Redo] = new(ImGuiKey.Y, Ctrl: true),
            [EditorCommand.VertexSnap] = new(ImGuiKey.V),
        };
        foreach (var (command, shortcut) in expected) Assert.Equal(shortcut, preferences.Shortcut(command));

        Assert.Equal(Enum.GetValues<EditorCommand>().Order(), EditorCommands.All.Select(info => info.Command).Order());
        var bindings = Enum.GetValues<EditorCommand>().Select(preferences.Shortcut).ToArray();
        Assert.Equal(bindings.Length, bindings.Distinct().Count());
        Assert.Equal(CommandScope.Scene, EditorCommands.Info(EditorCommand.MoveTool).Scope);
        Assert.Equal(CommandScope.Global, EditorCommands.Info(EditorCommand.Save).Scope);
        Assert.Equal("Ctrl+\\", preferences.Shortcut(EditorCommand.SnapToGrid).ToString());
    }

    [Fact]
    public void Workspace_actions_are_searchable_by_name_and_shortcut()
    {
        var preferences = new EditorPreferences();
        foreach (var (name, shortcut) in new[]
        {
            ("Find in hierarchy", "Ctrl+F"), ("Find assets", "Ctrl+L"), ("Show inspector", "Ctrl+I"),
            ("New scene", "Ctrl+N"), ("Save all scenes", "Ctrl+Shift+S"),
            ("Preferences", "Ctrl+,"), ("Show console", "Ctrl+Shift+C"), ("Build settings", "Ctrl+Shift+B"),
        })
        {
            var command = Assert.Single(EditorCommands.Search(name, preferences));
            Assert.Equal(CommandScope.Global, command.Scope);
            Assert.Contains(command, EditorCommands.Search(shortcut, preferences));
            Assert.True(EditorShortcut.IsSupported(command.Default.Key));
        }
    }

    [Fact]
    public void Search_uses_the_project_shortcuts_and_matches_words_in_any_order()
    {
        var preferences = new EditorPreferences();
        Assert.Equal("Ctrl+K", preferences.Shortcut(EditorCommand.FindCommands).ToString());
        Assert.True(preferences.Bind(EditorCommand.MoveToView, new(ImGuiKey.F9)));
        Assert.Equal(EditorCommand.MoveToView, Assert.Single(EditorCommands.Search("VIEW   mov", preferences)).Command);
        Assert.Equal(EditorCommand.MoveToView, Assert.Single(EditorCommands.Search("f9", preferences)).Command);
        Assert.Empty(EditorCommands.Search("Ctrl+Alt+F", preferences));
        Assert.DoesNotContain(EditorCommands.Search("", preferences),
            item => item.Command is EditorCommand.FindCommands or EditorCommand.VertexSnap or EditorCommand.ReleaseCursor);
    }

    [Fact]
    public void Command_search_keeps_an_existing_Ctrl_K_binding()
    {
        var path = Path.Combine(_directory, EditorPreferences.FileName);
        var old = new EditorPreferences { ShortcutsVersion = 2 };
        old.Shortcuts[EditorCommand.Save] = new(ImGuiKey.K, Ctrl: true);
        old.Shortcuts[EditorCommand.Copy] = new(ImGuiKey.G, Ctrl: true, Shift: true);
        old.Shortcuts[EditorCommand.Duplicate] = new(ImGuiKey.F, Ctrl: true);
        old.Shortcuts[EditorCommand.Rename] = new(ImGuiKey.I, Ctrl: true);
        old.Shortcuts[EditorCommand.Paste] = new(ImGuiKey.S, Ctrl: true, Shift: true);
        old.Save(path);

        var loaded = EditorPreferences.Read(path);
        Assert.Equal("Ctrl+K", loaded.Shortcut(EditorCommand.Save).ToString());
        Assert.Equal("Ctrl+Shift+K", loaded.Shortcut(EditorCommand.FindCommands).ToString());
        Assert.Equal("Ctrl+Shift+G", loaded.Shortcut(EditorCommand.Copy).ToString());
        Assert.Equal("Ctrl+F", loaded.Shortcut(EditorCommand.Duplicate).ToString());
        Assert.Equal("Ctrl+I", loaded.Shortcut(EditorCommand.Rename).ToString());
        Assert.Equal("Ctrl+Shift+I", loaded.Shortcut(EditorCommand.ShowInspector).ToString());
        Assert.Equal("Ctrl+Shift+S", loaded.Shortcut(EditorCommand.Paste).ToString());
        Assert.Equal("Ctrl+Alt+G", loaded.Shortcut(EditorCommand.Group).ToString());
        loaded.Save(path);
        var restored = EditorPreferences.Read(path);
        var bindings = EditorCommands.All.Select(item => restored.Shortcut(item.Command)).ToArray();
        Assert.Equal(bindings.Length, bindings.Distinct().Count());
    }

    [Fact]
    public void Preferences_saved_before_shortcut_versions_give_unitys_keys_back_and_keep_other_custom_bindings()
    {
        var path = Path.Combine(_directory, EditorPreferences.FileName);
        var custom = new EditorShortcut(ImGuiKey.W, Ctrl: true, Shift: true);
        var old = new EditorPreferences
        {
            Shortcuts =
            {
                [EditorCommand.Grid] = new(ImGuiKey.Q), // now the View tool
                [EditorCommand.Copy] = new(ImGuiKey.G, Ctrl: true), // now Parent to active
                [EditorCommand.Save] = custom, // free: kept
                [EditorCommand.PlayStop] = new(ImGuiKey.F5), // the old default, now a free custom key: kept
            },
        };
        old.Save(path);
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.True(json.Remove("shortcutsVersion"));
        File.WriteAllText(path, json.ToJsonString());

        var migrated = EditorPreferences.Read(path);

        Assert.Equal(EditorCommands.ShortcutsVersion, migrated.ShortcutsVersion);
        Assert.Equal(new EditorShortcut(ImGuiKey.Q), migrated.Shortcut(EditorCommand.ViewTool));
        Assert.Equal(new EditorShortcut(ImGuiKey.G), migrated.Shortcut(EditorCommand.Grid));
        Assert.Equal(new EditorShortcut(ImGuiKey.C, Ctrl: true), migrated.Shortcut(EditorCommand.Copy));
        Assert.Equal(new EditorShortcut(ImGuiKey.G, Ctrl: true), migrated.Shortcut(EditorCommand.Parent));
        Assert.Equal(custom, migrated.Shortcut(EditorCommand.Save));
        Assert.Equal(new EditorShortcut(ImGuiKey.F5), migrated.Shortcut(EditorCommand.PlayStop));
        var bindings = Enum.GetValues<EditorCommand>().Select(migrated.Shortcut).ToArray();
        Assert.Equal(bindings.Length, bindings.Distinct().Count());

        // A file already at the current version is read as saved, and the migration does not run twice.
        migrated.Save(path);
        Assert.Equal(custom, EditorPreferences.Read(path).Shortcut(EditorCommand.Save));
        Assert.Equal(EditorCommands.ShortcutsVersion, EditorPreferences.Read(path).ShortcutsVersion);
    }

    [Fact]
    public void Snap_increments_round_trip_and_invalid_values_fall_back()
    {
        var path = Path.Combine(_directory, EditorPreferences.FileName);
        new EditorPreferences { SnapMove = 0.25f, SnapRotate = 45, SnapScale = 0.5f, SnapAlignToNormal = true }.Save(path);
        var read = EditorPreferences.Read(path);
        Assert.Equal((0.25f, 45f, 0.5f, true), (read.SnapMove, read.SnapRotate, read.SnapScale, read.SnapAlignToNormal));

        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["snapMove"] = -3;
        File.WriteAllText(path, json.ToJsonString());
        Assert.Equal(0.001f, EditorPreferences.Read(path).SnapMove);
    }

    [Fact]
    public void Orbit_turns_around_the_pivot_at_the_same_distance_and_keeps_looking_at_it()
    {
        var camera = new Camera { Position = new(0, 2, 10) };
        var pivot = new Vector3(0, 2, 0);
        camera.LookAt(pivot);

        SceneNavigation.Orbit(camera, pivot, new Vector2(MathF.PI / 2 / SceneNavigation.OrbitPerPixel, 0));

        Assert.Equal(10, Vector3.Distance(camera.Position, pivot), 3);
        Near(Vector3.Normalize(pivot - camera.Position), camera.Forward);
        // A quarter turn to the right moves the camera from +Z to -X of the pivot.
        Near(new Vector3(-10, 2, 0), camera.Position);
    }

    [Fact]
    public void Orbit_leaves_an_axis_view_from_the_direction_it_showed()
    {
        var camera = new Camera { Position = new(0, 0, 8) };
        SceneViewPose.Align(camera, Vector3.UnitX, Vector3.Zero);
        SceneNavigation.Orbit(camera, Vector3.Zero, Vector2.Zero);
        Assert.Null(camera.ViewBasis);
        Near(-Vector3.UnitX, camera.Forward);
        Near(new Vector3(8, 0, 0), camera.Position);
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void Pan_keeps_the_pivot_under_the_cursor(ProjectionMode projection)
    {
        var size = new Vector2(800, 600);
        var camera = new Camera { Position = new(1, 3, 7), Projection = projection, OrthographicSize = 4 };
        var pivot = new Vector3(-1, 0, 0);
        camera.LookAt(pivot);
        var before = camera.WorldToScreenPoint(pivot, size).Position;
        var pixels = new Vector2(120, -45);

        var offset = SceneNavigation.PanOffset(camera, pivot, pixels, size.Y);
        camera.Position += offset;

        // The world point that was at the pivot moved on screen with the cursor; the moved pivot stays at the centre.
        Near2(before + pixels, camera.WorldToScreenPoint(pivot, size).Position);
        Near2(before, camera.WorldToScreenPoint(pivot + offset, size).Position);
    }

    [Fact]
    public void Wheel_zoom_moves_toward_the_pivot_by_a_fixed_fraction_and_stops_short_of_it()
    {
        var camera = new Camera { Position = new(0, 0, 10) };
        SceneNavigation.Zoom(camera, Vector3.Zero, 1);
        Near(new Vector3(0, 0, 10 * SceneNavigation.ZoomPerNotch), camera.Position);
        SceneNavigation.Zoom(camera, Vector3.Zero, -1);
        Near(new Vector3(0, 0, 10), camera.Position);
        SceneNavigation.Zoom(camera, Vector3.Zero, 500);
        Assert.Equal(SceneNavigation.MinimumDistance, camera.Position.Z, 4);

        var ortho = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 10 };
        SceneNavigation.Zoom(ortho, Vector3.Zero, 2);
        Assert.Equal(10 * SceneNavigation.ZoomPerNotch * SceneNavigation.ZoomPerNotch, ortho.OrthographicSize, 4);
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(400, 900)]
    public void Frame_fits_the_whole_box_in_the_view_and_returns_its_centre_as_the_pivot(int width, int height)
    {
        var size = new Vector2(width, height);
        var camera = new Camera { Position = new(30, 40, 50) };
        camera.LookAt(Vector3.Zero);
        var box = new Aabb(new Vector3(4, 0, -2), new Vector3(10, 3, 2));

        var pivot = SceneNavigation.Frame(camera, box, size);

        Near(box.Center, pivot);
        Near(Vector3.Normalize(box.Center - camera.Position), camera.Forward);
        for (var corner = 0; corner < 8; corner++)
        {
            var point = new Vector3(corner & 1, (corner >> 1) & 1, corner >> 2) * box.Size + box.Min;
            var screen = camera.WorldToScreenPoint(point, size);
            Assert.True(screen.InDepthRange);
            Assert.InRange(screen.Position.X, 0, width);
            Assert.InRange(screen.Position.Y, 0, height);
        }
    }

    [Fact]
    public void Framing_and_zooming_out_keep_a_large_object_in_front_of_the_far_plane()
    {
        var size = new Vector2(1280, 720);
        var game = new Camera { Near = 0.3f, Far = 100 };
        var camera = new Camera { Position = new(0, 5, 10), Far = game.Far };
        camera.LookAt(Vector3.Zero);
        var ground = new Aabb(new Vector3(-1000, 0, -1000), new Vector3(1000, 0, 1000));

        var pivot = SceneNavigation.Frame(camera, ground, size);
        SceneNavigation.FitClipPlanes(camera, pivot, game);
        AllVisible();
        SceneNavigation.Zoom(camera, pivot, -10);
        SceneNavigation.FitClipPlanes(camera, pivot, game);
        AllVisible();
        Assert.Equal(0.1f, camera.Near);

        // An orthographic view stays where it is and shows more.
        var flat = new Camera { Position = new(0, 5, 10), Projection = ProjectionMode.Orthographic };
        flat.LookAt(Vector3.Zero);
        SceneNavigation.Zoom(flat, Vector3.Zero, -40);
        SceneNavigation.FitClipPlanes(flat, Vector3.Zero, game);
        Assert.True(flat.Far > 2 * flat.OrthographicSize);

        // A game that sees farther than that keeps its reach.
        SceneNavigation.FitClipPlanes(flat, Vector3.Zero, new Camera { Far = 50000 });
        Assert.Equal(50000, flat.Far);

        void AllVisible()
        {
            for (var corner = 0; corner < 4; corner++)
                Assert.True(camera.WorldToScreenPoint(new((corner & 1) * 2000 - 1000, 0, (corner >> 1) * 2000 - 1000), size).InDepthRange);
        }
    }

    [Fact]
    public void Arrow_keys_move_on_the_ground_along_the_heading_and_toward_the_top_of_a_top_view()
    {
        var camera = new Camera { Position = new(0, 5, 5) };
        camera.LookAt(Vector3.Zero);
        Near(-Vector3.UnitZ, SceneNavigation.PlaneDirection(camera, Vector2.UnitY));
        Near(Vector3.UnitX, SceneNavigation.PlaneDirection(camera, Vector2.UnitX));
        Near(Vector3.Zero, SceneNavigation.PlaneDirection(camera, Vector2.Zero));

        SceneViewPose.Align(camera, Vector3.UnitY, Vector3.Zero);
        Near(-Vector3.UnitZ, SceneNavigation.PlaneDirection(camera, Vector2.UnitY));
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"Expected {expected}, got {actual}");

    private static void Near2(Vector2 expected, Vector2 actual) =>
        Assert.True(Vector2.Distance(expected, actual) < 0.05f, $"Expected {expected}, got {actual}");
}
