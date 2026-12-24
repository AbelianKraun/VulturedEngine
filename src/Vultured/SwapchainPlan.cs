using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What a swapchain is created with, out of what its surface allows at that moment.</summary>
internal readonly record struct SwapchainPlan(Extent2D Extent, uint ImageCount, SurfaceTransformFlagsKHR Transform, CompositeAlphaFlagsKHR CompositeAlpha)
{
    /// <param name="framebuffer">The size of the window, for a surface that takes any.</param>
    public static SwapchainPlan For(in SurfaceCapabilitiesKHR surface, Extent2D framebuffer)
    {
        var extent = surface.CurrentExtent.Width != uint.MaxValue
            ? surface.CurrentExtent
            : new Extent2D(
                Math.Clamp(framebuffer.Width, surface.MinImageExtent.Width, surface.MaxImageExtent.Width),
                Math.Clamp(framebuffer.Height, surface.MinImageExtent.Height, surface.MaxImageExtent.Height));

        var images = surface.MinImageCount + 1;
        if (surface.MaxImageCount > 0) images = Math.Min(images, surface.MaxImageCount);

        // The renderer draws upright and leaves turning the picture on a rotated phone to the display. A surface that
        // cannot do that must be given the transform it has.
        var transform = surface.SupportedTransforms.HasFlag(SurfaceTransformFlagsKHR.IdentityBitKhr)
            ? SurfaceTransformFlagsKHR.IdentityBitKhr : surface.CurrentTransform;
        return new SwapchainPlan(extent, images, transform, ChooseCompositeAlpha(surface.SupportedCompositeAlpha));
    }

    // Opaque ignores the alpha the renderer leaves. Android offers only Inherit, where the window, opaque, decides.
    private static CompositeAlphaFlagsKHR ChooseCompositeAlpha(CompositeAlphaFlagsKHR supported)
    {
        foreach (var mode in (ReadOnlySpan<CompositeAlphaFlagsKHR>)
                 [CompositeAlphaFlagsKHR.OpaqueBitKhr, CompositeAlphaFlagsKHR.InheritBitKhr, CompositeAlphaFlagsKHR.PreMultipliedBitKhr])
            if (supported.HasFlag(mode)) return mode;
        return CompositeAlphaFlagsKHR.PostMultipliedBitKhr;
    }

    /// <summary>An sRGB format, so the display gets what the shaders write in linear light, or the surface's first.</summary>
    public static SurfaceFormatKHR ChooseFormat(ReadOnlySpan<SurfaceFormatKHR> supported)
    {
        foreach (var wanted in (ReadOnlySpan<Format>)[Format.B8G8R8A8Srgb, Format.R8G8B8A8Srgb])
            foreach (var format in supported)
                if (format.Format == wanted && format.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr) return format;
        return supported[0];
    }

    /// <summary>
    /// Whether a frame leaves its swapchain to be replaced. A suboptimal one still shows its images, and a phone held
    /// sideways reports it on every frame, so it is replaced only when a new one would come out different.
    /// </summary>
    /// <param name="resized">The window changed size, or something else asked for a new swapchain.</param>
    /// <param name="now">Reads what a new swapchain would be created with. It is static, so that a frame makes no garbage.</param>
    public bool MustReplace<TSource>(Result acquired, Result presented, bool resized, TSource source, Func<TSource, SwapchainPlan> now) =>
        resized || presented == Result.ErrorOutOfDateKhr
        || ((acquired == Result.SuboptimalKhr || presented == Result.SuboptimalKhr) && now(source) != this);
}
