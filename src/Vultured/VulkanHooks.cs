using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Vultured;

/// <summary>
/// Puts functions of the engine in front of Vulkan's while a frame is captured, by exchanging the table of function
/// pointers that every caller of <see cref="Vk"/> goes through. So a capture sees every draw, whoever records it, and a
/// frame without one calls the driver directly.
/// </summary>
internal sealed unsafe class VulkanHooks
{
    private readonly Vk _vk;
    private readonly INativeContext _driver;
    private IVTable? _recordingTable;

    // Vulkan calls back without an object, so what the functions need is static. A process has one device at a time.
    private static GpuObjects? s_objects;
    private static FrameRecorder? s_recorder;

    /// <summary>Call once the device exists. With <see cref="GpuObjects.Tracking"/> images and descriptors are followed from here on.</summary>
    public VulkanHooks(Vk vk, GpuObjects objects)
    {
        (_vk, _driver) = (vk, vk.Context);
        s_recorder = null;
        s_objects = objects.Tracking ? objects : null;
        if (objects.Tracking) SwapTable(vk, Table(recording: false));
    }

    /// <summary>Sends what is recorded from here on to <paramref name="recorder"/>, until the result is disposed.</summary>
    public Session Listen(FrameRecorder recorder)
    {
        _recordingTable ??= Table(recording: true);
        s_recorder = recorder;
        return new(_vk, SwapTable(_vk, _recordingTable));
    }

    internal sealed class Session(Vk vk, IVTable before) : IDisposable
    {
        public void Dispose()
        {
            SwapTable(vk, before);
            s_recorder = null;
        }
    }

