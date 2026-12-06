using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal readonly record struct CustomPostFrame(PipelineLayout Layout, DescriptorSetLayout Inputs,
    IReadOnlyList<CustomPostPass> Before, IReadOnlyList<CustomPostPass> After, int Frame, RenderTarget Depth,
    Sampler DepthSampler, float Time);

internal sealed unsafe partial class PostProcess
{
    private CustomTargets? _custom;

    public void ReleaseCustomTargets()
    {
        _custom?.Dispose();
        _custom = null;
    }

    private RenderTarget RecordCustomChain(CommandBuffer cmd, in CustomPostFrame effects, bool hdr,
        ImageView output = default, Extent2D outputExtent = default, Rect2D? outputArea = null, Image outputImage = default)
    {
        var targets = _custom!;
        var passes = hdr ? effects.Before : effects.After;
        var original = hdr ? Hdr : _ldr;
        var previous = original;
        var offset = hdr ? 0 : effects.Before.Count;
        var values = new Vector4(original.Extent.Width, original.Extent.Height, effects.Time, 0);
        var scope = _profiler.Begin(cmd, hdr ? "Custom post HDR" : "Custom post LDR");
        for (var i = 0; i < passes.Count; i++)
        {
            var pass = passes[i];
            var set = targets.Input(effects.Frame, offset + i);
            ShaderParameterBindings.WriteImage(_gd, set, 0, _sampler, original.View);
            ShaderParameterBindings.WriteImage(_gd, set, 1, effects.DepthSampler, effects.Depth.View);
            ShaderParameterBindings.WriteImage(_gd, set, 2, _sampler, previous.View);
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pass.Pipeline(hdr));
            var parameters = pass.ParameterSet(effects.Frame);
            if (output.Handle != 0 && i == passes.Count - 1)
            {
                if (outputArea.HasValue) ImageCommands.ContinueColor(_vk, cmd, outputImage);
                Draw(cmd, output, outputExtent, outputArea.HasValue ? AttachmentLoadOp.Load : AttachmentLoadOp.DontCare,
                    set, values, rect: outputArea, layoutOverride: effects.Layout, parameters: parameters);
                break;
            }

            var target = targets.GetTarget(hdr, i % 2, original.Extent, _outputFormat);
            target.BeginWrite(cmd);
            Draw(cmd, target.View, target.Extent, AttachmentLoadOp.DontCare, set, values,
                layoutOverride: effects.Layout, parameters: parameters);
            target.BeginRead(cmd);
            previous = target;
        }
        _profiler.End(cmd, scope);
        return previous;
    }

    // Each view owns its scratch images. Per-frame descriptor pools give every recorded draw its own
    // bindings, even when several effects share a pipeline or the list is reordered between frames.
    private sealed class CustomTargets(GraphicsDevice gd) : IDisposable
    {
        private sealed record Slot(DescriptorPool Pool, DescriptorSet[] Inputs, DescriptorSet Tone, DescriptorSet Fxaa);

        private readonly Slot?[] _slots = new Slot?[Renderer.FramesInFlight];
        private readonly RenderTarget?[] _hdr = new RenderTarget?[2];
        private readonly RenderTarget?[] _ldr = new RenderTarget?[2];

        public RenderTarget GetTarget(bool hdr, int index, Extent2D extent, Format outputFormat) =>
            (hdr ? _hdr : _ldr)[index] ??= RenderTarget.SampledColor(gd, extent,
                hdr ? RenderTarget.HdrFormat : outputFormat, hdr ? "Custom post HDR scratch" : "Custom post LDR scratch");

        public DescriptorSet Input(int frame, int index) => _slots[frame]!.Inputs[index];
        public DescriptorSet ToneInput(int frame) => _slots[frame]!.Tone;
        public DescriptorSet FxaaInput(int frame) => _slots[frame]!.Fxaa;

        public void Prepare(in CustomPostFrame effects, DescriptorSetLayout standard)
        {
            var count = effects.Before.Count + effects.After.Count;
            var slot = _slots[effects.Frame];
            if (slot is not null && slot.Inputs.Length >= count) return;
            var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, (uint)(count * 3 + 2));
            var create = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = (uint)count + 2,
                PoolSizeCount = 1,
                PPoolSizes = &size,
            };
            gd.Vk.CreateDescriptorPool(gd.Device, in create, null, out var pool).ThrowOnError("Custom post input pool");
            gd.SetName(pool, "Custom post inputs");
            try
            {
                var inputs = new DescriptorSet[count];
                for (var i = 0; i < count; i++) inputs[i] = Allocate(pool, effects.Inputs);
                _slots[effects.Frame] = new Slot(pool, inputs, Allocate(pool, standard), Allocate(pool, standard));
            }
            catch
            {
                gd.Vk.DestroyDescriptorPool(gd.Device, pool, null);
                throw;
            }
            // This slot's fence has signalled before we record its next frame.
            if (slot is not null) gd.Vk.DestroyDescriptorPool(gd.Device, slot.Pool, null);
        }

        private DescriptorSet Allocate(DescriptorPool pool, DescriptorSetLayout layout)
        {
            var info = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo,
                DescriptorPool = pool,
                DescriptorSetCount = 1,
                PSetLayouts = &layout,
            };
            gd.Vk.AllocateDescriptorSets(gd.Device, in info, out var set).ThrowOnError("Custom post input set");
            return set;
        }

        public void Dispose()
        {
            foreach (var slot in _slots)
                if (slot is not null) gd.DeferDestroy(() => gd.Vk.DestroyDescriptorPool(gd.Device, slot.Pool, null));
            foreach (var target in _hdr) target?.Dispose();
            foreach (var target in _ldr) target?.Dispose();
        }
    }
}
