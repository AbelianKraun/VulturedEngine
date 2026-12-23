using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured.Tests;

/// <summary>A main camera that a behaviour switches to an orthographic projection is lit as one.</summary>
public sealed class OrthographicLightingTests
{
    private const float Size = 6;
    private static readonly Extent2D Wide = new(1600, 800);
    private const float Aspect = 2;

    private sealed class Flat : Behaviour
    {
        public override void Start()
        {
            var camera = Scene.MainCamera;
            camera.Projection = ProjectionMode.Orthographic;
            camera.OrthographicSize = Size;
            camera.Position = new Vector3(0, 0, 20);
            camera.LookAt(Vector3.Zero);
            camera.Far = 100;
        }
    }

    private static Camera ScriptedCamera()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Flat());
        session.Update(new Time());
        return scene.MainCamera;
    }

    [Fact]
    public void The_frame_measures_view_depth_along_the_camera_axis()
    {
        var plane = Renderer.FrameUniforms.ForCamera(ScriptedCamera(), Wide).OrthographicViewDepth;
        Assert.Equal(17, Vector4.Dot(plane, new Vector4(5, -2, 3, 1)), 4);
    }

    [Fact]
    public void Soft_particles_read_the_view_depth_of_the_surface_behind_them()
    {
        // viewDepthAt in soft_particles.glsl: the depth buffer value back to a position, then to a depth.
        var frame = Renderer.FrameUniforms.ForCamera(ScriptedCamera(), Wide);
        var clip = Vector4.Transform(new Vector4(4, -3, 8, 1), frame.ViewProjection);
        var position = Vector4.Transform(clip / clip.W, frame.InverseViewProjection);
        Assert.Equal(12, Vector4.Dot(frame.OrthographicViewDepth, position), 3);
    }

    [Fact]
    public void The_web_frame_marks_the_projection_with_its_far_plane()
    {
        Assert.Equal(new Vector4(640, 360, 0.1f, 100), WebSceneRendering.Viewport(ScriptedCamera(), 640, 360));
        Assert.Equal(0, WebSceneRendering.Viewport(new Camera(), 640, 360).W);
    }

    [Fact]
    public void A_point_light_reaches_the_clusters_under_the_surfaces_it_lights()
    {
        var camera = ScriptedCamera();
        var light = new Vector3(9, 4, 1);
        var ranges = new ClusterRange[LightClusters.Count];
        new ClusterAssigner().Assign(ClusterView.For(camera, Aspect),
            [new ViewSphere(Vector3.Transform(light, camera.ViewMatrix), 3)], ranges, new uint[1 << 16]);

        Assert.Equal(1u, ranges[ClusterOf(camera, new Vector3(9, 4, 0))].Count);
        Assert.Equal(1u, ranges[ClusterOf(camera, new Vector3(7.5f, 3, 0))].Count);
        Assert.Equal(0u, ranges[ClusterOf(camera, new Vector3(-9, -4, 0))].Count);
    }

    // lightCluster in surface_lighting.glsl: the screen tile, and the slice of the view depth.
    private static int ClusterOf(Camera camera, Vector3 world)
    {
        var frame = Renderer.FrameUniforms.ForCamera(camera, Wide);
        var clip = Vector4.Transform(new Vector4(world, 1), frame.ViewProjection);
        var depth = Vector4.Dot(frame.OrthographicViewDepth, new Vector4(world, 1));
        return LightClusters.Index((int)((clip.X * 0.5f + 0.5f) * LightClusters.TilesX), (int)((clip.Y * 0.5f + 0.5f) * LightClusters.TilesY),
            LightClusters.SliceOf(depth, camera.Near, camera.Far));
    }

    [Fact]
    public void Sun_cascades_cover_the_whole_orthographic_view()
    {
        var camera = ScriptedCamera();
        var frame = Renderer.FrameUniforms.ForCamera(camera, Wide);
        Renderer.FillShadowUniforms(ref frame, camera, Wide, distance: 60, Vector3.Normalize(new Vector3(0.3f, -1, -0.4f)));

        var near = camera.Near;
        for (var cascade = 0; cascade < ShadowCascades.Count; cascade++)
        {
            var far = frame.CascadeSplits[cascade];
            foreach (var depth in (float[])[near, far])
            foreach (var x in (float[])[-Size * Aspect, Size * Aspect])
            foreach (var y in (float[])[-Size, Size])
            {
                var clip = Vector4.Transform(new Vector4(x, y, 20 - depth, 1), frame.LightViewProjection[cascade]);
                Assert.True(MathF.Abs(clip.X) <= 1 && MathF.Abs(clip.Y) <= 1 && clip.Z is >= 0 and <= 1,
                    $"Cascade {cascade} misses the corner ({x}, {y}) at depth {depth}: {clip}");
            }
            near = far;
        }
    }
}