    private IVTable Table(bool recording)
    {
        var hooks = new Dictionary<string, nint>(StringComparer.Ordinal);
        if (s_objects is not null)
        {
            s_createImage = (delegate* unmanaged<Device, ImageCreateInfo*, AllocationCallbacks*, Image*, Result>)Driver("vkCreateImage");
            s_destroyImage = (delegate* unmanaged<Device, Image, AllocationCallbacks*, void>)Driver("vkDestroyImage");
            s_createImageView = (delegate* unmanaged<Device, ImageViewCreateInfo*, AllocationCallbacks*, ImageView*, Result>)Driver("vkCreateImageView");
            s_destroyImageView = (delegate* unmanaged<Device, ImageView, AllocationCallbacks*, void>)Driver("vkDestroyImageView");
            s_updateDescriptorSets = (delegate* unmanaged<Device, uint, WriteDescriptorSet*, uint, CopyDescriptorSet*, void>)Driver("vkUpdateDescriptorSets");
            s_allocateDescriptorSets = (delegate* unmanaged<Device, DescriptorSetAllocateInfo*, DescriptorSet*, Result>)Driver("vkAllocateDescriptorSets");
            hooks["vkAllocateDescriptorSets"] = (nint)(delegate* unmanaged<Device, DescriptorSetAllocateInfo*, DescriptorSet*, Result>)&AllocateDescriptorSets;
            s_pipelineBarrier = (delegate* unmanaged<CommandBuffer, DependencyInfo*, void>)Driver("vkCmdPipelineBarrier2");
            hooks["vkCmdPipelineBarrier2"] = (nint)(delegate* unmanaged<CommandBuffer, DependencyInfo*, void>)&PipelineBarrier;
            hooks["vkCreateImage"] = (nint)(delegate* unmanaged<Device, ImageCreateInfo*, AllocationCallbacks*, Image*, Result>)&CreateImage;
            hooks["vkDestroyImage"] = (nint)(delegate* unmanaged<Device, Image, AllocationCallbacks*, void>)&DestroyImage;
            hooks["vkCreateImageView"] = (nint)(delegate* unmanaged<Device, ImageViewCreateInfo*, AllocationCallbacks*, ImageView*, Result>)&CreateImageView;
            hooks["vkDestroyImageView"] = (nint)(delegate* unmanaged<Device, ImageView, AllocationCallbacks*, void>)&DestroyImageView;
            hooks["vkUpdateDescriptorSets"] = (nint)(delegate* unmanaged<Device, uint, WriteDescriptorSet*, uint, CopyDescriptorSet*, void>)&UpdateDescriptorSets;
        }
        if (recording)
        {
            s_beginRendering = (delegate* unmanaged<CommandBuffer, RenderingInfo*, void>)Driver("vkCmdBeginRendering");
            s_endRendering = (delegate* unmanaged<CommandBuffer, void>)Driver("vkCmdEndRendering");
            s_bindPipeline = (delegate* unmanaged<CommandBuffer, PipelineBindPoint, Pipeline, void>)Driver("vkCmdBindPipeline");
            s_bindDescriptorSets = (delegate* unmanaged<CommandBuffer, PipelineBindPoint, PipelineLayout, uint, uint, DescriptorSet*, uint, uint*, void>)Driver("vkCmdBindDescriptorSets");
            s_draw = (delegate* unmanaged<CommandBuffer, uint, uint, uint, uint, void>)Driver("vkCmdDraw");
            s_drawIndexed = (delegate* unmanaged<CommandBuffer, uint, uint, uint, int, uint, void>)Driver("vkCmdDrawIndexed");
            s_drawIndirect = (delegate* unmanaged<CommandBuffer, Buffer, ulong, uint, uint, void>)Driver("vkCmdDrawIndirect");
            s_drawIndexedIndirect = (delegate* unmanaged<CommandBuffer, Buffer, ulong, uint, uint, void>)Driver("vkCmdDrawIndexedIndirect");
            s_dispatch = (delegate* unmanaged<CommandBuffer, uint, uint, uint, void>)Driver("vkCmdDispatch");
            s_dispatchIndirect = (delegate* unmanaged<CommandBuffer, Buffer, ulong, void>)Driver("vkCmdDispatchIndirect");
            s_copyImage = (delegate* unmanaged<CommandBuffer, Image, ImageLayout, Image, ImageLayout, uint, ImageCopy*, void>)Driver("vkCmdCopyImage");
            s_blitImage = (delegate* unmanaged<CommandBuffer, Image, ImageLayout, Image, ImageLayout, uint, ImageBlit*, Filter, void>)Driver("vkCmdBlitImage");
            hooks["vkCmdBeginRendering"] = (nint)(delegate* unmanaged<CommandBuffer, RenderingInfo*, void>)&BeginRendering;
            hooks["vkCmdEndRendering"] = (nint)(delegate* unmanaged<CommandBuffer, void>)&EndRendering;
            hooks["vkCmdBindPipeline"] = (nint)(delegate* unmanaged<CommandBuffer, PipelineBindPoint, Pipeline, void>)&BindPipeline;
            hooks["vkCmdBindDescriptorSets"] = (nint)(delegate* unmanaged<CommandBuffer, PipelineBindPoint, PipelineLayout, uint, uint, DescriptorSet*, uint, uint*, void>)&BindDescriptorSets;
            hooks["vkCmdDraw"] = (nint)(delegate* unmanaged<CommandBuffer, uint, uint, uint, uint, void>)&Draw;
            hooks["vkCmdDrawIndexed"] = (nint)(delegate* unmanaged<CommandBuffer, uint, uint, uint, int, uint, void>)&DrawIndexed;
            hooks["vkCmdDrawIndirect"] = (nint)(delegate* unmanaged<CommandBuffer, Buffer, ulong, uint, uint, void>)&DrawIndirect;
            hooks["vkCmdDrawIndexedIndirect"] = (nint)(delegate* unmanaged<CommandBuffer, Buffer, ulong, uint, uint, void>)&DrawIndexedIndirect;
            hooks["vkCmdDispatch"] = (nint)(delegate* unmanaged<CommandBuffer, uint, uint, uint, void>)&Dispatch;
            hooks["vkCmdDispatchIndirect"] = (nint)(delegate* unmanaged<CommandBuffer, Buffer, ulong, void>)&DispatchIndirect;
            hooks["vkCmdCopyImage"] = (nint)(delegate* unmanaged<CommandBuffer, Image, ImageLayout, Image, ImageLayout, uint, ImageCopy*, void>)&CopyImage;
            hooks["vkCmdBlitImage"] = (nint)(delegate* unmanaged<CommandBuffer, Image, ImageLayout, Image, ImageLayout, uint, ImageBlit*, Filter, void>)&BlitImage;
        }
        return new Vk(new HookedContext(_driver, hooks)).CurrentVTable;
    }

    /// <summary>Silk.NET keeps this to classes that derive from its containers.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SwapVTable")]
    private static extern IVTable SwapTable(NativeApiContainer container, IVTable table);

    private nint Driver(string name) => _driver.GetProcAddress(name);

    /// <summary>Gives the engine's functions for the names it has and the driver's for the others.</summary>
    private sealed class HookedContext(INativeContext driver, Dictionary<string, nint> hooks) : INativeContext
    {
        public nint GetProcAddress(string proc, int? slot = null) => hooks.TryGetValue(proc, out var hook) ? hook : driver.GetProcAddress(proc, slot);

        public bool TryGetProcAddress(string proc, out nint addr, int? slot = null) =>
            hooks.TryGetValue(proc, out addr) || driver.TryGetProcAddress(proc, out addr, slot);

