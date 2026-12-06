using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly Pipeline _outlineHull;
    private readonly List<DrawBatch<RenderItem>> _outlineBatches = [];

    private OutlineSettings Outlines => _settings.Outlines;

    private int PrepareOutlineBatches()
    {
        _outlineBatches.Clear();
        if (Outlines.InvertedHull)
            foreach (var batch in _opaqueBatches)
                if (ToonMath.Width(batch.Representative.Material.OutlineWidth) > 0)
                    _outlineBatches.Add(batch);
        return _outlineBatches.Count;
    }

    private void RecordOutlineHulls(CommandBuffer cmd)
    {
        if (_outlineBatches.Count == 0) return;
        var scope = _profiler.Begin(cmd, "Inverted hull outlines");
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _outlineHull);
        Material? material = null;
        Mesh? mesh = null;
        foreach (var batch in _outlineBatches)
            DrawBatch(cmd, batch, bindMaterial: true, ref material, ref mesh);
        _profiler.End(cmd, scope);
    }

    private void RecordScreenOutlines(CommandBuffer cmd, RenderTarget hdr)
    {
        if (Outlines.HasScreenPass)
            _screenPasses!.RecordOutline(cmd, hdr, _frameIndex, Outlines, _profiler);
    }
}
