using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CloudConstants
    {
        public Matrix4x4 PreviousViewProjection;
        public Vector4 PreviousCamera;
        public Vector4 WindDeltaAndJitter;
    }

    private readonly CloudHistory _cloudHistory = new();
    private readonly DescriptorSet[] _cloudSets = new DescriptorSet[2];
    private readonly RenderTarget[] _cloudAccumulated = new RenderTarget[2];
    private readonly RenderTarget[] _cloudDistance = new RenderTarget[2];
    private RenderTarget _cloudRaw = null!;
    private CloudNoiseVolume _cloudShapeNoise = null!;
    private CloudNoiseVolume _cloudDetailNoise = null!;
    private Sampler _cloudNoiseSampler, _cloudLinearSampler, _cloudNearestSampler;
    private Pipeline _cloudMarchPipeline, _cloudTemporalPipeline;
    private CloudConstants _cloudConstants;
    private int _cloudWriteIndex;
    private bool _drawClouds;
    private bool _cloudTargetsNeedInitialization;

    /// <summary>Discards temporal cloud samples before a scripted camera cut.</summary>
    public void ResetCloudHistory() => _cloudHistory.Reset();

    private SampleCountFlags ChooseSceneSamples(int requested)
    {
        var limit = Math.Min(requested, (int)_gd.MaxSampleCount);
        if (limit < 2) return SampleCountFlags.Count1Bit;
        _vk.GetPhysicalDeviceImageFormatProperties(_gd.PhysicalDevice, RenderTarget.DepthFormat, ImageType.Type2D,
            ImageTiling.Optimal, ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
            ImageCreateFlags.None, out var depth).ThrowOnError("vkGetPhysicalDeviceImageFormatProperties (scene depth)");
        var result = _vk.GetPhysicalDeviceImageFormatProperties(_gd.PhysicalDevice, RenderTarget.HdrFormat, ImageType.Type2D,
            ImageTiling.Optimal, ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransientAttachmentBit,
            ImageCreateFlags.None, out var color);
        if (result == Result.ErrorFormatNotSupported) return SampleCountFlags.Count1Bit;
        result.ThrowOnError("vkGetPhysicalDeviceImageFormatProperties (scene color)");
        var supported = depth.SampleCounts & color.SampleCounts;
        foreach (var count in (ReadOnlySpan<SampleCountFlags>)
                 [SampleCountFlags.Count8Bit, SampleCountFlags.Count4Bit, SampleCountFlags.Count2Bit])
            if ((int)count <= limit && (supported & count) != 0) return count;
        return SampleCountFlags.Count1Bit;
    }

    private void CreateClouds()
    {
        _cloudShapeNoise = new CloudNoiseVolume(_gd, CloudNoise.ShapeSize, CloudNoise.Shape.Value, "Cloud Perlin-Worley shape");
        _cloudDetailNoise = new CloudNoiseVolume(_gd, CloudNoise.DetailSize, CloudNoise.Detail.Value, "Cloud Worley detail");
        _cloudNoiseSampler = CreateCloudSampler(Filter.Linear, SamplerAddressMode.Repeat, "Cloud noise sampler");
        _cloudLinearSampler = CreateCloudSampler(Filter.Linear, SamplerAddressMode.ClampToEdge, "Cloud radiance sampler");
        _cloudNearestSampler = CreateCloudSampler(Filter.Nearest, SamplerAddressMode.ClampToEdge, "Cloud depth sampler");
        foreach (var frame in _frames)
        {
            WriteImage(frame.DescriptorSet, 14, _cloudNoiseSampler, _cloudShapeNoise.View);
            WriteImage(frame.DescriptorSet, 15, _cloudNoiseSampler, _cloudDetailNoise.View);
        }

        var marchShader = _samples == SampleCountFlags.Count1Bit ? "cloud_march.frag" : "cloud_march_msaa.frag";
        var pass = new PipelineOptions("fullscreen.vert", marchShader, VertexInput.None, RenderTarget.HdrFormat);
        _cloudMarchPipeline = PipelineFactory.Create(_gd, _pipelineLayout, pass with { SecondaryColorFormat = Format.R32Sfloat });
        _cloudTemporalPipeline = PipelineFactory.Create(_gd, _pipelineLayout, pass with { FragmentShader = "cloud_temporal.frag" });
        for (var i = 0; i < _cloudSets.Length; i++) _cloudSets[i] = AllocateSet(_materialLayout);
        CreateCloudTargets();
    }

    private Sampler CreateCloudSampler(Filter filter, SamplerAddressMode address, string name)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            AddressModeU = address,
            AddressModeV = address,
            AddressModeW = address,
        };
        _vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        _gd.SetName(sampler, name);
        return sampler;
    }

    private void CreateCloudTargets()
    {
        var size = _swapchain.Extent;
        var extent = new Extent2D(CloudHistory.HalfExtent(size.Width), CloudHistory.HalfExtent(size.Height));
        _cloudRaw = RenderTarget.SampledColor(_gd, extent, RenderTarget.HdrFormat, "Cloud march");
        for (var i = 0; i < _cloudSets.Length; i++)
        {
            _cloudAccumulated[i] = RenderTarget.SampledColor(_gd, extent, RenderTarget.HdrFormat, $"Cloud history {i}");
            _cloudDistance[i] = RenderTarget.SampledColor(_gd, extent, Format.R32Sfloat, $"Cloud distance {i}");
        }

        for (var i = 0; i < _cloudSets.Length; i++)
        {
            // Set i writes slot i during accumulation and reads slot i ^ 1 as history.
            // Sky composition binds the opposite set to sample the slot just written.
            var set = _cloudSets[i];
            WriteImage(set, 0, _cloudNearestSampler, _cloudRaw.View);
            WriteImage(set, 1, _cloudNearestSampler, _cloudDistance[i].View);
            WriteImage(set, 2, _cloudLinearSampler, _cloudAccumulated[i ^ 1].View);
            WriteImage(set, 3, _cloudNearestSampler, _cloudDistance[i ^ 1].View);
            WriteImage(set, 4, _cloudNearestSampler, _depth.View);
        }
        ResetCloudHistory();
        _cloudTargetsNeedInitialization = true;
    }

    private void PrepareClouds(Camera camera, in FrameUniforms uniforms)
    {
        var shape = uniforms.CloudShape;
        _drawClouds = _skybox is null && shape.X > 0 && shape.Y > 0 && shape.W > 0;
        if (!_drawClouds)
        {
            ResetCloudHistory();
            return;
        }

        var wind = uniforms.CloudWind;
        var drift = uniforms.WeatherDrift.Z > 0
            ? new Vector2(uniforms.WeatherDrift.X, uniforms.WeatherDrift.Y)
            : new Vector2(wind.X, wind.Y) * wind.Z;
        var current = new CloudView(uniforms.ViewProjection, camera.Position, camera.Forward, camera.FieldOfView, shape, drift);
        var (previous, valid, writeIndex, jitterFrame) = _cloudHistory.Advance(in current);
        var delta = previous.Drift - drift;
        _cloudWriteIndex = writeIndex;
        _cloudConstants = new CloudConstants
        {
            PreviousViewProjection = previous.ViewProjection,
            PreviousCamera = new Vector4(previous.Position, valid ? 1 : 0),
            WindDeltaAndJitter = new Vector4(delta.X, 0, delta.Y, jitterFrame),
        };
    }

    private void InitializeCloudTargets(CommandBuffer cmd)
    {
        if (!_cloudTargetsNeedInitialization) return;
        // Descriptors need matching layouts even on the first frame, when the shader skips history.
        foreach (var target in _cloudAccumulated) target.BeginRead(cmd);
        foreach (var target in _cloudDistance) target.BeginRead(cmd);
        _cloudTargetsNeedInitialization = false;
    }

    private void RecordClouds(CommandBuffer cmd)
    {
        var scope = _profiler.Begin(cmd, "Cloud march");
        _depth.BeginRead(cmd);
        var distance = _cloudDistance[_cloudWriteIndex];
        var accumulation = _cloudAccumulated[_cloudWriteIndex];
        _cloudRaw.BeginWrite(cmd);
        distance.BeginWrite(cmd);
        SetViewport(cmd, _cloudRaw.Extent);
        var set = _cloudSets[_cloudWriteIndex];
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 1, 1, in set, 0, null);
        var constants = _cloudConstants;
        _vk.CmdPushConstants(cmd, _pipelineLayout, AllStages, 0, (uint)sizeof(CloudConstants), &constants);

        var attachments = stackalloc RenderingAttachmentInfo[] { CloudAttachment(_cloudRaw), CloudAttachment(distance) };
        DrawCloudPass(_cloudMarchPipeline, 2);
        _profiler.End(cmd, scope);

        scope = _profiler.Begin(cmd, "Cloud temporal");
        _cloudRaw.BeginRead(cmd);
        distance.BeginRead(cmd);
        accumulation.BeginWrite(cmd);
        attachments[0] = CloudAttachment(accumulation);
        DrawCloudPass(_cloudTemporalPipeline, 1);
        accumulation.BeginRead(cmd);
        _profiler.End(cmd, scope);

        void DrawCloudPass(Pipeline pipeline, uint colorCount)
        {
            var rendering = new RenderingInfo
            {
                SType = StructureType.RenderingInfo,
                RenderArea = new Rect2D(default, _cloudRaw.Extent),
                LayerCount = 1,
                ColorAttachmentCount = colorCount,
                PColorAttachments = attachments,
            };
            _vk.CmdBeginRendering(cmd, in rendering);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
            _vk.CmdDraw(cmd, 3, 1, 0, 0);
            _vk.CmdEndRendering(cmd);
        }
    }

    private static RenderingAttachmentInfo CloudAttachment(RenderTarget target) => new()
    {
        SType = StructureType.RenderingAttachmentInfo,
        ImageView = target.View,
        ImageLayout = ImageLayout.ColorAttachmentOptimal,
        LoadOp = AttachmentLoadOp.DontCare,
        StoreOp = AttachmentStoreOp.Store,
    };

    private void DestroyCloudTargets()
    {
        _cloudRaw.Dispose();
        foreach (var target in _cloudAccumulated) target.Dispose();
        foreach (var target in _cloudDistance) target.Dispose();
    }

    private void DisposeClouds()
    {
        DestroyCloudTargets();
        _cloudShapeNoise.Dispose();
        _cloudDetailNoise.Dispose();
        _vk.DestroySampler(_gd.Device, _cloudNoiseSampler, null);
        _vk.DestroySampler(_gd.Device, _cloudLinearSampler, null);
        _vk.DestroySampler(_gd.Device, _cloudNearestSampler, null);
        _vk.DestroyPipeline(_gd.Device, _cloudMarchPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _cloudTemporalPipeline, null);
    }
}
