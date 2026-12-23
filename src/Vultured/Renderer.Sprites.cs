using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private SpriteRenderer _sprites = null!;

    /// <summary>The sprites of the next frame, which <see cref="Application"/> collects from its scenes.</summary>
    internal List<SpriteItem> Sprites { get; } = [];

    private void CreateSprites() => _sprites = new SpriteRenderer(_gd, _pipelineLayout, _samples, _debug, _whiteTexture, _flatNormalMap,
        () => AllocateSet(_materialLayout), ReleaseSet, (set, binding, texture) => WriteImage(set, binding, texture.Sampler, texture.View));

    /// <summary>Packs the view's sprites and adds them to <see cref="Stats"/>. Call it after the view's meshes are classified.</summary>
    private void PrepareSprites(int slot, Camera camera, in Matrix4x4 viewProjection, uint layerMask)
    {
        var (sprites, draws) = _sprites.Prepare(slot, camera, in viewProjection, CollectionsMarshal.AsSpan(Sprites), layerMask, _settings.SpriteSort);
        Stats = Stats with { Sprites = sprites, SpriteDraws = draws, DrawCalls = Stats.DrawCalls + draws };
    }

    private void RecordSprites(CommandBuffer cmd)
    {
        if (Stats.SpriteDraws == 0) return;
        var scope = _profiler.Begin(cmd, "Sprites");
        _sprites.Record(cmd);
        _profiler.End(cmd, scope);
    }
}
