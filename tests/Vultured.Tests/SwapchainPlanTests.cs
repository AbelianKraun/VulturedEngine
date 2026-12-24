using Silk.NET.Vulkan;

namespace Vultured.Tests;

/// <summary>What a swapchain is made with, against surfaces that report what drivers do.</summary>
public sealed class SwapchainPlanTests
{
    private static readonly Extent2D Portrait = new(1080, 2400), Landscape = new(2400, 1080);

    [Fact]
    public void A_desktop_window_gets_an_opaque_upright_swapchain()
    {
        var plan = SwapchainPlan.For(Desktop(1280, 720), new Extent2D(1, 1));
        Assert.Equal(new SwapchainPlan(new Extent2D(1280, 720), 3, SurfaceTransformFlagsKHR.IdentityBitKhr, CompositeAlphaFlagsKHR.OpaqueBitKhr), plan);
    }

    [Fact]
    public void Android_offers_only_the_alpha_of_the_window()
    {
        Assert.Equal(CompositeAlphaFlagsKHR.InheritBitKhr, SwapchainPlan.For(Phone(Portrait), Portrait).CompositeAlpha);
    }

    [Theory]
    [InlineData(CompositeAlphaFlagsKHR.PreMultipliedBitKhr | CompositeAlphaFlagsKHR.PostMultipliedBitKhr, CompositeAlphaFlagsKHR.PreMultipliedBitKhr)]
    [InlineData(CompositeAlphaFlagsKHR.PostMultipliedBitKhr, CompositeAlphaFlagsKHR.PostMultipliedBitKhr)]
    public void Any_other_surface_gets_an_alpha_it_supports(CompositeAlphaFlagsKHR supported, CompositeAlphaFlagsKHR expected)
    {
        var surface = Desktop(640, 480) with { SupportedCompositeAlpha = supported };
        Assert.Equal(expected, SwapchainPlan.For(surface, default).CompositeAlpha);
    }

    [Fact]
    public void A_rotated_phone_turns_the_picture_when_its_display_can()
    {
        var rotated = Phone(Landscape) with { CurrentTransform = SurfaceTransformFlagsKHR.Rotate90BitKhr };
        Assert.Equal(SurfaceTransformFlagsKHR.IdentityBitKhr, SwapchainPlan.For(rotated, Landscape).Transform);

        var fixedDisplay = rotated with { SupportedTransforms = SurfaceTransformFlagsKHR.Rotate90BitKhr };
        Assert.Equal(SurfaceTransformFlagsKHR.Rotate90BitKhr, SwapchainPlan.For(fixedDisplay, Landscape).Transform);
    }

    [Fact]
    public void A_surface_that_takes_any_size_gets_the_window_s_within_its_limits()
    {
        var surface = Desktop(uint.MaxValue, uint.MaxValue) with { MaxImageCount = 2, MinImageExtent = new(64, 64), MaxImageExtent = new(4096, 4096) };
        var plan = SwapchainPlan.For(surface, new Extent2D(8000, 10));
        Assert.Equal((4096u, 64u, 2u), (plan.Extent.Width, plan.Extent.Height, plan.ImageCount));
    }

    [Fact]
    public void A_phone_without_BGRA_still_gets_an_sRGB_format()
    {
        SurfaceFormatKHR linear = new(Format.R8G8B8A8Unorm, ColorSpaceKHR.SpaceSrgbNonlinearKhr), rgba = new(Format.R8G8B8A8Srgb, ColorSpaceKHR.SpaceSrgbNonlinearKhr),
            bgra = new(Format.B8G8R8A8Srgb, ColorSpaceKHR.SpaceSrgbNonlinearKhr);
        Assert.Equal(Format.R8G8B8A8Srgb, SwapchainPlan.ChooseFormat([linear, rgba]).Format);
        Assert.Equal(Format.B8G8R8A8Srgb, SwapchainPlan.ChooseFormat([rgba, bgra]).Format);
        Assert.Equal(Format.R8G8B8A8Unorm, SwapchainPlan.ChooseFormat([linear]).Format);
    }

    /// <summary>A phone turned at frame 100 and held sideways: its driver calls every frame after that suboptimal.</summary>
    [Fact]
    public void A_rotated_phone_replaces_its_swapchain_once_and_not_every_frame()
    {
        var surface = Phone(Portrait);
        var plan = SwapchainPlan.For(surface, default);
        var replaced = new List<int>();
        for (var frame = 0; frame < 300; frame++)
        {
            if (frame == 100) surface = Phone(Landscape) with { CurrentTransform = SurfaceTransformFlagsKHR.Rotate90BitKhr };
            var result = surface.CurrentTransform == plan.Transform ? Result.Success : Result.SuboptimalKhr;
            if (!plan.MustReplace(result, result, resized: false, surface, static surface => SwapchainPlan.For(surface, default))) continue;
            plan = SwapchainPlan.For(surface, default);
            replaced.Add(frame);
        }
        Assert.Equal([100], replaced);
        Assert.Equal(Landscape, plan.Extent);
    }

    [Fact]
    public void A_swapchain_that_cannot_be_shown_or_was_resized_is_always_replaced()
    {
        var plan = SwapchainPlan.For(Desktop(640, 480), default);
        Assert.True(plan.MustReplace(Result.Success, Result.ErrorOutOfDateKhr, resized: false, plan, static plan => plan));
        Assert.True(plan.MustReplace(Result.Success, Result.Success, resized: true, plan, static plan => plan));
        Assert.False(plan.MustReplace(Result.Success, Result.Success, resized: false, plan, static _ => throw new InvalidOperationException("Asked the surface on a good frame.")));
        Assert.True(plan.MustReplace(Result.SuboptimalKhr, Result.Success, resized: false, plan, static plan => plan with { ImageCount = 5 }));
    }

    private static SurfaceCapabilitiesKHR Desktop(uint width, uint height) => new()
    {
        MinImageCount = 2, MaxImageCount = 8, CurrentExtent = new(width, height), MinImageExtent = new(width, height), MaxImageExtent = new(width, height),
        SupportedTransforms = SurfaceTransformFlagsKHR.IdentityBitKhr, CurrentTransform = SurfaceTransformFlagsKHR.IdentityBitKhr,
        SupportedCompositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr,
    };

    private static SurfaceCapabilitiesKHR Phone(Extent2D size) => Desktop(size.Width, size.Height) with
    {
        SupportedTransforms = SurfaceTransformFlagsKHR.IdentityBitKhr | SurfaceTransformFlagsKHR.Rotate90BitKhr | SurfaceTransformFlagsKHR.Rotate180BitKhr
            | SurfaceTransformFlagsKHR.Rotate270BitKhr | SurfaceTransformFlagsKHR.InheritBitKhr,
        SupportedCompositeAlpha = CompositeAlphaFlagsKHR.InheritBitKhr,
    };
}
