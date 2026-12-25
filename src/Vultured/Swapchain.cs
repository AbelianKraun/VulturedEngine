using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Vultured;

public sealed unsafe class Swapchain : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly KhrSwapchain _khr;
    private SwapchainKHR _handle;

    public SwapchainKHR Handle => _handle;
    public KhrSwapchain Khr => _khr;
    public Format Format { get; }
    public Extent2D Extent => _plan.Extent;
    public Image[] Images { get; private set; } = [];
    public ImageView[] Views { get; private set; } = [];

    private readonly ColorSpaceKHR _colorSpace;
    private PresentModeKHR _presentMode;
    private SwapchainPlan _plan;

    /// <param name="vsync">False presents as soon as a frame is ready (immediate, else mailbox), so frame rate is not capped.</param>
    public Swapchain(GraphicsDevice gd, Vector2D<int> framebufferSize, bool vsync = true)
    {
        _gd = gd;
        if (!gd.Vk.TryGetDeviceExtension(gd.Instance, gd.Device, out _khr))
            throw new VulkanException("VK_KHR_swapchain is not available.");

        var surfaceFormat = ChooseFormat();
        Format = surfaceFormat.Format;
        _colorSpace = surfaceFormat.ColorSpace;
        SetVSync(vsync);
        Create(framebufferSize);
    }

    /// <summary>Chooses the present mode, from the next <see cref="Recreate"/> on.</summary>
    public void SetVSync(bool vsync)
    {
        _presentMode = vsync ? PresentModeKHR.FifoKhr : ChooseUncappedPresentMode();
        Log.Info($"Present mode: {_presentMode}");
    }

    private PresentModeKHR ChooseUncappedPresentMode()
    {
        uint count = 0;
        _gd.KhrSurface.GetPhysicalDeviceSurfacePresentModes(_gd.PhysicalDevice, _gd.Surface, ref count, null);
        var modes = new PresentModeKHR[count];
        fixed (PresentModeKHR* p = modes)
            _gd.KhrSurface.GetPhysicalDeviceSurfacePresentModes(_gd.PhysicalDevice, _gd.Surface, ref count, p);
        if (modes.Contains(PresentModeKHR.ImmediateKhr)) return PresentModeKHR.ImmediateKhr;
        return modes.Contains(PresentModeKHR.MailboxKhr) ? PresentModeKHR.MailboxKhr : PresentModeKHR.FifoKhr;
    }

    public void Recreate(Vector2D<int> framebufferSize)
    {
        _gd.Vk.DeviceWaitIdle(_gd.Device);
        DestroyViews();
        Create(framebufferSize);
    }

    private SurfaceFormatKHR ChooseFormat()
    {
        uint count = 0;
        _gd.KhrSurface.GetPhysicalDeviceSurfaceFormats(_gd.PhysicalDevice, _gd.Surface, ref count, null);
        var formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* p = formats)
            _gd.KhrSurface.GetPhysicalDeviceSurfaceFormats(_gd.PhysicalDevice, _gd.Surface, ref count, p);

        return SwapchainPlan.ChooseFormat(formats);
    }

    private SwapchainPlan Plan(Vector2D<int> framebufferSize)
    {
        _gd.KhrSurface.GetPhysicalDeviceSurfaceCapabilities(_gd.PhysicalDevice, _gd.Surface, out var surface)
            .ThrowOnError("vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        return SwapchainPlan.For(in surface, new Extent2D((uint)framebufferSize.X, (uint)framebufferSize.Y));
    }

    /// <summary>See <see cref="SwapchainPlan.MustReplace"/>.</summary>
    internal bool MustReplace(Result acquired, Result presented, bool resized, Vector2D<int> framebufferSize) =>
        _plan.MustReplace(acquired, presented, resized, (Swapchain: this, framebufferSize),
            static source => source.Swapchain.Plan(source.framebufferSize));

    private void Create(Vector2D<int> framebufferSize)
    {
        _plan = Plan(framebufferSize);
        if (_plan.Transform != SurfaceTransformFlagsKHR.IdentityBitKhr)
            Log.Warning($"The display does not turn pictures itself ({_plan.Transform}): the game may show sideways.");

        var old = _handle;
        var createInfo = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = _gd.Surface,
            MinImageCount = _plan.ImageCount,
            ImageFormat = Format,
            ImageColorSpace = _colorSpace,
            ImageExtent = Extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit,
            ImageSharingMode = SharingMode.Exclusive,
            PreTransform = _plan.Transform,
            CompositeAlpha = _plan.CompositeAlpha,
            PresentMode = _presentMode,
            Clipped = true,
            OldSwapchain = old,
        };
        _khr.CreateSwapchain(_gd.Device, in createInfo, null, out _handle).ThrowOnError("vkCreateSwapchainKHR");
        if (old.Handle != 0) _khr.DestroySwapchain(_gd.Device, old, null);

        uint count = 0;
        _khr.GetSwapchainImages(_gd.Device, _handle, ref count, null);
        Images = new Image[count];
        fixed (Image* p = Images)
            _khr.GetSwapchainImages(_gd.Device, _handle, ref count, p);

        Views = new ImageView[count];
        for (var i = 0; i < count; i++)
        {
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = Images[i],
                ViewType = ImageViewType.Type2D,
                Format = Format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            };
            _gd.Vk.CreateImageView(_gd.Device, in viewInfo, null, out Views[i]).ThrowOnError("vkCreateImageView");
            _gd.Objects.Add(Views[i], new("Window", Images[i], Format, Extent.Width, Extent.Height, 1, SampleCountFlags.Count1Bit, viewInfo.SubresourceRange));
        }
    }

    private void DestroyViews()
    {
        foreach (var view in Views)
        {
            _gd.Objects.Remove(view);
            _gd.Vk.DestroyImageView(_gd.Device, view, null);
        }
        Views = [];
    }

    public void Dispose()
    {
        DestroyViews();
        _khr.DestroySwapchain(_gd.Device, _handle, null);
        _khr.Dispose();
    }
}
