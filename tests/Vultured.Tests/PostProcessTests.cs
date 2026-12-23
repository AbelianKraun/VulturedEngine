using System.Numerics;
using System.Runtime.InteropServices;
using Xunit;

namespace Vultured.Tests;

public sealed class PostProcessTests
{
    [Fact]
    public void PostUniformsPackTheSceneGradingAndFollowScriptChanges()
    {
        // Vesper Lane's look: a cold, desaturated grade with vignette and grain over a faint bloom.
        var rendering = new SceneRendering { Exposure = 1, BloomStrength = 0.075f };
        var post = rendering.PostProcessing;
        post.Contrast = 1.12f;
        post.Saturation = 0.52f;
        post.Temperature = -0.18f;
        post.Vignette = 0.42f;
        post.FilmGrain = 0.055f;

        var packed = PostUniforms.Create(post, rendering.Exposure, rendering.BloomStrength, PostUniforms.GrainPeriod + 3);
        Assert.Equal(new Vector4(1.12f, 0.52f, -0.18f, 1), packed.Grade);
        Assert.Equal(new Vector4(0.42f, 0.055f, 3, 0), packed.Finish);
        Assert.Equal(0.075f / PostUniforms.BloomLevels, packed.Effects.X, 6);
        Assert.Equal(1, packed.Effects.Y);

        // The ending's script drains the colour and warms the picture; turning FXAA off skips that pass.
        post.Saturation = 0.1f;
        post.Temperature = 0.3f;
        post.Fxaa = false;
        rendering.BloomStrength = 0;
        packed = PostUniforms.Create(post, rendering.Exposure, rendering.BloomStrength, 4);
        Assert.Equal(new Vector4(1.12f, 0.1f, 0.3f, 1), packed.Grade);
        Assert.Equal(Vector4.Zero, packed.Effects);
        // webgpu.js reads the eight vectors as 32 floats, and mesh.wgsl's TonePass has their layout.
        Assert.Equal(128, Marshal.SizeOf<PostUniforms>());
    }

    [Fact]
    public void ThinLensHasSignedCircleOfConfusionAndScalesWithAperture()
    {
        var settings = new PostProcessSettings { FocusDistance = 5, Aperture = 2, FocalLength = 100 };
        var lens = PostProcessMath.Lens(settings, 720);

        Assert.Equal(0, PostProcessMath.CircleOfConfusion(5, 5, lens));
        Assert.Equal(-15.306f, PostProcessMath.CircleOfConfusion(2.5f, 5, lens), 3);
        Assert.Equal(7.653f, PostProcessMath.CircleOfConfusion(10, 5, lens), 3);
        Assert.Equal(-PostProcessMath.MaxBokehRadius, PostProcessMath.CircleOfConfusion(0.1f, 5, lens));

        settings.Aperture = 4;
        var stoppedDown = PostProcessMath.Lens(settings, 720);
        Assert.Equal(lens.Z / 2, stoppedDown.Z);
        Assert.Equal(lens.Z, PostProcessMath.Lens(settings, 1440).Z);
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void VulkanDepthLinearizesToViewDistance(ProjectionMode mode)
    {
        var camera = new Camera { Projection = mode, Near = 0.1f, Far = 100 };
        var projection = camera.ProjectionMatrix(1.7f);
        var parameters = PostProcessMath.DepthParameters(in projection);
        foreach (var depth in new[] { 0.1f, 2f, 20f, 100f })
        {
            var clip = Vector4.Transform(new Vector4(0, 0, -depth, 1), projection);
            Assert.InRange(PostProcessMath.ViewDepth(clip.Z / clip.W, parameters), depth - 0.01f, depth + 0.01f);
        }
    }

    [Fact]
    public void MotionRadiusUsesHalfShutterAndClampsInvalidSettings()
    {
        const float frame = PostProcessMath.MotionReferenceSeconds;
        var settings = new PostProcessSettings { ShutterAngle = 180, MotionBlurMaxRadius = 100 };
        Assert.Equal(new Vector2(0.25f, PostProcessMath.MaxMotionRadius), PostProcessMath.ExposureParameters(settings, frame));
        settings.ShutterAngle = -1;
        settings.MotionBlurMaxRadius = float.NaN;
        Assert.Equal(new Vector2(0, 16), PostProcessMath.ExposureParameters(settings, frame));
    }

    [Theory]
    [InlineData(1f / 30)]
    [InlineData(1f / 144)]
    [InlineData(1f / 165)]
    [InlineData(1f / 240)]
    public void MotionStreakOfAMovingObjectKeepsItsLengthAtAnyFrameRate(float frameSeconds)
    {
        // An object crossing the screen at 600 pixels per second, under a 180 degree shutter.
        const float speed = 600;
        const float reference = PostProcessMath.MotionReferenceSeconds;
        var settings = new PostProcessSettings { ShutterAngle = 180, MotionBlurMaxRadius = 48 };
        var atReference = speed * reference * PostProcessMath.ExposureParameters(settings, reference).X;
        var streak = speed * frameSeconds * PostProcessMath.ExposureParameters(settings, frameSeconds).X;
        Assert.Equal(2.5f, atReference, 3);
        Assert.Equal(atReference, streak, 3);
    }

    [Fact]
    public void MotionHistoryUsesOnlyThePreviousFrameOfTheSameView()
    {
        var history = new ViewMotionHistory();
        var camera = new Camera();
        var view = new object();
        var projection = camera.ProjectionMatrix(1.5f);
        var first = camera.ViewMatrix * projection;
        camera.Position += Vector3.UnitX;
        var second = camera.ViewMatrix * projection;

        Assert.Equal((first, false), history.Advance(view, camera, 1, 0, projection, first));
        Assert.Equal((first, true), history.Advance(view, camera, 2, 0, projection, second));
        Assert.Equal((second, false), history.Advance(view, camera, 3, 1, projection, second));
        Assert.Equal((first, false), history.Advance(view, camera, 5, 1, projection, first));
        Assert.Equal((second, false), history.Advance(new object(), camera, 6, 1, projection, second));
    }
}
