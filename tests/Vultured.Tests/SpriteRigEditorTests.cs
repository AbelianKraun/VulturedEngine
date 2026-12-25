using System.Numerics;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Making a sprite rig in the editor: its pure edits, its operations on a project on disk, and what a build carries.</summary>
[Collection("Physics")]
public sealed class SpriteRigEditorTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-rigs-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public SpriteRigEditorTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Rigs", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        // An arm of 40 by 8 pixels and a hand of 8 by 8.
        var rgba = new byte[64 * 16 * 4];
        for (var y = 0; y < 16; y++)
            for (var x = 0; x < 64; x++)
                if (x is >= 2 and < 42 && y is >= 4 and < 12 || x is >= 50 and < 58 && y is >= 4 and < 12) rgba.AsSpan((y * 64 + x) * 4, 4).Fill(255);
        PngEncoder.Save(Path.Combine(_project.Assets, "arm.png"), 64, 16, rgba);
        _assets.SetImportSettings("arm.png", _assets.ImportSettings("arm.png") with { Sprites = new() { Regions = [new("arm", 0, 0, 44, 16), new("hand", 46, 0, 16, 16)] } });
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private static SpriteRigAsset Arm() => new()
    {
        PixelsPerUnit = 10, Texture = "arm.png",
        Bones =
        [
            new() { Name = "Upper", Position = new(1, 1), Rotation = 90, Length = 2 }, new() { Name = "Lower", Parent = "Upper", Position = new(2, 0), Rotation = -90, Length = 2 },
            new() { Name = "Hand", Parent = "Lower", Position = new(2, 0), Length = 0.5f },
        ],
        Parts = [new() { Name = "Arm", Bone = "Upper", Sprite = "arm", Sprites = [new() { Region = "arm", Position = new(2, 0) }] }, new() { Name = "Fist", Bone = "Hand", Sprite = "hand", Sprites = [new() { Region = "hand" }] }],
        Clips = [new() { Name = "Wave", Bones = [new() { Bone = "Lower", Rotation = [new(0, -90), new(1, 0)] }], Parts = [new() { Part = "Fist", Sprites = [new(0.5f, null)] }], Events = [new("Hi", 0.5f)] }],
    };

    private static void Near(Vector2 expected, Vector2 actual) => Assert.True(Vector2.Distance(expected, actual) < 1e-3f, $"Expected {expected}, got {actual}.");

    /// <summary>Where the image of a part is in the space of the rig at rest.</summary>
    private static Vector2 Image(SpriteRigAsset rig, string part)
    {
        var found = rig.FindPart(part)!;
        return Vector2.Transform(found.Sprites[0].Position, rig.RestPose()[RigEditing.BoneIndex(rig, found.Bone)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Moving_a_bone_takes_what_is_on_it_along_unless_it_stays_in_place(bool keep)
    {
        var rig = Arm();
        var (hand, fist, arm) = (RigEditing.Segment(rig, "Hand"), Image(rig, "Fist"), Image(rig, "Arm"));
        var moved = RigEditing.PlaceBone(rig, "Lower", new(1, 2), new(1, 5), keep);

        Near(new(1, 2), RigEditing.Segment(moved, "Lower").Head);
        Near(new(1, 5), RigEditing.Segment(moved, "Lower").Tip);
        Near(arm, Image(moved, "Arm"));
        if (keep)
        {
            Near(hand.Tip, RigEditing.Segment(moved, "Hand").Tip);
            Near(fist, Image(moved, "Fist"));
        }
        else Assert.True(Vector2.Distance(fist, Image(moved, "Fist")) > 0.5f);
    }

    [Fact]
    public void Bones_can_be_added_moved_to_another_parent_renamed_and_removed_with_everything_that_names_them()
    {
        var rig = RigEditing.AddBone(Arm(), "Thumb", "Hand", new(3, 3), new(3, 4));
        Near(new(3, 4), RigEditing.Segment(rig, "Thumb").Tip);
        rig = RigEditing.Reparent(rig, "Thumb", "Upper");
        Near(new(3, 4), RigEditing.Segment(rig, "Thumb").Tip);
        Assert.ThrowsAny<ArgumentException>(() => RigEditing.Reparent(rig, "Upper", "Hand"));

        rig = RigEditing.RenameBone(rig, "Lower", "Fore");
        Assert.Equal(("Fore", "Fore"), (rig.FindBone("Hand")!.Parent, rig.Clips[0].Bones[0].Bone));
        Assert.ThrowsAny<ArgumentException>(() => RigEditing.RenameBone(rig, "Fore", "Hand"));

        var (tip, fist) = (RigEditing.Segment(rig, "Hand").Tip, Image(rig, "Fist"));
        rig = RigEditing.RemoveBone(rig, "Fore");
        Assert.Equal("Upper", rig.FindBone("Hand")!.Parent);
        Assert.Empty(rig.Clips[0].Bones);
        Near(tip, RigEditing.Segment(rig, "Hand").Tip);
        rig = RigEditing.RemoveBone(rig, "Hand");
        Assert.Equal("Upper", rig.FindPart("Fist")!.Bone);
        Near(fist, Image(rig, "Fist"));
        rig.Validate();
    }

    [Fact]
    public void A_mesh_can_be_changed_by_hand_and_keeps_its_weights()
    {
        var mesh = RigMeshes.Rectangle(40, 8, 2, 1) with { Weights = [new() { Bone = "Upper", Values = [1, 1, 0, 0, 0, 1] }, new() { Bone = "Lower", Values = [0, 0, 1, 1, 1, 0] }] };
        Assert.Same(mesh, RigEditing.MoveVertex(mesh, 0, new(100, 100)));
        Assert.Equal(new(1, 1), RigEditing.MoveVertex(mesh, 0, new(1, 1)).Vertices[0]);

        var added = RigEditing.AddVertex(mesh, new(9, 3));
        Assert.Equal(mesh.Vertices.Length + 1, added.Vertices.Length);
        Assert.Equal(1, added.Weights.Sum(own => own.Values[^1]), 3);
        var removed = RigEditing.RemoveVertex(added, added.Vertices.Length - 1);
        Assert.Equal(mesh.Vertices.Length, removed.Vertices.Length);
        Assert.Equal(Area(mesh), Area(removed), 2);
        Assert.Equal(Area(mesh), Area(added), 2);

        static float Area(RigMesh2D mesh) => Enumerable.Range(0, mesh.Triangles.Length / 3).Sum(index =>
        {
            var (a, b, c) = (mesh.Vertices[mesh.Triangles[index * 3]], mesh.Vertices[mesh.Triangles[index * 3 + 1]], mesh.Vertices[mesh.Triangles[index * 3 + 2]]);
            return MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
        });
    }

    [Fact]
    public void Dragging_a_bone_in_a_pose_and_keying_it_puts_it_there_when_the_clip_plays()
    {
        var rig = Arm();
        var pose = RigEditing.Pose(rig, "Wave", 0.25f);
        var aimed = RigEditing.Aim(rig, pose, "Lower", new(-4, 3), head: false);
        rig = RigEditing.KeyBone(rig, "Wave", 0.25f, "Lower", aimed, RigTrack.Rotation);
        var place = RigEditing.Place(rig, RigEditing.Pose(rig, "Wave", 0.25f), RigEditing.BoneIndex(rig, "Lower"));
        Near(new(-1, 3), Vector2.Transform(new(2, 0), place));
        Assert.Equal(3, rig.Clips[0].Bones[0].Rotation.Length);

        // Keys move and go by row, and the clip keeps its last event at the end.
        rig = RigEditing.KeyOrder(RigEditing.KeySprite(rig, "Wave", 0.75f, "Fist", "hand"), "Wave", 0.25f, "Fist", 9);
        rig = RigEditing.EditKeys(rig, "Wave", [(new(RigTrack.Order, "Fist"), 0.25f), (new(RigTrack.Event, ""), 0.5f)], 0.25f);
        Assert.Equal((0.5f, 0.75f), (rig.Clips[0].Parts[0].Order[0].Time, rig.Clips[0].Events[0].Time));
        rig = RigEditing.EditKeys(rig, "Wave", [(new(RigTrack.Rotation, "Lower"), 0.25f)], null);
        Assert.Equal([0f, 1f], rig.Clips[0].Bones[0].Rotation.Select(key => key.Time));
        rig.Validate();
    }

    [Fact]
    public void Keying_a_pose_stores_all_that_it_changes_and_says_what_is_still_loose()
    {
        var rig = Arm();
        BoneValues Rest(string bone) => RigEditing.Values(RigEditing.Pose(rig, "Wave", 0.5f), RigEditing.BoneIndex(rig, bone));
        var moved = new Dictionary<string, BoneValues>
        {
            ["Lower"] = Rest("Lower") with { Angle = 20, Scale = new(2, 2) }, ["Hand"] = Rest("Hand") with { Position = new(3, 1) },
        };

        var turned = RigEditing.KeyPose(rig, "Wave", 0.5f, moved, ["Lower"], RigTrack.Rotation);
        Assert.False(RigEditing.Shows(turned, "Wave", 0.5f, "Lower", moved["Lower"]));

        var keyed = RigEditing.KeyPose(rig, "Wave", 0.5f, moved, moved.Keys);
        Assert.All(moved, bone => Assert.True(RigEditing.Shows(keyed, "Wave", 0.5f, bone.Key, bone.Value)));
        Assert.Equal([1, 0], keyed.Clips[0].Bones.Select(track => track.Scale.Length));
        keyed.Validate();
    }

    [Fact]
    public void Edits_that_change_nothing_return_the_same_rig()
    {
        var rig = Arm();
        (RigRow, float)[] keys = [(new(RigTrack.Rotation, "Lower"), 0f)];
        Assert.Same(rig, RigEditing.MovePart(rig, "Fist", 1));
        Assert.Same(rig, RigEditing.MovePart(rig, "Arm", -1));
        Assert.Same(rig, RigEditing.EditKeys(rig, "Wave", keys, 0));
        // Keys stop at 0, so this one cannot go.
        Assert.Same(rig, RigEditing.EditKeys(rig, "Wave", keys, -1));
        Assert.Same(rig, RigEditing.EditKeys(rig, "Wave", [(new(RigTrack.Scale, "Hand"), 0.5f)], null));
        Assert.Equal(["Fist", "Arm"], RigEditing.MovePart(rig, "Fist", -1).Parts.Select(part => part.Name));
    }

    [Fact]
    public void A_mesh_for_a_part_that_shows_nothing_needs_the_name_of_an_image()
    {
        var rig = RigEditing.SetPart(Arm(), "Arm", part => part with { Sprite = null });
        var (mask, sheet) = RigEditing.Image(_assets, "arm.png");
        foreach (var none in new[] { null, "" })
            Assert.Throws<ArgumentException>(() => RigEditing.GenerateMesh(rig, "Arm", none, mask, sheet, 12, 2, [], 0));
        Assert.NotNull(Assert.Single(RigEditing.GenerateMesh(rig, "Arm", "arm", mask, sheet, 12, 2, [], 0).FindPart("Arm")!.Sprites).Mesh);
    }

    [Fact]
    public async Task The_part_tool_applies_the_bone_the_region_and_the_place_together()
    {
        _assets.WriteSpriteRig("arm.rig2d", Arm(), overwrite: false);
        await Call("sprite_rig_part", new { asset = "arm.rig2d", part = "Arm", bone = "Hand", region = "hand", position = new[] { 1f, 2 } });
        var part = _assets.ReadSpriteRig("arm.rig2d").FindPart("Arm")!;
        Assert.Equal(("Hand", new Vector2(1, 2)), (part.Bone, part.Sprites.Single(sprite => sprite.Region == "hand").Position));

        await Call("sprite_rig_part", new { asset = "arm.rig2d", part = "Arm", position = new[] { 5f, 5 }, rotation = 45 });
        var shown = _assets.ReadSpriteRig("arm.rig2d").FindPart("Arm")!.Sprites.Single(sprite => sprite.Region == "arm");
        Assert.Equal((new Vector2(5, 5), 45f), (shown.Position, shown.Rotation));
        await Call("sprite_rig_part", new { asset = "arm.rig2d", part = "Arm", shows = "" });
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_rig_part", new { asset = "arm.rig2d", part = "Arm", rotation = 10 }));

        // The sprite that the same call shows is the one that moves.
        await Call("sprite_rig_part", new { asset = "arm.rig2d", part = "Arm", shows = "arm", position = new[] { 3f, 4 } });
        await Call("sprite_rig_part", new { asset = "arm.rig2d", part = "Arm", shows = "hand", rotation = 30 });
        part = _assets.ReadSpriteRig("arm.rig2d").FindPart("Arm")!;
        Assert.Equal(("hand", 30f, new Vector2(3, 4), 45f), (part.Sprite, part.Sprites.Single(sprite => sprite.Region == "hand").Rotation,
            part.Sprites.Single(sprite => sprite.Region == "arm").Position, part.Sprites.Single(sprite => sprite.Region == "arm").Rotation));
    }

    [Fact]
    public void Constraints_offered_for_a_rig_stay_in_its_plane()
    {
        var limbs = new AnimationRig(SpriteRigModel.Of(Arm()));
        var chain = AnimatorConstraintEditing.Suggest(AnimatorConstraintKind.Chain, "Tail", limbs)!;
        Assert.Equal(("Hand", 2), (chain.Bone, chain.Bones));
        Assert.Null(AnimatorConstraintEditing.Suggest(AnimatorConstraintKind.FootPlacement, "Feet", limbs));
    }

    [Fact]
    public async Task A_rig_made_by_the_tools_plays_in_a_scene_and_goes_into_the_build()
    {
        await Call("sprite_rig_set", new { asset = "hero.rig2d", settings = new { texture = "arm.png" }, pixelsPerUnit = 10 });
        await Call("sprite_rig_bone", new { asset = "hero.rig2d", action = "Add", bone = "Upper", parent = "Root", head = new[] { -2f, 0 }, tip = new[] { 0f, 0 } });
        await Call("sprite_rig_bone", new { asset = "hero.rig2d", action = "Add", bone = "Lower", parent = "Upper", head = new[] { 0f, 0 }, tip = new[] { 2f, 0 } });
        await Call("sprite_rig_part", new { asset = "hero.rig2d", part = "arm", bone = "Upper" });
        await Call("sprite_rig_part", new { asset = "hero.rig2d", part = "hand", bone = "Lower" });
        await Call("sprite_rig_mesh", new { asset = "hero.rig2d", part = "arm", spacing = 6 });
        await Call("sprite_rig_key", new { asset = "hero.rig2d", clip = "Bend", time = 0 });
        await Call("sprite_rig_key", new { asset = "hero.rig2d", clip = "Bend", time = 1, bone = "Lower", rotation = 90, @event = "Bent" });

        // A body does not follow the bones that carry other parts.
        var mesh = _assets.ReadSpriteRig("hero.rig2d").FindPart("arm")!.Sprites[0].Mesh!;
        Assert.Equal(["Upper"], mesh.Weights.Select(own => own.Bone));
        await Call("sprite_rig_mesh", new { asset = "hero.rig2d", part = "arm", action = "AutoWeights", bones = new[] { "Upper", "Lower" } });
        await Call("sprite_rig_mesh", new { asset = "hero.rig2d", part = "arm", action = "Paint", bone = "Lower", point = new[] { 2f, 8 }, radius = 4 });
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_rig_bone", new { asset = "hero.rig2d", bone = "Nope", head = new[] { 0, 0 } }));
        Assert.Empty((await Call("sprite_rig_read", new { asset = "hero.rig2d" })).GetProperty("problems").EnumerateArray());

        await Call("sprite_rig_create", new { scene = "Main", asset = "hero.rig2d", position = new[] { 3f, 0 }, name = "Hero" });
        var scene = _project.Load("Main").Scene;
        var node = scene.Root.Children.Single(child => child.Name == "Hero");
        Assert.Equal(("hero.rig2d", 0), (node.Components!.SpriteRig!.Rig, node.Components.Animator!.ClipIndex));
        Assert.NotNull(node.Find("Lower"));

        var pack = Path.Combine(_path, "game.pack");
        var cache = new CookCache(Path.Combine(_path, "cook"));
        AssetPack.Write(pack, BuildDependencies.ForScene(scene, _assets).ToDictionary(asset => asset.Entry, asset => cache.Asset(asset, _assets)), default);
        using var opened = new AssetPack(pack);
        var built = new ProjectAssets(Path.Combine(_path, "nothing"), opened);
        Assert.Equal(3, built.ReadSpriteRig("hero.rig2d").Bones.Length);
        using var image = built.OpenTexture("arm.png", srgb: true);
        Assert.NotNull(image);
    }

    [Fact]
    public async Task A_rig_with_a_missing_image_or_region_shows_among_the_problems()
    {
        var rig = Arm();
        _assets.WriteSpriteRig("arm.rig2d", rig with { Parts = [rig.Parts[0] with { Sprites = [new() { Name = "arm", Region = "leg" }] }, rig.Parts[1]] }, overwrite: false);
        _assets.WriteSpriteRig("lost.rig2d", rig with { Texture = "gone.png" }, overwrite: false);
        var problems = RigEditing.Problems(_assets).Select(problem => problem.ToString()).ToArray();
        Assert.Contains(problems, problem => problem.Contains("leg"));
        Assert.Contains(problems, problem => problem.Contains("gone.png"));
        Assert.NotEmpty((await Call("sprite_rig_read", new { asset = "arm.rig2d" })).GetProperty("problems").EnumerateArray());
    }

    [Fact]
    public void A_rig_is_picked_where_it_is_drawn_and_sorts_with_the_sprites()
    {
        var scene = new Scene();
        var sprite = scene.CreateSprite("Card", default, new() { Mode = SpriteDrawMode.Sliced, Size = new(20, 20) });
        sprite.Runtime.Sprite!.Texture = new DynamicTexture(4, 4);
        var rig = scene.CreateSpriteRig("Hero", default, new() { OrderInLayer = 1 }, Arm() with { Texture = null }, new DynamicTexture(64, 16)
        {
            Sprites = new SpriteSheet(64, 16, [new("arm", 0, 0, 44, 16), new("hand", 46, 0, 16, 16)]),
        });
        scene.CollectSprites([]);
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 20, Position = new(0, 0, 20), Far = 100 };
        camera.LookAt(Vector3.Zero);
        var hand = Vector2.Transform(Vector2.Zero, Arm().RestPose()[2]);
        Assert.Equal(["Hero", "Card"], At(new(hand, 20)));
        Assert.Equal(["Card"], At(new(-5, -5, 20)));

        SpriteOrder.Move(scene, [rig], SpriteOrderMove.Back);
        Assert.Equal(["Card", "Hero"], At(new(hand, 20)));
        SpriteOrder.Set(rig, "Foreground", 3);
        Assert.Equal(("Foreground", (short)3), SpriteOrder.Of(rig));

        IEnumerable<string> At(Vector3 from) => SpriteEditing.PickAll(scene, camera, new Ray(from, -Vector3.UnitZ), 100).Select(node => node.Name);
    }

    [Fact]
    public void The_window_shows_the_sprite_its_tools_change()
    {
        var rig = Arm();
        Assert.Equal([new() { Part = "Fist", Sprite = "fist" }], RigEditing.ShownParts(rig, "Fist", "fist"));
        // The clip of the pose may hide the hand.
        Assert.Equal([new() { Part = "Fist", Sprite = "hand" }], RigEditing.ShownParts(rig, "Fist", null));
        Assert.Empty(RigEditing.ShownParts(rig, null, null));
        Assert.Empty(RigEditing.ShownParts(rig, "Gone", "fist"));
    }

    [Fact]
    public async Task Bones_in_a_scene_go_to_a_changed_rest_pose_when_asked()
    {
        _assets.WriteSpriteRig("arm.rig2d", Arm(), overwrite: false);
        var id = (await Call("sprite_rig_create", new { scene = "Main", asset = "arm.rig2d", name = "Hero", position = new[] { 0, 0 } })).GetProperty("changed").GetProperty("id").GetString();
        await Call("sprite_rig_bones", new { scene = "Main", nodeId = id });
        var arm = Arm();
        _assets.WriteSpriteRig("arm.rig2d", arm with { Bones = [arm.Bones[0], arm.Bones[1] with { Position = new(5, 0) }, arm.Bones[2]] }, overwrite: true);
        await Call("sprite_rig_bones", new { scene = "Main", nodeId = id });
        Assert.Equal(2, Lower());
        var answer = (await Call("sprite_rig_bones", new { scene = "Main", nodeId = id, rest = true })).GetProperty("changed");
        Assert.Equal((0, 1, 5f), (answer.GetProperty("added").GetInt32(), answer.GetProperty("moved").GetInt32(), Lower()));

        float Lower() => _project.Load("Main").Scene.Root.Find("Lower")!.Transform.Position.X;
    }

    [Fact]
    public void Choosing_another_rig_while_the_game_runs_brings_its_bones_and_clips()
    {
        var other = RigEditing.AddBone(Arm(), "Thumb", "Hand", new(3, 3), new(3, 4));
        other = other with { Clips = [other.Clips[0] with { Name = "Point" }] };
        var scene = new Scene { ResolveSpriteRig = key => key == "other.rig2d" ? other : Arm() };
        var node = scene.CreateSpriteRig("Hero", default, new() { Rig = "arm.rig2d" });
        using var runtime = new SceneRuntime(null!, scene, null, new() { Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(_path, "saves")))) }, isolatedWidgets: true, sharedScripts: null);
        Assert.Equal("Wave", runtime.App.GetAnimator(node)!.Model.Clips.Single().Name);
        Assert.Null(node.Find("Thumb"));

        var before = node.Components;
        node.Components = before! with { SpriteRig = before.SpriteRig! with { Rig = "other.rig2d" } };
        runtime.Refresh(node, before, moved: false);
        Assert.Equal("Point", runtime.App.GetAnimator(node)!.Model.Clips.Single().Name);
        Assert.NotNull(node.Find("Thumb"));
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
