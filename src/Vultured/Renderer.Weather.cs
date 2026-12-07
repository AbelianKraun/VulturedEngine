using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private const uint WeatherDepthSize = 512;
    internal const float WeatherDepthWidth = 64;
    internal const float WeatherDepthRange = 256;
    private const int MaxElectricSegments = 4096;
    private readonly List<RenderItem> _weatherOccluders = [];
    private readonly List<DrawBatch<RenderItem>> _weatherBatches = [];
    private readonly List<GpuBuffer?> _electricBuffers = [];
    private readonly List<PointLight> _weatherLights = [];
    private RenderTarget? _weatherDepth;
    private Pipeline _precipitationPipeline;
    private Pipeline _electricPipeline;
    private WeatherSystem? _weather;
    private WeatherState _weatherState;
    private Frustum? _weatherFrustum;
    private int _electricSlot;
    private int _electricCount;

    public int WeatherOccluders => _weatherOccluders.Count;
    public int ElectricSegments => _electricCount;

    internal static Matrix4x4 WeatherProjection(Vector3 position, out float top)
    {
        const float texel = WeatherDepthWidth / WeatherDepthSize;
        top = MathF.Floor(position.Y) + 112;
        var origin = new Vector3(MathF.Round(position.X / texel) * texel, top, MathF.Round(position.Z / texel) * texel);
        var ortho = Matrix4x4.CreateOrthographic(WeatherDepthWidth, WeatherDepthWidth, 0, WeatherDepthRange);
        ortho.M22 = -ortho.M22; // Vulkan viewport Y.
        return Matrix4x4.CreateLookAt(origin, origin - Vector3.UnitY, -Vector3.UnitZ) * ortho;
    }

    private FrameLighting ApplyWeather(in FrameLighting lighting)
    {
        if (_weather is null) return lighting;
        var weather = _weatherState;
        return lighting with
        {
            CloudCoverage = weather.CloudCoverage,
            CloudDensity = lighting.CloudDensity * float.Lerp(0.8f, 1.65f, weather.CloudDarkness),
            WindVelocity = weather.Wind,
            SunColor = lighting.SunColor * weather.SunIntensity,
            SkyZenith = lighting.SkyZenith * (1 - 0.38f * weather.CloudDarkness),
            SkyHorizon = lighting.SkyHorizon * (1 - 0.38f * weather.CloudDarkness),
        };
    }

    private void PrepareWeather(ref FrameUniforms uniforms, DescriptorSet set, Camera camera)
    {
        _weatherFrustum = null;
        var weather = _weatherState;
        if (_weather is { } system)
        {
            // Smaller authored cloud layers use finer noise so the cloud silhouettes still have detail.
            var scale = Math.Clamp(1500 / Math.Max(1, uniforms.CloudShape.W), 1, 8);
            uniforms.WeatherDrift = new Vector4(system.WindOffset, scale, weather.CloudDarkness);
            var physical = uniforms.PhysicalSunColor;
            uniforms.PhysicalSunColor = new Vector4(physical.AsVector3() * weather.SunIntensity, physical.W);
        }
        if (weather.Rain > 0 || weather.Snow > 0 || weather.Wetness > 0 || weather.SnowCover > 0)
        {
            _weatherDepth ??= RenderTarget.SampledDepth(_gd, new Extent2D(WeatherDepthSize, WeatherDepthSize),
                "Precipitation occlusion", sampledInVertex: true);
            uniforms.WeatherProjection = WeatherProjection(camera.Position, out var top);
            uniforms.Weather = new Vector4(weather.Rain, weather.Snow, weather.Wetness, weather.SnowCover);
            uniforms.WeatherVolume = new Vector4(top, WeatherDepthRange, 0, 0);
            _weatherFrustum = new Frustum(uniforms.WeatherProjection);
            WriteImage(set, 22, _sceneDepthSampler, _weatherDepth.View);
        }
        else
            WriteImage(set, 22, _whiteTexture.Sampler, _whiteTexture.View);

        if (_weather is { Flash: > 0 } storm)
            uniforms.Lightning = new Vector4(storm.StrikePosition, storm.Flash);
    }

    private ReadOnlySpan<PointLight> WeatherLights(ReadOnlySpan<PointLight> authored, ReadOnlySpan<ElectricArcInstance> arcs, uint layers)
    {
        if (arcs.IsEmpty && _weather is not { Flash: > 0 }) return authored;
        _weatherLights.Clear();
        if (_weather is { Flash: > 0 } storm)
        {
            var position = storm.StrikePosition + new Vector3(0, 7, 0);
            _weatherLights.Add(new PointLight(position, new Vector3(0.67f, 0.79f, 1) * (storm.Flash * 32000), 250));
        }
        _weatherLights.AddRange(authored);
        foreach (var arc in arcs)
            if ((arc.Settings.LayerMask & layers) != 0 && arc.Settings.LightRange > 0 && arc.State.Segments.Count > 0)
                _weatherLights.Add(arc.State.Light(arc.Settings));
        return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_weatherLights);
    }

    private void RecordWeatherDepth(CommandBuffer cmd, bool terrainVisible = true)
    {
        if (_weatherFrustum is null || _weatherDepth is not { } target) return;
        var scope = _profiler.Begin(cmd, "Weather occlusion");
        target.BeginWrite(cmd);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = target.View,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(1, 0)),
        };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, target.Extent),
            LayerCount = 1,
            PDepthAttachment = &depth,
        };
        _vk.CmdBeginRendering(cmd, in rendering);
        SetViewport(cmd, target.Extent);
        DrawMeshBatches(cmd, _weatherBatches, MeshPass.Shadow, _shadowPipeline, cascade: -1);
        DrawMeshBatches(cmd, _weatherBatches, MeshPass.ShadowMask, _shadowMaskPipeline, cascade: -1);
        if (terrainVisible) _terrain.RecordWeatherDepth(cmd);
        _vk.CmdEndRendering(cmd);
        target.BeginRead(cmd);
        _profiler.End(cmd, scope);
    }

    internal readonly record struct ElectricInstance(Vector4 StartWidth, Vector4 End, Vector4 Color);

    private void PrepareElectricity(int slot, ReadOnlySpan<ElectricArcInstance> arcs, uint layers = uint.MaxValue)
    {
        _electricSlot = slot;
        _electricCount = 0;
        var storm = _weather is { Flash: > 0 };
        if (arcs.IsEmpty && !storm) return;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (_electricBuffers.Count <= slot) _electricBuffers.Add(null);
        var buffer = _electricBuffers[slot] ??= new GpuBuffer(_gd, (ulong)(MaxElectricSegments * sizeof(ElectricInstance)),
            BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            $"Electric ribbon instances {slot}");
        var target = new Span<ElectricInstance>(buffer.Map(), MaxElectricSegments);
        _electricCount = PackElectricity(target, arcs, layers, Now, _weather);
        Timings.Lap("Electric arc upload (CPU)", start);
    }

    internal static int PackElectricity(Span<ElectricInstance> target, ReadOnlySpan<ElectricArcInstance> arcs,
        uint layers, double seconds, WeatherSystem? weather = null)
    {
        var count = 0;
        if (weather is { Flash: > 0 } active)
            AppendElectricity(target, active.Bolt, new Vector3(0.66f, 0.79f, 1) * (48 * active.Flash), ref count);
        foreach (var arc in arcs)
        {
            if (count == target.Length) break;
            var settings = arc.Settings;
            var state = arc.State;
            if ((settings.LayerMask & layers) == 0 || state.Segments.Count == 0) continue;
            var color = state.Color(settings);
            AppendElectricity(target, state.Segments, color, ref count);
            if (settings.Sparks)
                AppendSparks(target, state.End, color, settings.Seed, seconds, ref count);
        }
        return count;
    }

    private static void AppendElectricity(Span<ElectricInstance> target, IReadOnlyList<ElectricSegment> segments,
        Vector3 color, ref int count)
    {
        for (var i = 0; i < segments.Count && count < target.Length; i++)
        {
            var segment = segments[i];
            target[count++] = new ElectricInstance(new Vector4(segment.Start, segment.Width),
                new Vector4(segment.End, 0), new Vector4(color, 0));
        }
    }

    private static void AppendSparks(Span<ElectricInstance> target, Vector3 position, Vector3 color, int seed,
        double seconds, ref int count)
    {
        for (var i = 0; i < 10 && count < target.Length; i++)
        {
            var t = (float)((seconds + i * 0.153) % 0.43);
            var angle = i * 2.39996f + seed;
            var velocity = new Vector3(MathF.Cos(angle), 1.5f + i * 0.12f, MathF.Sin(angle)) * (0.7f + i * 0.17f);
            var head = position + velocity * t - Vector3.UnitY * (4.9f * t * t);
            var tail = head - (velocity - Vector3.UnitY * (9.8f * t)) * 0.035f;
            target[count++] = new ElectricInstance(new Vector4(tail, 0.012f), new Vector4(head, 0),
                new Vector4(color * (1 - t / 0.43f), 0));
        }
    }

    private bool HasWeatherEffects => _electricCount > 0 || _weatherState.Rain > 0 || _weatherState.Snow > 0;

    private void RecordWeatherEffects(CommandBuffer cmd)
    {
        if (!HasWeatherEffects) return;
        if (_weatherState.Rain > 0 || _weatherState.Snow > 0)
        {
            var scope = _profiler.Begin(cmd, "Precipitation");
            if (_precipitationPipeline.Handle == 0)
                _precipitationPipeline = PipelineFactory.Create(_gd, _pipelineLayout, new PipelineOptions(
                    "precipitation.vert", "precipitation.frag", VertexInput.None, RenderTarget.HdrFormat, _samples,
                    CompareOp.Less, DepthWrite: false, CullModeFlags.None, Blend: BlendMode.Alpha), "Precipitation");
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _precipitationPipeline);
            DrawPrecipitation(cmd, 0, PrecipitationCount(_weatherState.Rain, 9500));
            DrawPrecipitation(cmd, 1, PrecipitationCount(_weatherState.Snow, 6500));
            var splashCount = PrecipitationCount(_weatherState.Rain, 650);
            DrawPrecipitation(cmd, 2, splashCount);
            DrawPrecipitation(cmd, 3, splashCount * 4);
            _profiler.End(cmd, scope);
        }
        if (_electricCount > 0)
        {
            var scope = _profiler.Begin(cmd, "Electric arcs");
            if (_electricPipeline.Handle == 0)
                _electricPipeline = PipelineFactory.Create(_gd, _pipelineLayout, new PipelineOptions(
                    "electric.vert", "electric.frag", VertexInput.ElectricInstance, RenderTarget.HdrFormat, _samples,
                    CompareOp.LessOrEqual, DepthWrite: false, CullModeFlags.None, Blend: BlendMode.Additive), "Electric ribbons");
            var buffer = _electricBuffers[_electricSlot]!.Handle;
            ulong offset = 0;
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _electricPipeline);
            _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
            _vk.CmdDraw(cmd, 6, (uint)_electricCount, 0, 0);
            _profiler.End(cmd, scope);
        }
    }

    private static uint PrecipitationCount(float intensity, int capacity) =>
        (uint)Math.Clamp((int)MathF.Ceiling(intensity * capacity), 0, capacity);

    private void DrawPrecipitation(CommandBuffer cmd, int kind, uint count)
    {
        if (count == 0) return;
        _vk.CmdPushConstants(cmd, _pipelineLayout, AllStages, 0, sizeof(int), &kind);
        _vk.CmdDraw(cmd, 6, count, 0, 0);
    }

    private void ReleaseWeatherResources()
    {
        _weatherDepth?.Dispose();
        _weatherDepth = null;
        foreach (var buffer in _electricBuffers) buffer?.Dispose();
        _electricBuffers.Clear();
        _weatherOccluders.Clear();
        _weatherBatches.Clear();
        _weatherLights.Clear();
        _weather = null;
        _weatherState = default;
        _weatherFrustum = null;
        _electricCount = 0;
    }

    private void DisposeWeather()
    {
        ReleaseWeatherResources();
        if (_precipitationPipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _precipitationPipeline, null);
        if (_electricPipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _electricPipeline, null);
    }
}
