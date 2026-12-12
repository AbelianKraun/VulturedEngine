using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Tests;

/// <summary>
/// What the desktop and web particle passes receive from <see cref="ParticleBatcher{TSprite}"/>, and the emitters authored
/// Particle emitter components create (<see cref="AuthoredEmitters"/>), which SceneRuntime and the web player share.
/// </summary>
public sealed class ParticleBatcherTests
{
    private static ParticleEmitter Still(ParticleBlend blend) => new(1000, seed: 3)
    {
        Rate = 0, LifetimeMin = 10, LifetimeMax = 10, SpeedMin = 0, SpeedMax = 0, Gravity = Vector3.Zero, Blend = blend,
    };

    private static ParticleEmitter At(ParticleBlend blend, params Vector3[] positions)
    {
        var emitter = Still(blend);
        foreach (var position in positions)
        {
            emitter.Position = position;
            emitter.Burst(1);
        }
        return emitter;
    }

    private static ParticleBatcher<string> Batcher(Dictionary<ParticleEmitter, string>? sprites = null) =>
        new(emitter => sprites?.GetValueOrDefault(emitter));

    [Fact]
    public void Instances_have_the_52_byte_layout_both_particle_passes_read()
    {
        Assert.Equal(52, Marshal.SizeOf<ParticleInstance>());
        Assert.Equal(0, (int)Marshal.OffsetOf<ParticleInstance>(nameof(ParticleInstance.PositionSize)));
        Assert.Equal(16, (int)Marshal.OffsetOf<ParticleInstance>(nameof(ParticleInstance.Color)));
        Assert.Equal(32, (int)Marshal.OffsetOf<ParticleInstance>(nameof(ParticleInstance.Rotation)));
        Assert.Equal(36, (int)Marshal.OffsetOf<ParticleInstance>(nameof(ParticleInstance.SoftnessDistance)));
        Assert.Equal(40, (int)Marshal.OffsetOf<ParticleInstance>(nameof(ParticleInstance.Stretch)));

        var emitter = At(ParticleBlend.Alpha, new Vector3(1, 2, 3));
        emitter.SoftnessDistance = 0.25f;
        var batcher = Batcher();
        Assert.Equal(1, batcher.Prepare(Vector3.Zero, [emitter]));
        var particle = emitter.Particles[0];
        var instance = batcher.Instances[0];
        Assert.Equal(new Vector4(1, 2, 3, particle.Size), instance.PositionSize);
        Assert.Equal(particle.Color, instance.Color);
        Assert.Equal(particle.Rotation, instance.Rotation);
        Assert.Equal(0.25f, instance.SoftnessDistance);
        Assert.Equal(Vector3.Zero, instance.Stretch);
    }

    [Fact]
    public void A_stretched_emitter_draws_each_particle_as_a_streak_along_its_velocity_up_to_the_cap()
    {
        var emitter = new ParticleEmitter(8) { Rate = 0, Gravity = Vector3.Zero, ConeAngle = 0, Direction = Vector3.UnitX };
        emitter.SpeedMin = emitter.SpeedMax = 10;
        emitter.Burst(1);
        emitter.SpeedMin = emitter.SpeedMax = 40;
        emitter.Burst(1);
        var batcher = Batcher();

        batcher.Prepare(Vector3.Zero, [emitter]);
        Assert.All(batcher.Instances.ToArray(), instance => Assert.Equal(Vector3.Zero, instance.Stretch));

        // A newborn streak has come no way yet, so it stays round instead of reaching back past the emitter.
        emitter.VelocityStretch = 0.02f;
        emitter.MaxStretch = 0.5f;
        batcher.Prepare(new Vector3(0, 0, 10), [emitter]);
        Assert.All(batcher.Instances.ToArray(), instance => Assert.Equal(Vector3.Zero, instance.Stretch));
        // 0.005 s later each trails the way it came: 0.05 m and 0.2 m.
        emitter.Update(0.005f);
        batcher.Prepare(new Vector3(0, 0, 10), [emitter]);
        var young = batcher.Instances.ToArray().Select(instance => instance.Stretch.X).Order().ToArray();
        Assert.Equal(0.05f, young[0], 4);
        Assert.Equal(0.2f, young[1], 4);

        // Once older than 0.02 s: 0.2 m at 10 m/s, and 0.8 m at 40 m/s capped to 0.5 m.
        emitter.Update(0.02f);
        batcher.Prepare(new Vector3(0, 0, 10), [emitter]);
        var streaks = batcher.Instances.ToArray().Select(instance => instance.Stretch).OrderBy(stretch => stretch.X).ToArray();
        Assert.Equal(0.2f, streaks[0].X, 4);
        Assert.Equal(0.5f, streaks[1].X, 4);
        Assert.All(streaks, stretch => Assert.Equal(0f, stretch.Y + stretch.Z, 5));
    }

