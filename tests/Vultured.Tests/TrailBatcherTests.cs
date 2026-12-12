using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vultured.Animation;
using Vultured.Splines;

namespace Vultured.Tests;

/// <summary>
/// What the desktop and web trail passes receive from <see cref="TrailBatcher"/>, and the trails authored Trail components
/// create (<see cref="AuthoredTrails"/>), which SceneRuntime and the web player share.
/// </summary>
public sealed class TrailBatcherTests
{
    private const float Frame = 1f / 60;

    /// <summary>A trail drawn along X at depth <paramref name="z"/>, in front of a camera at the origin looking down -Z.</summary>
    private static TrailEmitter Along(float z, ParticleBlend blend = ParticleBlend.Alpha)
    {
        var trail = new TrailEmitter { MinDistance = 0.1f, MaxAge = 10, Blend = blend, CornerSubdivisions = 0 };
        for (var i = 0; i <= 4; i++) trail.Update(Frame, new Vector3(i * 0.5f, 0, z));
        return trail;
    }

    private static readonly Camera Eye = new() { Position = Vector3.Zero };

    [Fact]
    public void Vertices_have_the_36_byte_layout_both_trail_passes_read()
    {
        Assert.Equal(36, Marshal.SizeOf<TrailVertex>());
        Assert.Equal(36, Unsafe.SizeOf<TrailVertex>());
    }

    [Fact]
    public void Alpha_ribbons_sort_back_to_front_and_additive_ones_follow_in_list_order()
    {
        var near = Along(-2);
        var far = Along(-8);
        var glowA = Along(-3, ParticleBlend.Additive);
        var glowB = Along(-9, ParticleBlend.Additive);
        var batcher = new TrailBatcher();

        var count = batcher.Prepare(Eye, [glowA, near, glowB, far]);

        // Five samples make ten vertices per ribbon, one triangle strip each.
        Assert.Equal(40, count);
        Assert.Equal(40, batcher.Vertices.Length);
        Assert.Equal([(false, 30), (false, 10), (true, 0), (true, 20)],
            batcher.Batches.Select(batch => (batch.Additive, batch.First)));
        Assert.All(batcher.Batches, batch => Assert.Equal(10, batch.Count));
        Assert.Equal(-8, batcher.Vertices[batcher.Batches[0].First].Position.Z, 4);
    }

    [Fact]
    public void A_trail_with_too_few_samples_draws_nothing_and_a_disposed_texture_draws_white()
    {
        var still = new TrailEmitter();
        still.Update(Frame, new Vector3(0, 0, -2));
        using var streak = new DynamicTexture(4, 4);
        var drawn = Along(-4);
        drawn.Texture = streak;
        drawn.SoftnessDistance = 0.25f;
        var batcher = new TrailBatcher();

        batcher.Prepare(Eye, [still, drawn]);
        var batch = Assert.Single(batcher.Batches);
        Assert.Same(streak, batch.Texture);
        Assert.Equal(0.25f, batch.Softness);

        streak.Dispose();
        batcher.Prepare(Eye, [still, drawn]);
        Assert.Null(Assert.Single(batcher.Batches).Texture);
        Assert.Same(streak, drawn.Texture);
    }

    [Fact]
    public void A_script_adds_moves_restyles_and_removes_its_own_trail()
    {
        var scene = new Scene();
        TrailEmitter? streak = null;
        var image = new DynamicTexture(8, 8);
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script(s =>
        {
            streak = new TrailEmitter { Width = 0.2f, MaxAge = 5, CornerSubdivisions = 0 };
            s.Trails.Add(streak);
        }, (s, frame) =>
        {
            streak!.Update(Frame, new Vector3(frame * 0.5f, 0, -4));
            if (frame == 4)
            {
                streak.Width = 1;
                streak.Color = new ColorGradient(new Vector4(0, 0, 4, 1), new Vector4(0, 0, 4, 1));
                streak.Texture = image;
                streak.Blend = ParticleBlend.Additive;
            }
            if (frame == 6) s.Trails.Remove(streak);
        }));
        var time = new Time();
        var batcher = new TrailBatcher();
        void Step()
        {
            time.Advance(Frame);
            session.Update(time);
        }

        for (var i = 0; i < 3; i++) Step();
        Assert.Equal(6, batcher.Prepare(Eye, [.. scene.Trails]));
        var thin = batcher.Batches[0];
        Assert.False(thin.Additive);
        Assert.Null(thin.Texture);
        Assert.Equal(Vector4.One, batcher.Vertices[0].Color);
        Assert.Equal(0.2f, Vector3.Distance(batcher.Vertices[0].Position, batcher.Vertices[1].Position), 4);

        Step();
        batcher.Prepare(Eye, [.. scene.Trails]);
        var wide = Assert.Single(batcher.Batches);
        Assert.True(wide.Additive);
        Assert.Same(image, wide.Texture);
        Assert.Equal(new Vector4(0, 0, 4, 1), batcher.Vertices[0].Color);
        Assert.Equal(1, Vector3.Distance(batcher.Vertices[0].Position, batcher.Vertices[1].Position), 4);

        Step();
        Step();
        Assert.Empty(scene.Trails);
        Assert.Equal(0, batcher.Prepare(Eye, [.. scene.Trails]));
        Assert.Empty(batcher.Batches);
        image.Dispose();
    }

    [Fact]
    public void An_authored_component_creates_its_trail_follows_its_node_and_forgets_it_while_hidden()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Comet"));
        node.Transform.Position = new Vector3(0, 1, -3);
        var settings = new TrailSettings
        {
            Width = 0.4f, MaxAge = 2, MinDistance = 0.05f, StartColor = new Vector4(3, 1, 0, 1), EndColor = new Vector4(1, 0, 0, 0),
            Blend = ParticleBlend.Additive, SoftnessDistance = 0.3f, MetersPerV = 0.5f, Orientation = TrailOrientation.FixedUp,
        };
        using var image = new DynamicTexture(4, 4);
        var authored = new AuthoredTrails();

        var trail = authored.Add(scene, node, settings, image);

        Assert.Same(trail, Assert.Single(scene.Trails));
        Assert.Equal((0.4f, 2f, ParticleBlend.Additive, 0.3f, 0.5f, TrailOrientation.FixedUp),
            (trail.Width, trail.MaxAge, trail.Blend, trail.SoftnessDistance, trail.MetersPerV, trail.Orientation));
        Assert.Same(image, trail.Texture);
        Assert.Equal(new Vector4(3, 1, 0, 1), trail.Color!.Evaluate(0));
        Assert.Equal(1, trail.SampleCount);

        for (var i = 1; i <= 5; i++)
        {
            node.Transform.Position = new Vector3(i * 0.2f, 1, -3);
            authored.Follow(Frame);
        }
        Assert.Equal(6, trail.SampleCount);
        var batcher = new TrailBatcher();
        Assert.True(batcher.Prepare(Eye, [.. scene.Trails]) > 0);
        Assert.Equal(1, batcher.Vertices[^1].Position.Y, 4);

        node.Visible = false;
        authored.Follow(Frame);
        Assert.Equal(0, trail.SampleCount);
        Assert.Equal(0, batcher.Prepare(Eye, [.. scene.Trails]));

        authored.Remove(scene);
        Assert.Empty(scene.Trails);
        Assert.Equal(0, authored.Count);
    }

    private sealed class Script(Action<Scene> start, Action<Scene, int> update) : Behaviour
    {
        private int _frame;
        public override void Start() => start(Scene);
        public override void Update(Time time) => update(Scene, ++_frame);
    }
}
