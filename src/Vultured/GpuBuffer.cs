using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Vultured;

public sealed unsafe class GpuBuffer : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly GpuAllocation _allocation;

    public VkBuffer Handle { get; }
    public ulong Size { get; }

    /// <param name="name">Debug name; defaults to the usage flags.</param>
    public GpuBuffer(GraphicsDevice gd, ulong size, BufferUsageFlags usage, MemoryPropertyFlags memoryProperties,
        string? name = null)
    {
        _gd = gd;
        Size = size;

        var bufferInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
        };
        gd.Vk.CreateBuffer(gd.Device, in bufferInfo, null, out var handle).ThrowOnError("vkCreateBuffer");
        Handle = handle;
        gd.SetName(handle, name ?? $"Buffer {usage}");

        gd.Vk.GetBufferMemoryRequirements(gd.Device, handle, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, memoryProperties, linear: true,
            deviceAddress: (usage & BufferUsageFlags.ShaderDeviceAddressBit) != 0);
        gd.Vk.BindBufferMemory(gd.Device, handle, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindBufferMemory");
    }

    internal ulong DeviceAddress
    {
        get
        {
            var info = new BufferDeviceAddressInfo(StructureType.BufferDeviceAddressInfo, buffer: Handle);
            return _gd.Vk.GetBufferDeviceAddress(_gd.Device, in info);
        }
    }

    /// <summary>Creates a GPU-only buffer and fills it with <paramref name="data"/> through a staging copy.</summary>
    public static GpuBuffer CreateWithData<T>(GraphicsDevice gd, ReadOnlySpan<T> data, BufferUsageFlags usage,
        string? name = null)
        where T : unmanaged
    {
        var size = (ulong)MemoryMarshal.AsBytes(data).Length;
        using var staging = new GpuBuffer(gd, size, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Staging buffer");
        staging.Write(data);

        var buffer = new GpuBuffer(gd, size, usage | BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.DeviceLocalBit, name);
        var source = staging.Handle;
        gd.SubmitAndWait(cmd =>
        {
            var region = new BufferCopy(0, 0, size);
            gd.Vk.CmdCopyBuffer(cmd, source, buffer.Handle, 1, in region);
        });
        return buffer;
    }

    /// <summary>Copies <paramref name="data"/> to the start of a host-visible buffer.</summary>
    public void Write<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        if ((ulong)bytes.Length > Size)
            throw new ArgumentException($"{bytes.Length} bytes do not fit in a buffer of {Size}.");

        var mapped = _allocation.Mapped;
        if (mapped == null) throw new InvalidOperationException("The buffer is not host visible.");
        bytes.CopyTo(new Span<byte>(mapped, bytes.Length));
    }

    /// <summary>The persistently mapped pointer of a host-visible buffer. <see cref="Unmap"/> is a no-op kept for callers.</summary>
    public void* Map()
    {
        var mapped = _allocation.Mapped;
        if (mapped == null) throw new InvalidOperationException("The buffer is not host visible.");
        return mapped;
    }

    public void Unmap() { }

    /// <summary>Frees the buffer once the GPU has finished the frames that may still read it.</summary>
    public void Dispose()
    {
        var (gd, handle, allocation) = (_gd, Handle, _allocation);
        gd.DeferDestroy(() =>
        {
            gd.Vk.DestroyBuffer(gd.Device, handle, null);
            gd.Allocator.Free(allocation);
        });
    }
}