        public void Dispose() { }
    }

    // The driver's own functions, for the hooks and for what the recorder adds to the frame.
    private static delegate* unmanaged<Device, ImageCreateInfo*, AllocationCallbacks*, Image*, Result> s_createImage;
    private static delegate* unmanaged<Device, Image, AllocationCallbacks*, void> s_destroyImage;
    private static delegate* unmanaged<Device, ImageViewCreateInfo*, AllocationCallbacks*, ImageView*, Result> s_createImageView;
    private static delegate* unmanaged<Device, ImageView, AllocationCallbacks*, void> s_destroyImageView;
    private static delegate* unmanaged<Device, uint, WriteDescriptorSet*, uint, CopyDescriptorSet*, void> s_updateDescriptorSets;
    private static delegate* unmanaged<Device, DescriptorSetAllocateInfo*, DescriptorSet*, Result> s_allocateDescriptorSets;
    private static delegate* unmanaged<CommandBuffer, DependencyInfo*, void> s_pipelineBarrier;
    private static delegate* unmanaged<CommandBuffer, RenderingInfo*, void> s_beginRendering;
    private static delegate* unmanaged<CommandBuffer, void> s_endRendering;
    private static delegate* unmanaged<CommandBuffer, PipelineBindPoint, Pipeline, void> s_bindPipeline;
    private static delegate* unmanaged<CommandBuffer, PipelineBindPoint, PipelineLayout, uint, uint, DescriptorSet*, uint, uint*, void> s_bindDescriptorSets;
    private static delegate* unmanaged<CommandBuffer, uint, uint, uint, uint, void> s_draw;
    private static delegate* unmanaged<CommandBuffer, uint, uint, uint, int, uint, void> s_drawIndexed;
    private static delegate* unmanaged<CommandBuffer, Buffer, ulong, uint, uint, void> s_drawIndirect;
    private static delegate* unmanaged<CommandBuffer, Buffer, ulong, uint, uint, void> s_drawIndexedIndirect;
    private static delegate* unmanaged<CommandBuffer, uint, uint, uint, void> s_dispatch;
    private static delegate* unmanaged<CommandBuffer, Buffer, ulong, void> s_dispatchIndirect;
    private static delegate* unmanaged<CommandBuffer, Image, ImageLayout, Image, ImageLayout, uint, ImageCopy*, void> s_copyImage;
    private static delegate* unmanaged<CommandBuffer, Image, ImageLayout, Image, ImageLayout, uint, ImageBlit*, Filter, void> s_blitImage;

    [UnmanagedCallersOnly]
    private static Result CreateImage(Device device, ImageCreateInfo* info, AllocationCallbacks* allocator, Image* image)
    {
        var wanted = *info;
        // To read it back. A multisampled image is resolved into another one first.
        if (wanted.Samples == SampleCountFlags.Count1Bit && (wanted.Usage & ImageUsageFlags.TransientAttachmentBit) == 0) wanted.Usage |= ImageUsageFlags.TransferSrcBit;
        var result = s_createImage(device, &wanted, allocator, image);
        if (result == Result.Success) s_objects?.Created(*image, in wanted);
        return result;
    }

    [UnmanagedCallersOnly]
    private static void DestroyImage(Device device, Image image, AllocationCallbacks* allocator)
    {
        s_objects?.Destroyed(image);
        s_destroyImage(device, image, allocator);
    }

    [UnmanagedCallersOnly]
    private static Result CreateImageView(Device device, ImageViewCreateInfo* info, AllocationCallbacks* allocator, ImageView* view)
    {
        var result = s_createImageView(device, info, allocator, view);
        if (result == Result.Success) s_objects?.Created(*view, in *info);
        return result;
    }

    [UnmanagedCallersOnly]
    private static void DestroyImageView(Device device, ImageView view, AllocationCallbacks* allocator)
    {
        s_objects?.Destroyed(view);
        s_destroyImageView(device, view, allocator);
    }

    [UnmanagedCallersOnly]
    private static void UpdateDescriptorSets(Device device, uint writes, WriteDescriptorSet* write, uint copies, CopyDescriptorSet* copy)
    {
        s_updateDescriptorSets(device, writes, write, copies, copy);
        s_objects?.Written(writes, write, copies, copy);
    }

    [UnmanagedCallersOnly]
    private static Result AllocateDescriptorSets(Device device, DescriptorSetAllocateInfo* info, DescriptorSet* sets)
    {
        var result = s_allocateDescriptorSets(device, info, sets);
        if (result == Result.Success)
            for (var i = 0; i < info->DescriptorSetCount; i++) s_objects?.Allocated(sets[i]);
        return result;
    }

