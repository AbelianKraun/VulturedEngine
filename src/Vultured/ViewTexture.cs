using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>A sampled, tone-mapped view output. Create it with <see cref="Renderer.CreateViewTexture"/>.</summary>
public sealed unsafe class ViewTexture : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly Format _format;
    private readonly string _name;
    private readonly bool _copySource;
    private RenderTarget _target;
    private bool _disposed;

    public int Width => (int)_target.Extent.Width;
    public int Height => (int)_target.Extent.Height;
    internal Sampler Sampler { get; }
    internal uint Generation { get; private set; }

    internal ViewTexture(GraphicsDevice gd, Format format, int width, int height, string name, bool copySource = false)
    {
        _gd = gd;
        _format = format;
        _name = name;
        _copySource = copySource;
        _target = CreateTarget(width, height);
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        gd.Vk.CreateSampler(gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        Sampler = sampler;
        gd.SetName(sampler, $"{name} sampler");
    }

    /// <summary>Replaces the output with a black image of the new size. Call on the render thread.</summary>
    public void Resize(int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width == Width && height == Height) return;
        var next = CreateTarget(width, height);
        _target.Dispose();
        _target = next;
        Generation++;
    }

    internal RenderTarget GetTarget(GraphicsDevice gd, Format? format = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (gd != _gd || (format.HasValue && format.Value != _format))
            throw new ArgumentException("The view texture belongs to a different device or output format.");
        return _target;
    }

    private RenderTarget CreateTarget(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var target = RenderTarget.SampledColor(_gd, new Extent2D((uint)width, (uint)height), _format, _name, copySource: _copySource);
        try
        {
            _gd.SubmitAndWait(cmd =>
            {
                target.BeginWrite(cmd);
                ImageCommands.ClearColor(_gd.Vk, cmd, target.View, target.Extent);
                target.BeginRead(cmd);
            });
            return target;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _target.Dispose();
        _gd.DeferDestroy(() => _gd.Vk.DestroySampler(_gd.Device, Sampler, null));
    }
}
