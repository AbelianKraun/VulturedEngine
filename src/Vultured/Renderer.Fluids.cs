using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private FluidRenderer? _fluids;
    private FluidRenderer.Targets? _fluidTargets;
    private OpaqueSceneInputs? _opaqueInputs;
    private readonly List<FluidVolume> _sceneFluids = [];
    private FluidSceneSettings _fluidSettings = new();

    /// <summary>
    /// Draws the particles of every Fluid component that <paramref name="scenes"/> stepped last, in the look of each
    /// component, with the first scene's smoothing settings.
    /// </summary>
    internal void ApplySceneFluids(IReadOnlyList<Scene> scenes)
    {
        _sceneFluids.Clear();
        foreach (var scene in scenes) _sceneFluids.AddRange(scene.FluidVolumes);
        _fluidSettings = scenes.Count > 0 ? scenes[0].Fluids : new();
        if (_sceneFluids.Count > 0)
        {
            _fluids ??= new FluidRenderer(_gd, _frameLayout, OpaqueInputs.Layout, _samples);
            return;
        }
        if (_fluids is null) return;
        _gd.DeferDestroy(_fluids.Dispose);
        _fluids = null;
        ReleaseFluidTargets();
        ReleaseUnusedOpaqueInputs();
    }

    private OpaqueSceneInputs OpaqueInputs => _opaqueInputs ??= new OpaqueSceneInputs(_gd, _samples);

    /// <summary>True when a pass of this frame reads the opaque scene inputs: water surfaces or liquid.</summary>
    private bool UsesOpaqueInputs => _water is { Active: true } || _fluids is { Active: true };

    private void ReleaseUnusedOpaqueInputs()
    {
        if (!UsesOpaqueInputs && _water is null && _fluids is null) _opaqueInputs?.Release();
    }

    private void PrepareFluids() => _fluids?.Prepare(_frameIndex, _sceneFluids, _fluidSettings);

    private void ReleaseFluidTargets()
    {
        _fluidTargets?.Retire();
        _fluidTargets = null;
        foreach (var targets in _viewTargets)
            if (targets is not null)
            {
                targets.Fluid?.Retire();
                targets.Fluid = null;
            }
    }
}
