using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private WaterRenderer? _water;
    private double? _lastWaterFrame;
    private Scene? _oceanScene;
    private WaterBody? _sceneOcean;
    private OceanSettings? _sceneOceanSettings;

    internal void ApplySceneOcean(Scene scene)
    {
        var settings = scene.Ocean;
        if (ReferenceEquals(scene, _oceanScene) && _sceneOceanSettings == settings) return;
        if (_sceneOcean is { } existing && (settings is null || !ReferenceEquals(scene, _oceanScene)))
        {
            RemoveWater(existing);
            _sceneOcean = null;
        }
        if (settings is not null)
        {
            if (_sceneOcean is null)
            {
                var body = WaterBody.Ocean(settings.Elevation);
                body.ApplyOceanSettings(settings);
                AddWater(body);
                _sceneOcean = body;
            }
            else _sceneOcean.ApplyOceanSettings(settings);
        }
        _oceanScene = settings is null ? null : scene;
        _sceneOceanSettings = settings;
    }
    internal IEnumerable<WaterBody> Oceans => _water?.Oceans ?? Enumerable.Empty<WaterBody>();

    /// <summary>Registers a water body. Use the render thread, as with other renderer resources.</summary>
    public void AddWater(WaterBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (ReferenceEquals(body.Owner, this)) return;
        if (body.Owner is not null) throw new InvalidOperationException("The water body belongs to another renderer.");
        if (!_gd.GraphicsQueueSupportsCompute)
            throw new NotSupportedException("Water requires compute support on the graphics/present queue.");
        _water ??= new WaterRenderer(_gd, _frameLayout, _samples);
        _water.Add(body, _flatNormalMap);
        body.Owner = this;
    }

    /// <summary>Stops drawing the water body and releases its GPU resources after frames in flight finish.</summary>
    public bool RemoveWater(WaterBody body)
    {
        if (_water is not { } water || !water.Remove(body)) return false;
        if (!water.Active)
        {
            _water = null;
            _gd.DeferDestroy(water.Dispose);
        }
        return true;
    }

    private void RecordWaterSimulation(CommandBuffer cmd)
    {
        if (_water is not { Active: true } water)
        {
            _lastWaterFrame = null;
            return;
        }

        var now = Now;
        var delta = FrameDeltaSeconds ?? (float)(now - (_lastWaterFrame ?? now));
        _lastWaterFrame = now;
        delta = float.IsFinite(delta) ? MathF.Max(0, delta) : 0;
        water.RecordSimulation(cmd, delta);
        water.RecordOceanSimulation(cmd, delta, _profiler);
    }
}
