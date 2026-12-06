using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Xunit.Abstractions;

namespace Vultured.Tests;

public sealed class EditorHistoryTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(427)]
    [InlineData(2036)]
    public void Random_edits_round_trip_to_identical_json(int seed)
    {
        var random = new Random(seed);
        var scene = SceneEditing.NewScene(demo: true);
        var history = new EditHistory(scene);
        var snapshots = new List<string> { SceneSerializer.Save(scene) };
        for (var index = 0; index < 120; index++)
        {
            var before = SceneEditState.Capture(scene);
            var nodes = SceneEditing.Traverse(scene.Root).ToArray();
            var node = nodes[random.Next(1, nodes.Length)];
            switch (random.Next(9))
            {
                case 0:
                    node.Add(new Node($"Child {index}"));
                    break;
                case 1:
                    if (nodes.Length - SceneEditing.Traverse(node).Count() > 1) node.Parent!.Remove(node);
                    break;
                case 2:
                    var subtree = SceneEditing.Traverse(node).ToHashSet();
                    var parents = nodes.Where(candidate => !subtree.Contains(candidate)).ToArray();
                    SceneEditing.Reparent(scene, node.Id, parents[random.Next(parents.Length)].Id);
                    break;
                case 3:
                    node.Transform.Position = new(index, -index, 0.125f);
                    break;
                case 4:
                    node.Name = $"Obj {index} ☀";
                    node.Visible = !node.Visible;
                    break;
                case 5:
                    scene.Rendering.Fog.Density = index / 100f;
                    scene.LightUiTheme = !scene.LightUiTheme;
                    break;
                case 6:
                    node.Components = node.Components is null ? new() { Body = new() } : null;
                    break;
                case 7:
                    node.Tag = node.Tag is null ? "Prop" : null;
                    break;
                case 8:
                    scene.Landscape = scene.Landscape is null ? new() : scene.Landscape with
                    {
                        Brushes = [.. scene.Landscape.Brushes ?? [], new(1, new(index, 2), 3, 0.5f, 0.5f)],
                    };
                    break;
            }
            if (history.Record($"Edit {index}", before, SceneEditState.Capture(scene)))
                snapshots.Add(SceneSerializer.Save(scene));
        }

        for (var index = snapshots.Count - 1; index >= 0; index--) Check(index);
        for (var index = 0; index < snapshots.Count; index++) Check(index);
        for (var index = 0; index < 15; index++) Check(random.Next(snapshots.Count));

        void Check(int index)
        {
            history.Jump(index, scene, json => scene = Workspace.Decode(json));
            Assert.Equal(snapshots[index], SceneSerializer.Save(scene));
            Assert.Equal(index != 0, history.IsDirty);
        }
    }

    [Fact]
    public void History_keeps_only_small_diffs_in_a_large_scene()
    {
        var scene = new Scene();
        for (var index = 0; index < 5000; index++) scene.Root.Add(new Node($"Node {index}"));
        var history = new EditHistory(scene);
        var snapshotBytes = Encoding.Unicode.GetByteCount(SceneSerializer.Save(scene));
        var node = scene.Root.Children[2000];
        var before = SceneEditState.Capture(scene, [node]);
        node.Transform.Position = new(12, 0, 0);
        history.Record("Move Node 2000", before, SceneEditState.Capture(scene, [node]));
        var moveBytes = history.Bytes;

        before = SceneEditState.Capture(scene);
        node.Parent!.Remove(node);
        history.Record("Delete Node 2000", before, SceneEditState.Capture(scene));
        var deleteBytes = history.Bytes - moveBytes;
        output.WriteLine($"UTF-16 scene JSON: {snapshotBytes:N0} bytes. Estimated retained move: {moveBytes:N0} bytes. Delete: {deleteBytes:N0} bytes.");
        Assert.InRange(moveBytes, 1, snapshotBytes / 1000);
        Assert.InRange(deleteBytes, 1, snapshotBytes / 1000);
    }

    [Fact]
    public void Paint_appends_merge_without_copying_earlier_strokes_or_unrelated_fields()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Wall"));
        var stroke = new TextureStroke(Vector2.Zero, Vector2.One, 4, 0.5f, 0.5f, Vector4.One);
        node.Components = new() { Paint = new() { Strokes = Enumerable.Repeat(stroke, 500).ToArray() } };
        var saved = SceneSerializer.Save(scene);
        var history = new EditHistory(scene);
        for (var index = 1; index <= 3; index++)
        {
            var before = SceneEditState.Capture(scene, [node]);
            TexturePainting.Append(node, stroke with { Radius = 4 + index, Continue = true });
            history.Record("Paint texture on Wall", before, SceneEditState.Capture(scene, [node]), "stroke");
        }
        Assert.Single(history.Steps);
        Assert.InRange(history.Bytes, 1, saved.Length / 50);

        var fields = SceneEditState.Capture(scene, [node]);
        node.Tag = "Painted";
        var bytes = history.Bytes;
        history.Record("Set tag of Wall", fields, SceneEditState.Capture(scene, [node]));
        Assert.InRange(history.Bytes - bytes, 1, 1000);
        var edited = SceneSerializer.Save(scene);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(saved, SceneSerializer.Save(scene));
        history.Jump(2, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(edited, SceneSerializer.Save(scene));
    }

    [Fact]
    public void Removing_a_linked_subtree_round_trips_the_prefab_and_its_arc_reference()
    {
        var scene = new Scene();
        var source = new Node("Prefab");
        var instance = scene.Root.Add(new Node("Instance"));
        var endpoint = instance.Add(new Node("Endpoint"));
        instance.Prefab = new PrefabLink("Arc.prefab.json", SceneSerializer.SaveSubtree(source), new() { [source.Id] = instance.Id });
        var arc = scene.Root.Add(new Node("Discharge") { ElectricArc = new() { EndNode = endpoint.Id.ToString() } });
        scene.Root.Add(new Node("Overlay") { Transient = true });
        var saved = SceneSerializer.Save(scene);
        var history = new EditHistory(scene);
        var before = SceneEditState.Capture(scene);
        SceneEditing.Remove(scene, instance.Id);
        history.Record("Delete Instance", before, SceneEditState.Capture(scene));
        var edited = SceneSerializer.Save(scene);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(saved, SceneSerializer.Save(scene));
        Assert.Same(SceneEditing.Find(scene, endpoint.Id),
            ElectricArcState.ResolveNode(scene.Root, SceneEditing.Find(scene, arc.Id)!.ElectricArc!.EndNode!));
        Assert.Equal("Arc.prefab.json", scene.Root.Find("Instance")!.Prefab!.Asset);
        Assert.False(history.IsDirty);
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(edited, SceneSerializer.Save(scene));
        Assert.Null(ElectricArcState.ResolveNode(scene.Root, SceneEditing.Find(scene, arc.Id)!.ElectricArc!.EndNode!));
    }

    [Fact]
    public void Electric_arc_component_edit_can_be_undone_and_redone()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Discharge") { ElectricArc = new() });
        var history = new EditHistory(scene);
        var before = SceneEditState.Capture(scene);
        ComponentEditing.Find("electricArc").Set(node, new JsonObject
        {
            ["mode"] = "Path", ["pathStart"] = 0.25f, ["pathEnd"] = 0.75f, ["branchCount"] = 3,
        }, null!);
        var edited = node.ElectricArc;
        history.Record("Apply Electric arc to Discharge", before, SceneEditState.Capture(scene));
        Assert.Equal("Apply Electric arc to Discharge", Assert.Single(history.Steps).Name);

        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(new ElectricArcSettings(), SceneEditing.Find(scene, node.Id)!.ElectricArc);
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(edited, SceneEditing.Find(scene, node.Id)!.ElectricArc);
    }

    [Fact]
    public void A_gesture_merges_its_changes_and_preserves_a_save_in_the_middle()
    {
        var scene = new Scene();
        var cube = scene.Root.Add(new Node("Cube"));
        var history = new EditHistory(scene);
        Move(1, "position");
        Move(2, "position");
        Move(3, "position");
        Assert.Equal("Move Cube", Assert.Single(history.Steps).Name);
        history.MarkSaved(scene);
        Move(4, "position");
        Assert.Equal(2, history.Steps.Count);
        Assert.True(history.IsDirty);
        Assert.Throws<InvalidDataException>(() => history.Jump(1, scene, _ => throw new InvalidDataException()));
        Assert.Equal(2, history.Position);
        Assert.True(history.IsDirty);

        Go(1);
        Assert.False(history.IsDirty);
        Assert.Equal(3, scene.Root.Children[0].Transform.Position.X);
        Go(0);
        Assert.True(history.IsDirty);
        Go(2);
        Assert.True(history.IsDirty);
        Assert.Equal(4, scene.Root.Children[0].Transform.Position.X);

        void Move(float x, string key)
        {
            var before = SceneEditState.Capture(scene, [cube]);
            cube.Transform.Position = new(x, 0, 0);
            history.Record("Move Cube", before, SceneEditState.Capture(scene, [cube]), key);
        }

        void Go(int index) => history.Jump(index, scene, json => scene = Workspace.Decode(json));
    }

    [Fact]
    public void Returning_to_the_original_value_removes_the_gesture_and_a_new_edit_discards_redo()
    {
        var scene = new Scene();
        var history = new EditHistory(scene);
        Edit(1);
        Edit(0, "drag");
        Edit(1, "drag");
        Assert.Single(history.Steps);
        Edit(2, "drag");
        Assert.Equal(2, history.Steps.Count);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        var state = SceneEditState.Capture(scene);
        Assert.False(history.Record("No change", state, state));
        Assert.True(history.CanRedo);
        Edit(3);
        Assert.False(history.CanRedo);
        Assert.Single(history.Steps);

        void Edit(float x, string? gesture = null)
        {
            var before = SceneEditState.Capture(scene);
            scene.Root.Transform.Position = new(x, 0, 0);
            history.Record("Move root", before, SceneEditState.Capture(scene), gesture);
        }
    }

    [Theory]
    [InlineData(2, 1_000_000)]
    [InlineData(200, 1250)]
    [InlineData(200, 1)]
    public void Both_limits_bound_history_without_losing_saved_state_tracking(int steps, long bytes)
    {
        var scene = new Scene();
        var history = new EditHistory(scene, steps, bytes);
        for (var index = 1; index <= 5; index++) Edit(index);
        Assert.True(history.Trimmed);
        Assert.InRange(history.Steps.Count, 0, Math.Min(steps, 4));
        Assert.InRange(history.Bytes, 0, bytes);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.True(history.IsDirty);
        Assert.Equal(5 - history.Steps.Count, scene.Root.Transform.Position.X);
        Edit(0);
        Assert.False(history.IsDirty);

        void Edit(float x)
        {
            var before = SceneEditState.Capture(scene);
            scene.Root.Transform.Position = new(x, 0, 0);
            history.Record("Move root", before, SceneEditState.Capture(scene));
        }
    }

    [Fact]
    public void Lowering_limits_at_an_earlier_position_keeps_the_nearest_redo_step()
    {
        var scene = new Scene();
        var history = new EditHistory(scene);
        for (var index = 1; index <= 4; index++)
        {
            var before = SceneEditState.Capture(scene);
            scene.Root.Transform.Position = new(index, 0, 0);
            history.Record($"Move {index}", before, SceneEditState.Capture(scene));
        }
        history.Jump(2, scene, json => scene = Workspace.Decode(json));
        history.MarkSaved(scene);
        history.SetLimits(1, EditHistory.DefaultByteBudget);
        Assert.Equal(0, history.Position);
        Assert.Equal("Move 3", Assert.Single(history.Steps).Name);
        Assert.False(history.IsDirty);
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(3, scene.Root.Transform.Position.X);
        Assert.True(history.IsDirty);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.False(history.IsDirty);
    }
}
