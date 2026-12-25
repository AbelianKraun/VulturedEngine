using System.Numerics;
using ImGuiNET;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The shared fields under a mouse and a keyboard, in an ImGui context without a window.</summary>
[Collection("ImGui context")]
public sealed class InspectorWidgetTests : IDisposable
{
    private readonly nint _previous = ImGui.GetCurrentContext();
    private readonly nint _context = ImGui.CreateContext();

    public InspectorWidgetTests()
    {
        ImGui.SetCurrentContext(_context);
        var io = ImGui.GetIO();
        io.DisplaySize = new(1000, 1000);
        io.ConfigInputTrickleEventQueue = false;
        // The regular, semibold, mono and heading fonts of the editor.
        for (var font = 0; font < 4; font++) io.Fonts.AddFontDefault();
        io.Fonts.GetTexDataAsRGBA32(out IntPtr _, out _, out _);
    }

    public void Dispose()
    {
        ImGui.DestroyContext(_context);
        ImGui.SetCurrentContext(_previous);
    }

    private static void Frame(Action draw)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new(1000, 1000));
        ImGui.Begin("Inspector");
        draw();
        ImGui.End();
        ImGui.EndFrame();
    }

    /// <summary>Presses the left button on <paramref name="from"/>, moves by <paramref name="by"/> in ten frames and lets go.</summary>
    private static void Drag(Vector2 from, float by, Action draw)
    {
        var io = ImGui.GetIO();
        // Later than a double-click on the same place, which opens the field for typing.
        io.DeltaTime = 1;
        io.AddMousePosEvent(from.X, from.Y);
        Frame(draw);
        io.DeltaTime = 1 / 60f;
        io.AddMouseButtonEvent(0, true);
        Frame(draw);
        for (var step = 1; step <= 10; step++)
        {
            io.AddMousePosEvent(from.X + by * step / 10, from.Y);
            Frame(draw);
        }
        io.AddMouseButtonEvent(0, false);
        Frame(draw);
    }

    [Fact]
    public void A_rotation_field_goes_past_90_degrees_and_follows_a_rotation_set_elsewhere()
    {
        var (rotation, place) = (EditorWidgets.FromEulerDegrees(new(80, 0, 0)), Vector2.Zero);

        Drag(default, 0, Draw);
        Drag(place, 100, Draw);
        var written = EditorWidgets.FromEulerDegrees(new(80 + (100 - ImGui.GetIO().MouseDragThreshold) * 0.5f, 0, 0));
        Assert.InRange(MathF.Abs(Quaternion.Dot(rotation, written)), 0.9995f, 1.0001f);

        Assert.Equal(new(120, 0, 0), Kept(new(120, 0, 0)));
        rotation = EditorWidgets.FromEulerDegrees(new(10, 20, 30));
        var shown = EditorWidgets.ShownEuler(7, rotation);
        Assert.InRange((shown - new Vector3(10, 20, 30)).Length(), 0, 0.001f);

        void Draw()
        {
            EditorWidgets.RotationField("Rotation (°)", ref rotation);
            // The first of the three numbers, left in the value column.
            var (left, right) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            place = new(left.X + (right.X - left.X) / 6, (left.Y + right.Y) / 2);
        }

        static Vector3 Kept(Vector3 degrees)
        {
            EditorWidgets.KeepEuler(7, degrees);
            return EditorWidgets.ShownEuler(7, EditorWidgets.FromEulerDegrees(degrees));
        }
    }

    [Fact]
    public void A_number_typed_next_to_a_pitch_over_90_keeps_that_pitch_on_every_selected_object()
    {
        var nodes = new[] { new Node(), new Node() };
        foreach (var node in nodes) node.Transform.Rotation = EditorWidgets.FromEulerDegrees(new(120, 0, 0));
        TransformEditing.Change(nodes, TransformPart.Rotation, new(120, 10, 0), typed: true, before: new(120, 0, 0));
        foreach (var node in nodes) Assert.True(EditorWidgets.MakesRotation(new(120, 10, 0), node.Transform.Rotation));
    }

    [Fact]
    public void Two_drags_in_an_editor_that_writes_a_whole_value_are_two_undo_steps()
    {
        var scene = new Scene();
        var history = new EditHistory(scene);
        var (chance, least, places) = (1f, 1f, new Vector2[2]);

        Drag(places[0], 0, Draw);
        Drag(places[0], 100, Draw);
        Assert.NotEqual(1, chance);
        Assert.Single(history.Steps);
        Drag(places[1], 100, Draw);
        Assert.NotEqual(1, least);
        Assert.Equal(2, history.Steps.Count);
        Drag(places[1], -50, Draw);
        Assert.Equal(3, history.Steps.Count);

        void Draw()
        {
            var changed = EditorWidgets.DragFloat("Chance", ref chance, 0.02f);
            places[0] = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            changed |= EditorWidgets.DragFloat("Lasts at least (s)", ref least, 0.5f);
            places[1] = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            if (!changed) return;
            if (!EditorWidgets.ContinuesEdit()) history.EndGesture();
            var before = SceneEditState.Capture(scene);
            scene.Root.Transform.Position = new(chance, least, 0);
            history.Record("Change weather schedule", before, SceneEditState.Capture(scene), "Change weather schedule");
        }
    }
}
