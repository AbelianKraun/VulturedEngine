using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorHierarchyTests
{
    private static (Scene Scene, Node Rig, Node Joint, Node Rider, Node Anchor) Rig()
    {
        var scene = new Scene();
        var anchor = scene.Root.Add(new Node("Anchor") { Components = new() { Body = new() } });
        var rig = scene.Root.Insert(0, new Node("Rig")
        {
            Visible = false, LayerMask = 6,
            Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", Material = "builtin:Default" }, Body = new() { Motion = BodyMotion.Dynamic, Mass = 3 }, Path = new() { Width = 2 } },
        });
        rig.Behaviours.Add("App.Spin");
        rig.Transform.Position = new(1, 2, 3);
        rig.Transform.Scale = new(2, 2, 2);
        var joint = rig.Add(new Node("Joint")
        {
            Components = new() { Joint = new() { BodyA = rig.Id.ToString(), BodyB = anchor.Id.ToString(), Kind = JointKind.Hinge } },
        });
        var rider = joint.Add(new Node("Rider") { Components = new() { Follower = new() { PathNode = rig.Id.ToString(), Speed = 4 } } });
        return (scene, rig, joint, rider, anchor);
    }

    private static string[] Names(Node node) => [.. SceneEditing.Traverse(node).Select(n => n.Name)];

    [Fact]
    public void Duplicate_places_a_deep_copy_with_fresh_ids_right_after_the_original()
    {
        var (scene, rig, joint, _, _) = Rig();
        var before = SceneEditing.Traverse(scene.Root).Select(node => node.Id).ToHashSet();

        var copy = NodeClipboard.Duplicate(scene, rig.Id);

        Assert.Equal(["Rig", "Rig (1)", "Anchor"], scene.Root.Children.Select(node => node.Name));
        Assert.Equal(["Rig (1)", "Joint", "Rider"], Names(copy));
        Assert.All(SceneEditing.Traverse(copy), node => Assert.DoesNotContain(node.Id, before));
        Assert.Equal(new Vector3(1, 2, 3), copy.Transform.Position);
        Assert.Equal(new Vector3(2, 2, 2), copy.Transform.Scale);
        Assert.Equal(("builtin:Cube", "builtin:Default", false, 6u),
            (copy.Components!.MeshRenderer!.Mesh, copy.Components.MeshRenderer.Material, copy.Visible, copy.LayerMask));
        Assert.Equal(["App.Spin"], copy.Behaviours);
        Assert.Equal(rig.Components!.Body, copy.Components!.Body);
        Assert.Equal(2, copy.Components.Path!.Width);
        Assert.Equal(["Rig", "Joint", "Rider"], Names(rig));
        Assert.Equal(rig.Id.ToString(), joint.Components!.Joint!.BodyA);
    }

    [Fact]
    public void Duplicate_remaps_references_inside_the_copy_and_keeps_those_outside()
    {
        var (scene, rig, _, _, anchor) = Rig();

        var copy = NodeClipboard.Duplicate(scene, rig.Id);

        var joint = copy.Children[0];
        var rider = joint.Children[0];
        Assert.Equal(copy.Id.ToString(), joint.Components!.Joint!.BodyA);
        Assert.Equal(anchor.Id.ToString(), joint.Components.Joint.BodyB);
        Assert.Equal(JointKind.Hinge, joint.Components.Joint.Kind);
        Assert.Equal(copy.Id.ToString(), rider.Components!.Follower!.PathNode);
        Assert.Equal(4, rider.Components.Follower.Speed);
    }

    [Fact]
    public void Duplicating_a_numbered_copy_takes_the_next_free_number()
    {
        var (scene, rig, _, _, _) = Rig();
        var first = NodeClipboard.Duplicate(scene, rig.Id);

        var second = NodeClipboard.Duplicate(scene, first.Id);

        Assert.Equal("Rig (2)", second.Name);
        Assert.Equal(["Rig", "Rig (1)", "Rig (2)", "Anchor"], scene.Root.Children.Select(node => node.Name));
        Assert.Throws<InvalidOperationException>(() => NodeClipboard.Duplicate(scene, scene.Root.Id));
    }

    [Fact]
    public void Copy_and_paste_round_trips_a_subtree_into_another_scene_with_new_ids_each_time()
    {
        var (scene, rig, _, _, _) = Rig();
        var target = new Scene();
        var parent = target.Root.Add(new Node("Holder"));

        var json = NodeClipboard.Copy(scene, rig.Id);
        var first = NodeClipboard.Paste(target, parent.Id, NodeClipboard.Read(json)!);
        var second = NodeClipboard.Paste(target, parent.Id, NodeClipboard.Read(json)!);

        Assert.Equal(["Rig", "Rig (1)"], parent.Children.Select(node => node.Name));
        Assert.Equal(["Rig", "Joint", "Rider"], Names(first));
        Assert.Equal(first.Id.ToString(), first.Children[0].Components!.Joint!.BodyA);
        Assert.Equal(second.Id.ToString(), second.Children[0].Children[0].Components!.Follower!.PathNode);
        var ids = SceneEditing.Traverse(target.Root).Select(node => node.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.DoesNotContain(rig.Id, ids);
        Assert.Same(target.Root, NodeClipboard.Paste(target, null, NodeClipboard.Read(json)!).Parent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("{}")]
    [InlineData("""{"version":2,"root":{"name":"Root","children":[]}}""")]
    [InlineData("""{"version":2,"root":{"name":"Root","children":[{"name":"A"},{"name":"B"}]}}""")]
    public void Reading_text_that_is_not_one_copied_node_gives_null(string? text) => Assert.Null(NodeClipboard.Read(text));

    [Fact]
    public void Copying_the_root_is_refused()
    {
        var scene = new Scene();
        Assert.Throws<InvalidOperationException>(() => NodeClipboard.Copy(scene, scene.Root.Id));
    }

    [Fact]
    public void Grouping_siblings_preserves_pose_order_names_and_undo()
    {
        var (scene, rig, _, rider, anchor) = Rig();
        scene.Root.Transform.Scale = new(3, 0, -2);
        var prior = scene.Root.Insert(0, new Node("Group"));
        var other = scene.Root.Insert(2, new Node("Other"));
        var original = SceneSerializer.Save(scene);
        var history = new EditHistory(scene);
        var before = SceneEditState.Capture(scene);
        var pose = rider.WorldMatrix;
        var anchorPose = anchor.WorldMatrix;

        var group = EditorSelection.GroupSiblings([anchor, rig]);

        Assert.Equal("Group (1)", group.Name);
        Assert.Equal([prior, group, other], scene.Root.Children);
        Assert.Equal([rig, anchor], group.Children);
        Assert.Equal(new Vector3(.5f, 1, 1.5f), group.Transform.Position);
        Assert.Equal(pose, rider.WorldMatrix);
        Assert.Equal(anchorPose, anchor.WorldMatrix);
        Assert.True(history.Record("Group", before, SceneEditState.Capture(scene)));
        var grouped = SceneSerializer.Save(scene);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(original, SceneSerializer.Save(scene));
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(grouped, SceneSerializer.Save(scene));
    }

    [Fact]
    public void Grouping_mixed_parents_is_rejected_before_any_node_moves()
    {
        var (scene, rig, _, rider, anchor) = Rig();
        var original = SceneSerializer.Save(scene);
        Assert.Throws<InvalidOperationException>(() => EditorSelection.GroupSiblings([rider, anchor]));
        Assert.Throws<InvalidOperationException>(() => EditorSelection.GroupSiblings([scene.Root, rig]));
        Assert.Throws<InvalidOperationException>(() => EditorSelection.GroupSiblings([rig]));
        Assert.Equal(original, SceneSerializer.Save(scene));
    }

    [Fact]
    public void Rename_is_one_undo_step_and_redo_reapplies_it()
    {
        var (scene, rig, _, _, _) = Rig();
        var saved = SceneSerializer.Save(scene);
        var history = new EditHistory(scene);
        var before = SceneEditState.Capture(scene, [rig]);

        SceneEditing.Update(scene, rig.Id, name: "  Platform ");
        var renamed = SceneSerializer.Save(scene);
        Assert.True(history.Record("Rename Rig", before, SceneEditState.Capture(scene, [rig])));
        Assert.True(history.IsDirty);
        Assert.Equal("Platform", rig.Name);

        var restored = scene;
        history.Jump(0, scene, json => restored = Workspace.Decode(json));
        Assert.Equal(saved, SceneSerializer.Save(restored));
        Assert.Equal("Rig", SceneEditing.Find(restored, rig.Id).Name);
        Assert.False(history.CanUndo);
        Assert.False(history.IsDirty);

        history.Jump(1, restored, json => restored = Workspace.Decode(json));
        Assert.Equal(renamed, SceneSerializer.Save(restored));
        Assert.Equal("Platform", SceneEditing.Find(restored, rig.Id).Name);
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void Search_shows_case_insensitive_matches_with_their_ancestors()
    {
        var scene = new Scene();
        var level = scene.Root.Add(new Node("Level"));
        var player = level.Add(new Node("Player"));
        var enemy = level.Add(new Node("Enemy"));
        var gun = enemy.Add(new Node("Laser GUN"));
        var light = scene.Root.Add(new Node("Light"));

        var filter = HierarchyFilter.Create(scene.Root, " gun ")!;

        Assert.Equal([gun.Id], filter.Matches);
        Assert.Equal(new HashSet<Guid> { scene.Root.Id, level.Id, enemy.Id, gun.Id }, filter.Shown);
        Assert.DoesNotContain(player.Id, filter.Shown);
        Assert.DoesNotContain(light.Id, filter.Shown);
        Assert.Equal(new HashSet<Guid> { level.Id, player.Id, gun.Id, light.Id }, HierarchyFilter.Create(scene.Root, "L")!.Matches);
        Assert.Empty(HierarchyFilter.Create(scene.Root, "missing")!.Shown);
        Assert.Null(HierarchyFilter.Create(scene.Root, "  "));
    }

    [Fact]
    public void The_rows_follow_the_open_nodes_and_a_search_does_not_change_them()
    {
        var scene = new Scene();
        var level = scene.Root.Add(new Node("Level"));
        var enemy = level.Add(new Node("Enemy"));
        var gun = enemy.Add(new Node("Gun"));
        level.Add(new Node("Preview") { Transient = true });
        var light = scene.Root.Add(new Node("Light"));
        var rows = new HierarchyRows(_ => new HashSet<Guid>());

        Assert.Equal([(scene.Root, 0), (level, 1), (light, 1)], Shown(null));
        rows.Open(level, true);
        Assert.Equal([(scene.Root, 0), (level, 1), (enemy, 2), (light, 1)], Shown(null));
        Assert.Equal([(scene.Root, 0), (level, 1), (enemy, 2), (gun, 3)], Shown(HierarchyFilter.Create(scene.Root, "gun")));
        Assert.False(rows.IsOpen(enemy));
        rows.Open(scene.Root, false);
        Assert.Equal([(scene.Root, 0)], Shown(null));

        (Node, int)[] Shown(HierarchyFilter? filter) => [.. rows.Update(scene.Root, filter).Select(row => (row.Node, row.Depth))];
    }

    [Fact]
    public void The_nodes_of_a_preview_are_looked_up_again_after_an_edit_or_in_another_scene()
    {
        var scene = new Scene();
        var label = scene.Root.Add(new Node("Label") { Components = new() { Widget = new() } });
        var tests = 0;
        var widgets = new SceneNodeList(node => { tests++; return node.Components?.Widget is not null; });
        Assert.Equal([label], widgets.Of(scene, 1));
        var before = tests;
        Assert.Equal([label], widgets.Of(scene, 1));
        Assert.Equal(before, tests);
        label.Components = null;
        Assert.Empty(widgets.Of(scene, 2));
        label.Components = new() { Widget = new() };
        Assert.Equal([label], widgets.Of(scene, null));
        Assert.Empty(widgets.Of(new Scene(), 2));
    }

    [Fact]
    public void A_node_lookup_follows_renames_moves_and_another_scene()
    {
        var scene = new Scene();
        var lamp = scene.Root.Add(new Node("Lamp"));
        var lookup = new NodeLookup();
        Assert.Same(lamp, lookup.Find(scene.Root, lamp.Id.ToString()));
        scene.Root.Add(new Node("Room")).Add(lamp);
        Assert.Same(lamp, lookup.Find(scene.Root, lamp.Id));
        lamp.Parent!.Remove(lamp);
        Assert.Null(lookup.Find(scene.Root, lamp.Id));
        var other = new Scene();
        other.Root.Add(lamp);
        Assert.Same(lamp, lookup.Find(other.Root, lamp.Id));
        Assert.Null(lookup.Find(scene.Root, "not an id"));
    }

    [Fact]
    public void Dragging_a_selected_object_moves_the_whole_selection_and_never_into_itself()
    {
        var scene = new Scene();
        var (table, cup, lamp, room) = (scene.Root.Add(new Node("Table")), new Node("Cup"), scene.Root.Add(new Node("Lamp")), scene.Root.Add(new Node("Room")));
        table.Add(cup);
        var selected = new HashSet<Guid> { table.Id, cup.Id, lamp.Id };

        Assert.Equal([table, lamp], EditorSelection.Dropped(scene, selected, lamp.Id, room));
        Assert.Equal([room], EditorSelection.Dropped(scene, selected, room.Id, table));
        Assert.Empty(EditorSelection.Dropped(scene, selected, lamp.Id, cup));
        Assert.Empty(EditorSelection.Dropped(scene, new HashSet<Guid>(), table.Id, cup));
    }

    [Fact]
    public void Search_by_component_script_or_tag_keeps_context_but_selects_only_matches()
    {
        var (scene, rig, joint, rider, _) = Rig();
        rider.Tag = "Player One";
        joint.Add(new Node("Player") { Tag = "Player", Transient = true });
        Assert.Equal([rig.Id], HierarchyFilter.Create(scene.Root, " t:MeSH Renderer ")!.Matches);
        Assert.Equal([rig.Id], HierarchyFilter.Create(scene.Root, "T:spin")!.Matches);
        var filter = HierarchyFilter.Create(scene.Root, "tag: player")!;
        Assert.Equal(new HashSet<Guid> { scene.Root.Id, rig.Id, joint.Id, rider.Id }, filter.Shown);
        Assert.Equal([rider.Id], filter.Matches);
        Assert.Empty(HierarchyFilter.Create(scene.Root, "player")!.Matches);
        Assert.Empty(HierarchyFilter.Create(scene.Root, "t:")!.Matches);
    }

    [Fact]
    public void Select_all_in_a_filtered_tree_skips_ancestors_root_and_hidden_objects()
    {
        var (scene, rig, joint, rider, anchor) = Rig();
        Assert.Equal([rider.Id], HierarchyFilter.Selectable(scene.Root, "rider"));
        Assert.Empty(HierarchyFilter.Selectable(scene.Root, "root"));
        Assert.Equal([rig.Id, joint.Id, rider.Id, anchor.Id], HierarchyFilter.Selectable(scene.Root, ""));
    }

    [Fact]
    public void Asset_filter_matches_substrings_ignoring_case()
    {
        string[] assets = ["Models/Tree.glb", "Images/bark.png", "Audio/Wind.wav"];
        Assert.Equal(["Models/Tree.glb", "Images/bark.png"], assets.Where(asset => TextFilter.Matches(asset, "R")));
        Assert.Equal(assets, assets.Where(asset => TextFilter.Matches(asset, "")));
        Assert.DoesNotContain(assets, asset => TextFilter.Matches(asset, "rock"));
    }
}
