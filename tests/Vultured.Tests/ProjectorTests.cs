using System.Numerics;

namespace Vultured.Tests;

public sealed class ProjectorTests
{
    [Fact]
    public void PerspectiveMapsTheImageTopLeftAndRejectsAllOutsidePlanes()
    {
        var settings = new ProjectorSettings { FieldOfView = 90, Near = 1, Far = 10 };
        var world = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(3, 4, -5);
        Assert.True(ProjectorProjection.TryCreate(world, settings, 2, out var projection));
        Vector3 ToWorld(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), world);
        Assert.True(projection.TryProject(ToWorld(-2, 1, -2), out var uv));
        Assert.Equal(.25f, uv.X, 5);
        Assert.Equal(.25f, uv.Y, 5);
        Assert.InRange(uv.Z, 0, 1);

        foreach (var outside in new[] { new Vector3(0, 0, .1f), new(0, 0, -.5f), new(0, 0, -11), new(4.1f, 0, -2),
                     new(-4.1f, 0, -2), new(0, 2.1f, -2), new(0, -2.1f, -2) })
            Assert.False(projection.TryProject(Vector3.Transform(outside, world), out _));
    }

    [Fact]
    public void OrthographicAspectOverridesTheSourceAndKeepsUvAcrossDepth()
    {
        var settings = new ProjectorSettings { Projection = ProjectionMode.Orthographic, OrthographicSize = 1.5f, Aspect = 2 };
        Assert.True(ProjectorProjection.TryCreate(Matrix4x4.Identity, settings, .5f, out var projection));
        Assert.True(projection.TryProject(new(2.4f, .75f, -1), out var near));
        Assert.True(projection.TryProject(new(2.4f, .75f, -6), out var far));
        Assert.Equal(.9f, near.X, 5);
        Assert.Equal(.25f, near.Y, 5);
        Assert.Equal(near.AsVector2(), far.AsVector2());
        Assert.True(far.Z > near.Z);
        Assert.False(projection.TryProject(new(3.1f, 0, -1), out _));
    }

    [Fact]
    public void AttenuationUsesInverseSquareAndFadesToZeroAtTheFarPlane()
    {
        var settings = new ProjectorSettings { Far = 10 };
        Assert.True(ProjectorProjection.TryCreate(Matrix4x4.Identity, settings, 1, out var projection));
        Assert.Equal(.24920064f, projection.Attenuation(new(0, 0, -2), settings), 6);
        Assert.Equal(.05934096f, projection.Attenuation(new(0, 0, -4), settings), 6);
        Assert.Equal(0, projection.Attenuation(new(0, 0, -10), settings));
        Assert.Equal(0, projection.Attenuation(new(0, 0, .5f), settings));
        var parallel = settings with { Projection = ProjectionMode.Orthographic };
        Assert.True(ProjectorProjection.TryCreate(Matrix4x4.Identity, parallel, 1, out projection));
        Assert.Equal(.99680256f, projection.Attenuation(new(0, 0, -2), parallel), 6);
    }

    [Fact]
    public void SceneRoundTripsTheProjectorAndItsAuthoredVideo()
    {
        var scene = new Scene();
        var settings = new ProjectorSettings
        {
            Image = "Cinema/Still.png", Projection = ProjectionMode.Orthographic, OrthographicSize = 1.1f,
            Aspect = 1.8f, FieldOfView = 33, Near = .3f, Far = 15, Intensity = 4,
            Color = new(.8f, .2f, .4f), ReceiveMask = 0x80000002, CastShadows = false,
            EdgeSoftness = .18f, Vignette = .4f, VolumetricBeam = true,
        };
        var node = scene.CreateProjector("Cinema", settings);
        var video = new VideoSettings { File = "Cinema/Clip.avi", Loop = true, Volume = 0 };
        node.Components = node.Components! with { Video = video };
        node.Transform.Position = new(3, 2, 1);

        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        var restored = copy.Root.Find("Cinema")!;
        Assert.Equal(settings, restored.Projector);
        Assert.Equal(video, restored.Components!.Video);
        Assert.Equal(node.Transform.Position, restored.Transform.Position);
        Assert.Null(restored.Runtime.Projector!.Video);
    }

    [Fact]
    public void BehaviourCreatesChangesAndRemovesTheProjectorConsumedByTheRenderer()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, null!, null);
        var candidates = new List<ProjectorInstance>();
        var script = new ChangeProjector();
        session.Add(scene.Root, script);
        scene.CollectProjectors(candidates);
        var before = Renderer.GpuProjector.Pack(Assert.Single(candidates));
        Assert.Equal(80, before.ColorSoftness.X);
        Assert.Equal(1u, before.CastShadows);

        session.Update(new Time());
        candidates.Clear();
        scene.CollectProjectors(candidates);
        var after = Renderer.GpuProjector.Pack(Assert.Single(candidates));
        Assert.True(after.ViewProjection.M11 < before.ViewProjection.M11);
        Assert.Equal(215, after.ColorSoftness.X);
        Assert.Equal(4u, after.ReceiveMask);
        Assert.Equal(0u, after.CastShadows);
        Assert.Equal(1u, after.VolumetricBeam);

        session.Update(new Time());
        candidates.Clear();
        scene.CollectProjectors(candidates);
        Assert.Empty(candidates);
        Assert.Null(scene.Root.Find("Script projector")!.Projector);
    }

    private sealed class ChangeProjector : Behaviour
    {
        private Node _projector = null!;
        private bool _changed;

        public override void Start() => _projector = Scene.CreateProjector("Script projector", new ProjectorSettings());

        public override void Update(Time time)
        {
            _projector.Projector = _changed ? null : _projector.Projector! with
            {
                FieldOfView = 80, Intensity = 215, ReceiveMask = 4, CastShadows = false, VolumetricBeam = true,
            };
            _changed = true;
        }
    }
}
