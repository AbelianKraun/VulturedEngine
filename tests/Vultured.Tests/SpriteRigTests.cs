using System.Numerics;

namespace Vultured.Tests;

/// <summary>Sprite rigs from asset to draw: bones, weights, parts, clips, constraints and shadows, changed by behaviours.</summary>
[Collection("Physics")]
public sealed class SpriteRigTests
{
    private sealed class Script : Behaviour
    {
        public Action<Script>? Begin;
        public AppServices Services => App;
        public Scene World => Scene;
        public override void Start() => Begin?.Invoke(this);
    }

    /// <summary>An arm of three bones along +X, one unit each, with a sleeve of 32 by 8 pixels that bends and a hand that shows one of two sprites.</summary>
    private static SpriteRigAsset Arm() => new()
    {
        PixelsPerUnit = 16,
        Bones =
        [
            new() { Name = "Upper", Length = 1 }, new() { Name = "Lower", Parent = "Upper", Position = new(1, 0), Length = 1 },
            new() { Name = "Hand", Parent = "Lower", Position = new(1, 0), Length = 0.5f },
        ],
        Parts =
        [
            new()
            {
                Name = "Sleeve", Bone = "Upper", Sprite = "sleeve",
                Sprites = [new() { Region = "sleeve", Position = new(1, 0), Mesh = RigMeshes.Rectangle(32, 8, 8, 1) }],
            },
            new() { Name = "Fist", Bone = "Hand", Sprite = "open", Sprites = [new() { Name = "open", Region = "hand/0" }, new() { Name = "closed", Region = "hand/1" }] },
        ],
        Clips =
        [
            new()
            {
                Name = "Wave", Bones = [new() { Bone = "Lower", Rotation = [new(0, 0), new(1, 90)] }],
                Parts = [new() { Part = "Fist", Sprites = [new(0, "closed"), new(0.5f, null)], Order = [new(0, -5)] }], Events = [new("Waved", 0.75f)],
            },
            new() { Name = "Reach", Bones = [new() { Bone = "Upper", Rotation = [new(0, 0), new(1, 270)], Ease = RigEase2D.Smooth, Position = [new(0, 0, 0), new(1, 2, 0)] }] },
        ],
    };

    private static DynamicTexture Atlas() => new(64, 32)
    {
        Sprites = new SpriteSheet(64, 32, [new("sleeve", 0, 0, 32, 8), new("hand/0", 32, 0, 16, 16), new("hand/1", 48, 0, 16, 16)]),
    };

    private static SpriteRigAsset Weighted() => Arm().AutoWeights("Sleeve", new SpriteSheet(64, 32, [new("sleeve", 0, 0, 32, 8)]), bones: ["Upper", "Lower"]);

