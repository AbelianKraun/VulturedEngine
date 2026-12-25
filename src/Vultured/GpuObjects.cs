using System.Collections.Concurrent;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What a frame capture has to know of an image view, which Vulkan does not tell.</summary>
internal sealed record ViewInfo(string Name, Image Image, Format Format, uint Width, uint Height, uint Depth, SampleCountFlags Samples, ImageSubresourceRange Range)
{
    public bool IsDepth => (Range.AspectMask & ImageAspectFlags.DepthBit) != 0;
    public Extent2D Extent => new(Math.Max(1, Width >> (int)Range.BaseMipLevel), Math.Max(1, Height >> (int)Range.BaseMipLevel));
}

/// <summary>An image in a descriptor set.</summary>
internal readonly record struct BoundImage(DescriptorType Type, ImageView View, ImageLayout Layout);

/// <summary>
/// The names and settings behind the Vulkan handles of a frame capture. The targets and pipelines of the engine enter
/// themselves when they are made. With <see cref="Tracking"/> every image and descriptor write enters too, through
/// <see cref="VulkanHooks"/>.
/// </summary>
internal sealed class GpuObjects(bool tracking)
{
    private readonly ConcurrentDictionary<ulong, ViewInfo> _views = new();
    private readonly ConcurrentDictionary<ulong, (string Name, PipelineOptions? Options)> _pipelines = new();
    private readonly ConcurrentDictionary<ulong, ImageCreateInfo> _images = new();
    /// <summary>By image, one for each layer of each mip.</summary>
    private readonly ConcurrentDictionary<ulong, ImageLayout[]> _layouts = new();
    private readonly ConcurrentDictionary<(ObjectType, ulong), string> _names = new();
    private readonly ConcurrentDictionary<ulong, ConcurrentDictionary<(uint Binding, uint Element), BoundImage>> _sets = new();

    /// <summary>Whether bound textures are known and images can be read back. Costs a little on every descriptor write.</summary>
    public bool Tracking => tracking;

    public void Add(ImageView view, ViewInfo info) => _views[view.Handle] = info;
    public void Remove(ImageView view) => _views.TryRemove(view.Handle, out _);

    public ViewInfo? View(ImageView view) => !_views.TryGetValue(view.Handle, out var info) ? null
        : info.Name.Length > 0 ? info
        : info with { Name = Clean(_names.GetValueOrDefault((ObjectType.ImageView, view.Handle)) ?? _names.GetValueOrDefault((ObjectType.Image, info.Image.Handle)) ?? "Unnamed image") };

    public void Add(Pipeline pipeline, string name, PipelineOptions? options = null) => _pipelines[pipeline.Handle] = (name, options);
    public (string Name, PipelineOptions? Options) Pipeline(Pipeline pipeline) => _pipelines.TryGetValue(pipeline.Handle, out var info) ? info
        : ("Unnamed pipeline", null);

    public void SetName(ObjectType type, ulong handle, string name)
    {
        if (type == ObjectType.Pipeline) _pipelines[handle] = (name, null);
        else if (tracking && type is ObjectType.Image or ObjectType.ImageView) _names[(type, handle)] = name;
    }

    private static string Clean(string name) => name.EndsWith(" view", StringComparison.Ordinal) ? name[..^5] : name;

    // The rest arrives from the hooks.

    public void Created(Image image, in ImageCreateInfo info)
    {
        _images[image.Handle] = info;
        _layouts[image.Handle] = new ImageLayout[info.MipLevels * info.ArrayLayers];
    }

    /// <summary>
    /// Follows a layout change. What is recorded first also runs first, so this is the layout at the end of what was recorded.
    /// </summary>
    public void Moved(in ImageMemoryBarrier2 barrier)
    {
        if (barrier.OldLayout == barrier.NewLayout || !_layouts.TryGetValue(barrier.Image.Handle, out var layouts)) return;
        var info = _images[barrier.Image.Handle];
        ref readonly var range = ref barrier.SubresourceRange;
        // The marker for all that remain is the largest number.
        var mips = Math.Min(range.LevelCount, info.MipLevels - range.BaseMipLevel);
        var layers = Math.Min(range.LayerCount, info.ArrayLayers - range.BaseArrayLayer);
        for (var mip = range.BaseMipLevel; mip < range.BaseMipLevel + mips; mip++)
            Array.Fill(layouts, barrier.NewLayout, (int)(mip * info.ArrayLayers + range.BaseArrayLayer), (int)layers);
    }

    /// <summary>
    /// The layout an image has now, or <paramref name="stated"/> for one of the window. A descriptor states the layout for
    /// the time its shader runs, and the image can be a target meanwhile.
    /// </summary>
    public ImageLayout Layout(Image image, uint mip, uint layer, ImageLayout stated) =>
        _layouts.TryGetValue(image.Handle, out var layouts) ? layouts[mip * _images[image.Handle].ArrayLayers + layer] : stated;

    public void Destroyed(Image image)
    {
        _images.TryRemove(image.Handle, out _);
        _layouts.TryRemove(image.Handle, out _);
        _names.TryRemove((ObjectType.Image, image.Handle), out _);
    }

    public void Created(ImageView view, in ImageViewCreateInfo info)
    {
        // The swapchain makes its own images, and enters its views itself.
        if (!_images.TryGetValue(info.Image.Handle, out var image)) return;
        Add(view, new("", info.Image, info.Format, image.Extent.Width, image.Extent.Height, image.Extent.Depth, image.Samples, info.SubresourceRange));
    }

    public void Destroyed(ImageView view)
    {
        Remove(view);
        _names.TryRemove((ObjectType.ImageView, view.Handle), out _);
    }

    /// <summary>The handle of a set is used again after its pool is gone.</summary>
    public void Allocated(DescriptorSet set) => _sets.TryRemove(set.Handle, out _);

    public unsafe void Written(uint writes, WriteDescriptorSet* write, uint copies, CopyDescriptorSet* copy)
    {
        for (var i = 0; i < writes; i++)
        {
            ref readonly var one = ref write[i];
            if (one.PImageInfo is null || one.DescriptorType is not (DescriptorType.CombinedImageSampler or DescriptorType.SampledImage or DescriptorType.StorageImage)) continue;
            var set = _sets.GetOrAdd(one.DstSet.Handle, static _ => new());
            for (uint element = 0; element < one.DescriptorCount; element++)
                set[(one.DstBinding, one.DstArrayElement + element)] = new(one.DescriptorType, one.PImageInfo[element].ImageView, one.PImageInfo[element].ImageLayout);
        }
        for (var i = 0; i < copies; i++)
        {
            ref readonly var one = ref copy[i];
            if (!_sets.TryGetValue(one.SrcSet.Handle, out var source)) continue;
            var set = _sets.GetOrAdd(one.DstSet.Handle, static _ => new());
            for (uint element = 0; element < one.DescriptorCount; element++)
                if (source.TryGetValue((one.SrcBinding, one.SrcArrayElement + element), out var bound))
                    set[(one.DstBinding, one.DstArrayElement + element)] = bound;
        }
    }

    /// <summary>The images of a set in the order of its bindings.</summary>
    public IEnumerable<(uint Binding, uint Element, BoundImage Image)> Images(DescriptorSet set) =>
        _sets.TryGetValue(set.Handle, out var images) ? images.OrderBy(entry => entry.Key).Select(entry => (entry.Key.Binding, entry.Key.Element, entry.Value)) : [];
}