    [UnmanagedCallersOnly]
    private static void PipelineBarrier(CommandBuffer cmd, DependencyInfo* info)
    {
        s_pipelineBarrier(cmd, info);
        for (var i = 0; i < info->ImageMemoryBarrierCount; i++) s_objects?.Moved(in info->PImageMemoryBarriers[i]);
    }

    [UnmanagedCallersOnly]
    private static void BeginRendering(CommandBuffer cmd, RenderingInfo* info)
    {
        var recorder = Recorder(cmd);
        if (recorder is null) s_beginRendering(cmd, info);
        else recorder.BeginRendering(info);
    }

    [UnmanagedCallersOnly]
    private static void EndRendering(CommandBuffer cmd)
    {
        s_endRendering(cmd);
        Recorder(cmd)?.EndRendering();
    }

    [UnmanagedCallersOnly]
    private static void BindPipeline(CommandBuffer cmd, PipelineBindPoint point, Pipeline pipeline)
    {
        s_bindPipeline(cmd, point, pipeline);
        Recorder(cmd)?.Bind(point, pipeline);
    }

    [UnmanagedCallersOnly]
    private static void BindDescriptorSets(CommandBuffer cmd, PipelineBindPoint point, PipelineLayout layout, uint first, uint count, DescriptorSet* sets, uint offsets, uint* offset)
    {
        s_bindDescriptorSets(cmd, point, layout, first, count, sets, offsets, offset);
        Recorder(cmd)?.Bind(point, layout, first, new(sets, (int)count));
    }

    [UnmanagedCallersOnly]
    private static void Draw(CommandBuffer cmd, uint vertices, uint instances, uint firstVertex, uint firstInstance)
    {
        s_draw(cmd, vertices, instances, firstVertex, firstInstance);
        Recorder(cmd)?.Draw(vertices, instances, firstInstance);
    }

    [UnmanagedCallersOnly]
    private static void DrawIndexed(CommandBuffer cmd, uint indices, uint instances, uint firstIndex, int vertexOffset, uint firstInstance)
    {
        s_drawIndexed(cmd, indices, instances, firstIndex, vertexOffset, firstInstance);
        Recorder(cmd)?.Draw(indices, instances, firstInstance);
    }

    [UnmanagedCallersOnly]
    private static void DrawIndirect(CommandBuffer cmd, Buffer buffer, ulong offset, uint draws, uint stride)
    {
        s_drawIndirect(cmd, buffer, offset, draws, stride);
        Recorder(cmd)?.DrawIndirect(draws);
    }

    [UnmanagedCallersOnly]
    private static void DrawIndexedIndirect(CommandBuffer cmd, Buffer buffer, ulong offset, uint draws, uint stride)
    {
        s_drawIndexedIndirect(cmd, buffer, offset, draws, stride);
        Recorder(cmd)?.DrawIndirect(draws);
    }

    [UnmanagedCallersOnly]
    private static void Dispatch(CommandBuffer cmd, uint x, uint y, uint z)
    {
        s_dispatch(cmd, x, y, z);
        Recorder(cmd)?.Dispatch(indirect: false);
    }

    [UnmanagedCallersOnly]
    private static void DispatchIndirect(CommandBuffer cmd, Buffer buffer, ulong offset)
    {
        s_dispatchIndirect(cmd, buffer, offset);
        Recorder(cmd)?.Dispatch(indirect: true);
    }

    [UnmanagedCallersOnly]
    private static void CopyImage(CommandBuffer cmd, Image source, ImageLayout sourceLayout, Image target, ImageLayout targetLayout, uint regions, ImageCopy* region)
    {
        s_copyImage(cmd, source, sourceLayout, target, targetLayout, regions, region);
        Recorder(cmd)?.Copy(source, target);
    }

    [UnmanagedCallersOnly]
    private static void BlitImage(CommandBuffer cmd, Image source, ImageLayout sourceLayout, Image target, ImageLayout targetLayout, uint regions, ImageBlit* region, Filter filter)
    {
        s_blitImage(cmd, source, sourceLayout, target, targetLayout, regions, region, filter);
        Recorder(cmd)?.Copy(source, target);
    }

    /// <summary>The recorder when the call belongs to its frame: other threads fill command buffers of their own.</summary>
    private static FrameRecorder? Recorder(CommandBuffer cmd) => s_recorder is { } recorder && recorder.Listens(cmd) ? recorder : null;

    internal static void DriverBeginRendering(CommandBuffer cmd, RenderingInfo* info) => s_beginRendering(cmd, info);
    internal static void DriverEndRendering(CommandBuffer cmd) => s_endRendering(cmd);
}