    private static SpriteBatcher Draw(Scene scene)
    {
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 20, Position = new(0, 0, 20), Far = 100 };
        camera.LookAt(Vector3.Zero);
        var sprites = new List<SpriteItem>();
        scene.CollectSprites(sprites);
        var batcher = new SpriteBatcher();
        batcher.Prepare(camera, WebSceneRendering.ViewProjection(camera, 1), sprites.ToArray(), uint.MaxValue, SpriteSortMode.Depth);
        return batcher;
    }

    /// <summary>Where sprite_skin.vert puts a vertex, from the data the GPU reads.</summary>
    private static Vector3 Shade(SpriteBatcher batcher, SpriteSkinVertex vertex)
    {
        var data = batcher.SkinData;
        var bones = (int)data[(int)vertex.Part + 3].Y;
        var (at, result) = (new Vector4(vertex.Position, 0, 1), Vector3.Zero);
        for (var slot = 0; slot < 4; slot++)
        {
            var weight = (vertex.Weights >> slot * 16 & 0xFFFF) / 65535f;
            var bone = bones + (int)(vertex.Joints >> slot * 8 & 0xFF) * 3;
            result += weight * new Vector3(Vector4.Dot(at, data[bone]), Vector4.Dot(at, data[bone + 1]), Vector4.Dot(at, data[bone + 2]));
        }
        return result;
    }

    private static void Near(Vector2 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector2.Distance(expected, new(actual.X, actual.Y)) < tolerance && MathF.Abs(actual.Z) < tolerance, $"Expected {expected}, got {actual}.");

    [Fact]
    public void The_file_format_gives_back_what_was_written_and_names_what_is_wrong()
    {
        var rig = Weighted();
        var json = rig.ToJson();
        var read = SpriteRigAsset.Parse(json);
        Assert.Equal(json, read.ToJson());
        Assert.Equal(rig.Parts[0].Sprites[0].Mesh!.Vertices, read.Parts[0].Sprites[0].Mesh!.Vertices);

        var minimal = SpriteRigAsset.Parse("""{"bones":[{"name":"Root","position":[1,2]}],"parts":[{"name":"Body","bone":"Root","sprite":"body"}]}""");
        Assert.Equal(new(1, 2), minimal.Bones[0].Position);
        Assert.Equal(Vector2.One, minimal.Bones[0].Scale);

        Assert.Contains("'Tail'", Assert.Throws<InvalidDataException>(() => SpriteRigAsset.Parse("""{"bones":[{"name":"A","parent":"Tail"}]}""")).Message);
        Assert.Contains("itself", Assert.Throws<InvalidDataException>(() => SpriteRigAsset.Parse("""{"bones":[{"name":"A","parent":"B"},{"name":"B","parent":"A"}]}""")).Message);
        Assert.Throws<InvalidDataException>(() => SpriteRigAsset.Parse("""{"bones":[{"name":"A","colour":1}]}"""));
        Assert.Throws<InvalidDataException>(() => SpriteRigAsset.Parse("""{"bones":[]}"""));
    }

    [Fact]
    public void A_behaviour_makes_a_rig_bends_it_and_takes_it_away()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        Node rig = null!;
        stage.App.AddBehaviour<Script>(stage.Scene.Root, each => each.Begin = script =>
        {
            rig = script.Services.Spawn(script.World.NewSpriteRig("Arm", new(), Weighted(), atlas));
            script.Services.GetAnimator(rig)!.Base.Stop();
        });
        stage.Run(0.05f);
        stage.App.AddBehaviour<Script>(rig, each => each.Begin = script =>
        {
            var sprites = script.Services.GetSpriteRig(rig)!;
            sprites.FindBone("Lower")!.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            sprites.SetSprite("Fist", "closed");
            Assert.Null(script.Services.GetSpriteRig(script.World.Root));
        });
        stage.Run(0.05f);

        var drawn = Draw(stage.Scene);
        var batch = Assert.Single(drawn.Batches);
        Assert.True(batch.Skin);
        Assert.Same(atlas, batch.Texture);
        Assert.Equal((8 * 2 + 2) * 3, batch.Count);
        // The end of the sleeve is around the elbow, one unit up; its start has not moved. The corners are 32 by 8 pixels.
        Near(new(0, -0.25f), Shade(drawn, drawn.SkinVertices[0]));
        Near(new(1.25f, 1), Shade(drawn, drawn.SkinVertices[8]));
        Near(new(0.75f, 1), Shade(drawn, drawn.SkinVertices[17]));
        // The hand's own rectangle, of the closed sprite.
        Near(new(1.5f, 0.5f), Shade(drawn, drawn.SkinVertices[18]));
        Assert.Equal(48f / 64, drawn.SkinVertices[18].Uv.X);

        stage.App.Destroy(rig);
        stage.Run(0.05f);
        Assert.Empty(Draw(stage.Scene).Batches);
    }

    [Fact]
    public void Parts_draw_in_order_and_what_a_script_sets_wins_over_the_clip()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var node = stage.Scene.CreateSpriteRig("Arm", default, new(), Weighted(), atlas);
        var rig = stage.App.GetSpriteRig(node)!;
        stage.Run(0.1f);

        Assert.Equal(["Sleeve", "Fist"], rig.Parts);
        Assert.Equal(("closed", -5), (rig.GetSprite("Fist"), rig.GetOrder("Fist")));
        Assert.Equal(["Fist", "Sleeve"], Shown());
        stage.Run(0.5f);
        Assert.Null(rig.GetSprite("Fist"));
        Assert.Equal(["Sleeve"], Shown());

        rig.SetSprite("Fist", "open");
        rig.SetOrder("Fist", 9);
        rig.SetTint("Sleeve", new(1, 0, 0, 0.5f));
        Assert.Equal(["Sleeve", "Fist"], Shown());
        var drawn = Draw(stage.Scene);
        Assert.Equal(new(1, 0, 0, 0.5f), drawn.SkinData[(int)drawn.SkinVertices[0].Part]);
        Assert.Equal(2, rig.Settings.Parts.Length);
        // The choices are settings, so a copy and a saved scene have them.
        Assert.Equal("open", new NodeCopy(node).Root.Components!.SpriteRig!.Parts[0].Sprite);

        rig.ResetPart("Fist");
        rig.ResetPart("Sleeve");
        Assert.Empty(rig.Settings.Parts);
        Assert.Equal(["Sleeve"], Shown());
        Assert.Throws<ArgumentException>(() => rig.SetSprite("Hat", null));

        string[] Shown()
        {
            rig.Refresh(stage.Scene);
            return [.. rig.Shown.Select(item => rig.Parts[item.Part])];
        }
    }

    [Fact]
    public void The_animator_plays_blends_and_reports_the_clips_of_a_rig()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var node = stage.Scene.CreateSpriteRig("Arm", default, new(), Weighted(), atlas);
        var animator = stage.App.GetAnimator(node)!;
        var rig = stage.App.GetSpriteRig(node)!;
        var events = new List<string>();
        animator.EventRaised += marker => events.Add(marker.Name);
        Assert.Equal(["Wave", "Reach"], animator.Model.Clips.Select(clip => clip.Name));
        animator.Loop = false;
        animator.Play("Wave");
        stage.Run(0.5f);
        Assert.Equal(45, Angle("Lower"), 1.6f);
        stage.Run(0.6f);
        Assert.Equal(["Waved"], events);
        Assert.Equal(90, Angle("Lower"), 0.01f);

        // Half way through a fade the bones are half way and the parts are the new clip's, which leaves them to the rig.
        animator.Play("Reach", 0.2f);
        stage.Run(0.3f);
        Assert.Equal("open", rig.GetSprite("Fist"));
        Assert.Equal(0, Angle("Lower"), 0.01f);

        float Angle(string bone) => SpriteRigModel.Angle(rig.FindBone(bone)!.Transform.Rotation);
    }

    [Fact]
    public void A_turn_past_half_way_round_goes_the_long_way_and_smooth_keys_meet_their_values()
    {
        var clip = SpriteRigModel.Clip(Arm(), Arm().Clips[1]);
        var turn = clip.Channels.OfType<RotationChannel>().Single();
        Assert.Equal(135, SpriteRigModel.Angle(turn.Sample(0.5f)), 0.5f);
        Assert.Equal(-90, SpriteRigModel.Angle(turn.Sample(1)), 0.01f);
        var before = 0f;
        for (var step = 1; step <= 40; step++)
        {
            var angle = SpriteRigModel.Angle(turn.Sample(step / 40f));
            if (angle < before - 1) angle += 360;
            Assert.InRange(angle, before, 270.01f);
            before = angle;
        }
        var move = clip.Channels.OfType<VectorChannel>().Single();
        Assert.Equal(1, move.Sample(0.5f).X, 3);
        Assert.InRange(move.Sample(0.1f).X, 0.001f, 0.1f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Two_bone_ik_keeps_the_limb_in_its_plane_and_reaches_also_when_mirrored(float facing)
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var target = stage.Scene.Root.Add(new Node("Target"));
        var node = stage.Scene.CreateSpriteRig("Arm", new(1, 2, 0), new(), Weighted(), atlas);
        node.Transform.Scale = new(facing, 1, 1);
        var animator = stage.App.GetAnimator(node)!;
        animator.Base.Stop();
        var reach = animator.AddConstraint(new TwoBoneIk("Reach", "Hand") { Target = target, Bend = Vector3.UnitY });
        var rig = stage.App.GetSpriteRig(node)!;
        foreach (var goal in (Vector2[])[new(1.2f, 0.7f), new(-0.4f, 1.1f), new(0.3f, -1.5f), new(1.9f, 0)])
        {
            target.Transform.Position = new(1 + goal.X * facing, 2 + goal.Y, 0.3f);
            stage.Run(0.05f);
            Near(new(1 + goal.X * facing, 2 + goal.Y), rig.FindBone("Hand")!.WorldMatrix.Translation, 2e-3f);
            foreach (var bone in new[] { "Upper", "Lower", "Hand" })
            {
                var turn = rig.FindBone(bone)!.Transform.Rotation;
                Assert.True(MathF.Abs(turn.X) + MathF.Abs(turn.Y) < 1e-5f, $"{bone} left the plane: {turn}");
            }
        }
        // The other side of the line to the target, for an elbow that points down.
        target.Transform.Position = new(1 + facing, 2, 0);
        var pole = stage.App.Spawn(new Node("Pole"));
        foreach (var side in new[] { -5f, 5f })
        {
            pole.Transform.Position = new(1, side, 0);
            reach.Pole = pole;
            stage.Run(0.05f);
            Assert.Equal(MathF.Sign(side), MathF.Sign(rig.FindBone("Lower")!.WorldMatrix.Translation.Y - 2));
        }
        Assert.Throws<ArgumentException>(() => animator.AddConstraint(new FootPlacement("Feet", ["Hand"], "Upper")));
    }

    [Fact]
    public void A_chain_reaches_its_target_and_straightens_when_it_cannot()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var tail = new SpriteRigAsset { Bones = [.. Enumerable.Range(0, 7).Select(index => new RigBone2D { Name = $"B{index}", Parent = index == 0 ? null : $"B{index - 1}", Position = new(index == 0 ? 0 : 0.5f, 0) })] };
        var target = stage.Scene.Root.Add(new Node("Target"));
        var node = stage.Scene.CreateSpriteRig("Tail", default, new(), tail, atlas);
        // Authored on the component, as the editor writes it.
        node.Components = node.Components! with
        {
            Animator = node.Components.Animator! with
            {
                Constraints = [new() { Name = "Tail", Kind = AnimatorConstraintKind.Chain, Bone = "B6", Bones = 6, TargetNode = target.Id.ToString(), Bend = Vector3.UnitY }],
            },
        };
        var rig = stage.App.GetSpriteRig(node)!;
        foreach (var goal in (Vector2[])[new(1, 0), new(0.4f, 2), new(-1.5f, -1), new(10, 0)])
        {
            target.Transform.Position = new(goal, 0);
            stage.Run(0.05f);
            var tip = rig.FindBone("B6")!.WorldMatrix.Translation;
            Near(goal.X > 3 ? new(3, 0) : goal, tip, 5e-3f);
            for (var bone = 1; bone < 7; bone++)
                Assert.Equal(0.5f, Vector3.Distance(rig.FindBone($"B{bone}")!.WorldMatrix.Translation, rig.FindBone($"B{bone - 1}")!.WorldMatrix.Translation), 4);
        }
    }

    [Fact]
    public void A_bone_looks_at_a_target_in_the_plane()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var target = stage.Scene.Root.Add(new Node("Target"));
        var node = stage.Scene.CreateSpriteRig("Arm", default, new(), Weighted(), atlas);
        var animator = stage.App.GetAnimator(node)!;
        animator.Base.Stop();
        animator.AddConstraint(new LookAtConstraint("Look", "Upper") { Target = target, MaxPitch = 60, Smoothing = 0 });
        foreach (var (at, angle) in new[] { (new Vector3(2, 2, 0), 45f), (new Vector3(2, -2, 0), -45f), (new Vector3(-1, 2, 0), 60f) })
        {
            target.Transform.Position = at;
            stage.Run(0.05f);
            Assert.Equal(angle, SpriteRigModel.Angle(stage.App.GetSpriteRig(node)!.FindBone("Upper")!.Transform.Rotation), 0.05f);
        }
    }

    [Fact]
    public void The_shadow_follows_the_bones()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var node = stage.Scene.CreateSpriteRig("Arm", default, new(), Weighted(), atlas);
        node.Components = node.Components! with { ShadowCaster2D = new() };
        stage.App.GetAnimator(node)!.Base.Stop();
        var rig = stage.App.GetSpriteRig(node)!;
        rig.SetSprite("Fist", null);
        var caster = stage.App.GetShadowCaster2D(node)!;

        var straight = Assert.Single(caster.Pieces(stage.Scene));
        Assert.Equal((new Vector2(0, -0.25f), new Vector2(2, 0.25f)), (straight.Min, straight.Max));
        Assert.True(SpriteOutline.Area(caster.Outline[0]) > 0);
        Assert.Same(straight, caster.Pieces(stage.Scene)[0]);
        Assert.True(caster.Contains(new(1.8f, 0)));

        rig.FindBone("Lower")!.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var bent = Assert.Single(caster.Pieces(stage.Scene));
        Assert.Equal(1, bent.Max.Y, 3);
        Assert.True(caster.Contains(new(1, 0.8f)));
        Assert.False(caster.Contains(new(1.8f, 0)));
    }

    [Fact]
    public void A_mesh_covers_its_outline_and_its_hole_with_triangles_that_bend()
    {
        // A ring of 60 pixels with a hole of 24, and a square that touches nothing.
        Vector2[] outer = [.. Circle(30, 40)], hole = [.. Circle(12, 20).Reverse()];
        Vector2[] square = [new(80, 10), new(100, 10), new(100, 30), new(80, 30)];
        var mesh = RigMeshes.FromOutline([outer, hole, square], 8);
        var area = 0f;
        for (var index = 0; index < mesh.Triangles.Length; index += 3)
        {
            var (a, b, c) = (mesh.Vertices[mesh.Triangles[index]], mesh.Vertices[mesh.Triangles[index + 1]], mesh.Vertices[mesh.Triangles[index + 2]]);
            var turn = RigPartMesh.Cross(b - a, c - a) / 2;
            Assert.True(turn > 0);
            area += turn;
        }
        Assert.Equal(SpriteOutline.Area(outer) + SpriteOutline.Area(hole) + 400, area, 2f);
        Assert.Contains(mesh.Vertices, vertex => Vector2.Distance(vertex, new(40)) is > 16 and < 26);
        Assert.Equal(3, RigPartMesh.Border(mesh.Vertices, mesh.Triangles).Length);
        Assert.Throws<ArgumentException>(() => RigMeshes.FromOutline([[new(0, 0), new(90, 0), new(90, 90), new(0, 90)]], 1));

        static IEnumerable<Vector2> Circle(float radius, int corners) =>
            Enumerable.Range(0, corners).Select(corner => new Vector2(40) + radius * new Vector2(MathF.Cos(corner * MathF.Tau / corners), MathF.Sin(corner * MathF.Tau / corners)));
    }

    [Fact]
    public void A_mesh_made_from_pixels_covers_every_visible_one()
    {
        var random = new Random(5);
        for (var round = 0; round < 6; round++)
        {
            var alpha = new byte[48 * 40];
            for (var blob = 0; blob < 5; blob++)
            {
                var (cx, cy, radius) = (random.Next(48), random.Next(40), random.Next(3, 12));
                for (var y = 0; y < 40; y++)
                for (var x = 0; x < 48; x++)
                    if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius) alpha[y * 48 + x] = 255;
            }
            var mesh = RigMeshes.FromMask(new(48, 40, alpha), 0, 0, 48, 40, 6, 2);
            for (var y = 0; y < 40; y++)
            for (var x = 0; x < 48; x++)
                if (alpha[y * 48 + x] != 0) Assert.True(Covers(mesh, new(x + 0.5f, 40 - y - 0.5f)), $"Pixel {x}, {y} of round {round} is outside the mesh.");
        }

        static bool Covers(RigMesh2D mesh, Vector2 point)
        {
            for (var index = 0; index < mesh.Triangles.Length; index += 3)
            {
                var (a, b, c) = (mesh.Vertices[mesh.Triangles[index]], mesh.Vertices[mesh.Triangles[index + 1]], mesh.Vertices[mesh.Triangles[index + 2]]);
                if (RigPartMesh.Cross(b - a, point - a) >= -1e-3f && RigPartMesh.Cross(c - b, point - b) >= -1e-3f && RigPartMesh.Cross(a - c, point - c) >= -1e-3f) return true;
            }
            return false;
        }
    }

    [Fact]
    public void Weights_go_over_smoothly_and_the_brush_moves_them()
    {
        var mesh = Weighted().Parts[0].Sprites[0].Mesh!;
        float Of(RigMesh2D from, string bone, int vertex) => from.Weights.FirstOrDefault(weights => weights.Bone == bone)?.Values[vertex] ?? 0;
        // Along the lower edge the upper bone gives way to the lower one, with both at the elbow.
        Assert.Equal((1, 0), (Of(mesh, "Upper", 0), Of(mesh, "Lower", 0)));
        Assert.Equal((0.5f, 0.5f), (Of(mesh, "Upper", 4), Of(mesh, "Lower", 4)));
        for (var vertex = 1; vertex < 9; vertex++) Assert.True(Of(mesh, "Lower", vertex) >= Of(mesh, "Lower", vertex - 1));

        var painted = RigMeshes.Paint(mesh, "Upper", "Hand", new(32, 0), 6, 1);
        Assert.Equal(1, Of(painted, "Hand", 8), 3);
        Assert.Equal(Of(mesh, "Upper", 3), Of(painted, "Upper", 3), 3);
        var back = RigMeshes.Paint(painted, "Upper", "Hand", new(32, 0), 6, 1, WeightBrush2D.Subtract);
        Assert.Equal((0, 1), (Of(back, "Hand", 8), Of(back, "Upper", 8)));
        var even = RigMeshes.Paint(mesh, "Upper", "Upper", new(16, 4), 40, 0.5f, WeightBrush2D.Smooth);
        Assert.InRange(Of(even, "Lower", 2), Of(mesh, "Lower", 2) + 0.01f, 0.5f);
        for (var vertex = 0; vertex < 18; vertex++) Assert.Equal(1, even.Weights.Sum(weights => weights.Values[vertex]), 0.01f);
    }

    [Fact]
    public void A_behaviour_gives_a_running_character_another_rig_with_its_bones_and_clips()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var node = stage.Scene.CreateSpriteRig("Arm", default, new(), Weighted(), atlas);
        stage.App.GetAnimator(node)!.Play("Wave");
        stage.Run(0.8f);
        var arm = Weighted();
        var other = arm with
        {
            Bones = [arm.Bones[0], arm.Bones[1] with { Position = new(2, 0) }, arm.Bones[2], new() { Name = "Thumb", Parent = "Hand" }],
            Clips = [new() { Name = "Point", Bones = [new() { Bone = "Thumb", Rotation = [new(0, 0), new(0.1f, 45)] }] }],
        };
        stage.App.AddBehaviour<Script>(node, each => each.Begin = script => script.Services.GetSpriteRig(node)!.Rig = other);
        stage.Run(0.05f);

        var animator = stage.App.GetAnimator(node)!;
        Assert.Equal(["Point"], animator.Model.Clips.Select(clip => clip.Name));
        var rig = stage.App.GetSpriteRig(node)!;
        Assert.Equal("open", rig.GetSprite("Fist"));
        Assert.Equal((new Vector3(2, 0, 0), 0f), (rig.FindBone("Lower")!.Transform.Position, SpriteRigModel.Angle(rig.FindBone("Lower")!.Transform.Rotation)));
        animator.Loop = false;
        animator.Play("Point");
        stage.Run(0.3f);
        Assert.Equal(45, SpriteRigModel.Angle(rig.FindBone("Thumb")!.Transform.Rotation), 0.01f);

        // The same through the settings, by the name of an asset.
        stage.Scene.ResolveSpriteRig = _ => Weighted();
        rig.Rig = null;
        rig.Settings = rig.Settings with { Rig = "arm.rig2d" };
        Assert.Contains("Wave", stage.App.GetAnimator(node)!.Model.Clips.Select(clip => clip.Name));
    }

    [Fact]
    public void A_rig_that_moves_costs_no_garbage()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        var node = stage.Scene.CreateSpriteRig("Arm", default, new() { Parts = [new() { Part = "Fist", Order = 3 }] }, Weighted(), atlas);
        var rig = stage.App.GetSpriteRig(node)!;
        for (var frame = 0; frame < 5; frame++) rig.Refresh(stage.Scene);
        stage.Scene.ResolveSceneTexture = null;
        rig.Refresh(stage.Scene);
        var other = new Node("Other");
        Assert.Equal(0, Garbage.Of(() =>
        {
            for (var frame = 0; frame < 100; frame++)
            {
                // The rig looks for its bones again whenever a node changes, also one elsewhere.
                other.Name = "Another";
                node.Transform.Position = new(frame, 0, 0);
                Assert.True(rig.Refresh(stage.Scene));
            }
        }));
    }

    [Fact]
    public void Rigs_of_one_atlas_and_their_neighbours_share_draws()
    {
        using var stage = new ForceStage();
        using var atlas = Atlas();
        for (var index = 0; index < 5; index++) stage.Scene.CreateSpriteRig($"Arm {index}", new(index, 0, 0), new(), Weighted(), atlas);
        stage.Run(0.05f);
        Assert.Single(Draw(stage.Scene).Batches);
        var sprite = stage.Add("Leaf", new() { Sprite = new() { Region = "hand/0", OrderInLayer = 1 } });
        sprite.Runtime.Sprite!.Texture = atlas;
        stage.Scene.CreateSpriteRig("Front", default, new() { OrderInLayer = 2 }, Weighted(), atlas);
        Assert.Equal([true, false, true], Draw(stage.Scene).Batches.Select(batch => batch.Skin));
    }
}