    [Fact]
    public void A_script_turns_an_emitter_into_a_stretched_fan_and_back()
    {
        var scene = new Scene();
        ParticleEmitter? jet = null;
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script(s =>
        {
            jet = new ParticleEmitter(400) { Rate = 0, Gravity = Vector3.Zero, Direction = -Vector3.UnitZ, SpeedMin = 20, SpeedMax = 20 };
            s.Emitters.Add(jet);
        }, (_, frame) =>
        {
            if (frame == 1)
            {
                jet!.Shape = EmitterShape.Fan;
                jet.FanAngle = 0.5f;
                jet.FanThickness = 0;
                jet.FanAxis = Vector3.UnitX;
                jet.VelocityStretch = 0.01f;
                jet.Burst(200);
            }
            if (frame == 2) jet!.VelocityStretch = 0;
        }));
        var time = new Time();
        var batcher = Batcher();
        ParticleInstance[] Frame()
        {
            time.Advance(1.0 / 60);
            session.Update(time);
            batcher.Prepare(new Vector3(0, 5, 0), [.. scene.Emitters]);
            return batcher.Instances.ToArray();
        }

        var fan = Frame();
        Assert.Equal(200, fan.Length);
        Assert.All(fan, instance => Assert.Equal(Vector3.Zero, instance.Stretch)); // Just born.
        scene.UpdateEmitters(0.02f);
        fan = batcher.Prepare(new Vector3(0, 5, 0), [.. scene.Emitters]) > 0 ? batcher.Instances.ToArray() : [];
        // 0.2 m streaks along each particle's velocity, all in the fan's flat sheet, spread across X.
        Assert.All(fan, instance => Assert.Equal(0.2f, instance.Stretch.Length(), 4));
        Assert.All(fan, instance => Assert.Equal(0f, instance.Stretch.Y, 5));
        Assert.Contains(fan, instance => instance.Stretch.X > 0.08f);
        Assert.Contains(fan, instance => instance.Stretch.X < -0.08f);
        Assert.All(Frame(), instance => Assert.Equal(Vector3.Zero, instance.Stretch));
    }

    [Fact]
    public void Alpha_particles_of_all_emitters_are_drawn_back_to_front_then_additive_ones_in_emitter_order()
    {
        var near = At(ParticleBlend.Alpha, new Vector3(0, 0, -1), new Vector3(0, 0, -5));
        var sparks = At(ParticleBlend.Additive, new Vector3(0, 0, -2), new Vector3(0, 0, -9));
        var far = At(ParticleBlend.Alpha, new Vector3(0, 0, -3), new Vector3(0, 0, -7));
        var batcher = Batcher();

        Assert.Equal(6, batcher.Prepare(Vector3.Zero, [near, sparks, far]));

        var depths = batcher.Instances.ToArray().Select(instance => instance.PositionSize.Z).ToArray();
        Assert.Equal([-7f, -5f, -3f, -1f, -2f, -9f], depths);
        Assert.Equal([new ParticleBatch<string>(null, false, 0, 4), new ParticleBatch<string>(null, true, 4, 2)], batcher.Batches);
    }

    [Fact]
    public void A_batch_spans_consecutive_instances_with_one_sprite_and_blend()
    {
        var smoke = At(ParticleBlend.Alpha, new Vector3(0, 0, -4), new Vector3(0, 0, -2));
        var dust = At(ParticleBlend.Alpha, new Vector3(0, 0, -3));
        var sparks = At(ParticleBlend.Additive, new Vector3(0, 0, -1), new Vector3(0, 0, -6));
        var glow = At(ParticleBlend.Additive, new Vector3(0, 0, -1));
        var batcher = Batcher(new() { [dust] = "dust.png", [sparks] = "spark.png", [glow] = "spark.png" });

        batcher.Prepare(Vector3.Zero, [smoke, dust, sparks, glow]);

        // Sorting interleaves smoke and dust, so each run of one sprite is its own draw; the two spark emitters share one.
        Assert.Equal(
        [
            new ParticleBatch<string>(null, false, 0, 1), new ParticleBatch<string>("dust.png", false, 1, 1),
            new ParticleBatch<string>(null, false, 2, 1), new ParticleBatch<string>("spark.png", true, 3, 3),
        ], batcher.Batches);
    }

    [Fact]
    public void Empty_emitters_draw_nothing_and_a_second_frame_starts_afresh()
    {
        var batcher = Batcher();
        Assert.Equal(0, batcher.Prepare(Vector3.Zero, [Still(ParticleBlend.Alpha), Still(ParticleBlend.Additive)]));
        Assert.Empty(batcher.Batches);

        var emitter = At(ParticleBlend.Additive, Vector3.Zero, Vector3.One);
        Assert.Equal(2, batcher.Prepare(Vector3.Zero, [emitter]));
        Assert.Equal(1, batcher.Prepare(Vector3.Zero, [At(ParticleBlend.Alpha, Vector3.Zero)]));
        Assert.Equal(1, batcher.Instances.Length);
        Assert.Single(batcher.Batches);
    }

    [Fact]
    public void A_frame_holds_at_most_MaxInstances_and_alpha_particles_come_first()
    {
        var count = ParticleBatcher<string>.MaxInstances / 2 + 100;
        ParticleEmitter Full(ParticleBlend blend)
        {
            var emitter = new ParticleEmitter(count) { Rate = 0, LifetimeMin = 10, LifetimeMax = 10, Blend = blend };
            emitter.Burst(count);
            return emitter;
        }
        var batcher = Batcher();

        Assert.Equal(ParticleBatcher<string>.MaxInstances, batcher.Prepare(Vector3.Zero, [Full(ParticleBlend.Additive), Full(ParticleBlend.Alpha)]));

        Assert.Equal([new ParticleBatch<string>(null, false, 0, count), new ParticleBatch<string>(null, true, count, ParticleBatcher<string>.MaxInstances - count)],
            batcher.Batches);
    }

    [Fact]
    public void The_soft_sprite_is_a_white_disc_that_fades_to_nothing_at_its_edge()
    {
        var size = ParticleBatcher<string>.SoftSpriteSize;
        var pixels = ParticleBatcher<string>.SoftSprite();
        Assert.Equal(size * size * 4, pixels.Length);
        byte Alpha(int x, int y) => pixels[(y * size + x) * 4 + 3];
        Assert.True(Alpha(size / 2, size / 2) > 250);
        Assert.Equal(0, Alpha(0, 0));
        Assert.Equal(0, Alpha(0, size / 2));
        Assert.All(Enumerable.Range(0, size * size), i => Assert.Equal(255, pixels[i * 4]));
    }

    [Fact]
    public void An_authored_component_creates_its_emitter_when_the_scene_starts()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Jet"));
        node.Transform.Position = new Vector3(1, 2, 3);
        var settings = new ParticleSettings
        {
            Capacity = 64, Seed = 4, Burst = 10, Rate = 20, Blend = ParticleBlend.Additive, StartSize = 0.3f, EndSize = 0.6f,
            StartColor = new Vector4(2, 1, 0, 1), SoftnessDistance = 0.4f, Gravity = Vector3.Zero, Direction = Vector3.UnitX,
            Shape = EmitterShape.Fan, FanAngle = 0.7f, FanThickness = 0.05f, FanAxis = Vector3.UnitZ, VelocityStretch = 0.03f, MaxStretch = 0.6f,
        };
        var authored = new AuthoredEmitters();

        var emitter = authored.Add(scene, node, settings);

        Assert.Same(emitter, Assert.Single(scene.Emitters));
        Assert.Equal(64, emitter.MaxParticles);
        Assert.Equal(10, emitter.Count);
        Assert.Equal(new Vector3(1, 2, 3), emitter.Position);
        Assert.Equal((ParticleBlend.Additive, 20f, 0.3f, 0.6f, 0.4f), (emitter.Blend, emitter.Rate, emitter.StartSize, emitter.EndSize, emitter.SoftnessDistance));
        Assert.Equal(new Vector4(2, 1, 0, 1), emitter.StartColor);
        Assert.True(emitter.Enabled);
        Assert.Equal((EmitterShape.Fan, 0.7f, 0.05f, Vector3.UnitZ), (emitter.Shape, emitter.FanAngle, emitter.FanThickness, emitter.FanAxis));
        Assert.Equal((0.03f, 0.6f), (emitter.VelocityStretch, emitter.MaxStretch));
    }

    [Fact]
    public void A_hidden_node_creates_its_emitter_without_the_burst_and_spawns_once_shown()
    {
        var scene = new Scene();
        var parent = scene.Root.Add(new Node("Parent") { Visible = false });
        var node = parent.Add(new Node("Jet"));
        var authored = new AuthoredEmitters();

        var emitter = authored.Add(scene, node, new ParticleSettings { Burst = 10, Rate = 60 });
        Assert.Equal(0, emitter.Count);
        Assert.False(emitter.Enabled);
        emitter.Update(0.5f);
        Assert.Equal(0, emitter.Count);

        parent.Visible = true;
        authored.Follow();
        emitter.Update(0.5f);
        Assert.Equal(30, emitter.Count);
    }

    [Fact]
    public void Authored_emitters_follow_their_node_and_leave_with_the_scene()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Jet"));
        var authored = new AuthoredEmitters();
        var emitter = authored.Add(scene, node, new ParticleSettings { Direction = Vector3.UnitY });
        var scripted = new ParticleEmitter(8);
        scene.Emitters.Add(scripted);

        node.Transform.Position = new Vector3(4, 0, -2);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        authored.Follow();

        Assert.Equal(new Vector3(4, 0, -2), emitter.Position);
        Assert.True(Vector3.Distance(-Vector3.UnitX, Vector3.Normalize(emitter.Direction)) < 1e-5f);
        Assert.True(Vector3.Distance(Vector3.UnitY, Vector3.Normalize(emitter.FanAxis)) < 1e-5f);
        authored.Remove(scene);
        Assert.Same(scripted, Assert.Single(scene.Emitters));
        Assert.Equal(0, authored.Count);
    }

    [Fact]
    public void A_script_adds_bursts_changes_and_removes_its_own_emitter()
    {
        var scene = new Scene();
        ParticleEmitter? jet = null;
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script(s =>
        {
            jet = new ParticleEmitter(200) { Rate = 0, Blend = ParticleBlend.Additive, Gravity = Vector3.Zero };
            jet.Burst(50);
            s.Emitters.Add(jet);
        }, (s, frame) =>
        {
            jet!.StartColor = new Vector4(0, 0, 4, 1);
            if (frame == 3) s.Emitters.Remove(jet);
        }));
        var time = new Time();
        var batcher = Batcher();

        time.Advance(1.0 / 60);
        session.Update(time);
        scene.UpdateEmitters(1f / 60);
        Assert.Equal(50, batcher.Prepare(Vector3.Zero, [.. scene.Emitters]));
        Assert.True(batcher.Batches[0].Additive);

        time.Advance(1.0 / 60);
        session.Update(time);
        Assert.Equal(new Vector4(0, 0, 4, 1), jet!.StartColor);
        Assert.Single(scene.Emitters);
        time.Advance(1.0 / 60);
        session.Update(time);
        Assert.Empty(scene.Emitters);
        Assert.Equal(0, batcher.Prepare(Vector3.Zero, [.. scene.Emitters]));
    }

    [Fact]
    public void Emitters_sharing_a_texture_and_blend_share_a_draw_and_a_disposed_texture_draws_the_default()
    {
        using var spark = new DynamicTexture(4, 4);
        using var smoke = new DynamicTexture(4, 4);
        var first = At(ParticleBlend.Additive, new Vector3(0, 0, -1));
        var second = At(ParticleBlend.Additive, new Vector3(0, 0, -2));
        var other = At(ParticleBlend.Additive, new Vector3(0, 0, -3));
        first.Texture = second.Texture = spark;
        other.Texture = smoke;
        // The batcher of both particle passes, keyed by the sprite each emitter draws.
        var batcher = new ParticleBatcher<Texture>(static emitter => emitter.DrawnTexture);

        Assert.Equal(3, batcher.Prepare(Vector3.Zero, [first, second, other]));
        Assert.Equal([(spark, 0, 2), (smoke, 2, 1)], batcher.Batches.Select(batch => ((Texture?)batch.Sprite, batch.First, batch.Count)));

        smoke.Dispose();
        batcher.Prepare(Vector3.Zero, [first, second, other]);
        Assert.Null(batcher.Batches[1].Sprite);
        Assert.Same(smoke, other.Texture);
    }

    [Fact]
    public void A_script_sets_paints_changes_and_clears_its_emitter_sprite()
    {
        var scene = new Scene();
        ParticleEmitter? jet = null;
        var painted = new DynamicTexture(8, 8);
        var loaded = new DynamicTexture(8, 8);
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script(s =>
        {
            jet = new ParticleEmitter(16) { Rate = 0, Blend = ParticleBlend.Additive, Texture = painted };
            jet.Burst(4);
            s.Emitters.Add(jet);
        }, (_, frame) =>
        {
            if (frame == 1) painted.SetPixels(new TexelRect(0, 0, 1, 1), [255, 0, 0, 255]);
            if (frame == 2) jet!.Texture = loaded;
            if (frame == 3) jet!.Texture = null;
        }));
        var time = new Time();
        var batcher = new ParticleBatcher<Texture>(static emitter => emitter.DrawnTexture);
        Texture? Sprite()
        {
            time.Advance(1.0 / 60);
            session.Update(time);
            batcher.Prepare(Vector3.Zero, [.. scene.Emitters]);
            return Assert.Single(batcher.Batches).Sprite;
        }

        Assert.Same(painted, Sprite());
        Assert.Equal([255, 0, 0, 255], painted.Rgba[..4].ToArray());
        Assert.Same(loaded, Sprite());
        Assert.Null(Sprite());
        painted.Dispose();
        loaded.Dispose();
    }

    private sealed class Script(Action<Scene> start, Action<Scene, int> update) : Behaviour
    {
        private int _frame;
        public override void Start() => start(Scene);
        public override void Update(Time time) => update(Scene, ++_frame);
    }
}
