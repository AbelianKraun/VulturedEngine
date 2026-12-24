using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Vultured;

/// <summary>The GPUs of this machine cannot draw what the renderer draws. The message says what each one lacks.</summary>
public sealed class UnsupportedGpuException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What a GPU says about itself, as far as <see cref="DeviceRequirements"/> asks.</summary>
internal sealed record GpuCapabilities
{
    public required string Name { get; init; }
    public bool Discrete { get; init; }
    public Version ApiVersion { get; init; } = new(1, 0);
    /// <summary>One queue draws, computes and shows pictures in the game's window.</summary>
    public bool HasQueue { get; init; }
    public IReadOnlySet<string> Extensions { get; init; } = new HashSet<string>();
    public PhysicalDeviceFeatures Features { get; init; }
    public PhysicalDeviceLimits Limits { get; init; }
    /// <summary>What images of the formats the requirements name can be used for.</summary>
    public IReadOnlyDictionary<Format, FormatFeatureFlags> Formats { get; init; } = new Dictionary<Format, FormatFeatureFlags>();
    /// <summary>What the pictures of the window can be used for.</summary>
    public ImageUsageFlags WindowUsage { get; init; }
}

/// <param name="Name">What must be there, in Vulkan's words.</param>
/// <param name="Needs">How much of it.</param>
/// <param name="Has">What a GPU has of it, or null when that is enough.</param>
/// <param name="Tolerates">Whether a GPU that has less is still worth starting on, with a warning. Null for never.</param>
internal sealed record DeviceRequirement(string Name, string Needs, Func<GpuCapabilities, string?> Has, Func<GpuCapabilities, bool>? Tolerates = null);

/// <summary>
/// What the renderer cannot do without. Everything it can do without, such as ray queries, tessellation, BC textures,
/// anisotropic filtering and MSAA, it asks <see cref="GraphicsDevice"/> about instead. docs/ANDROID.md explains each one.
/// </summary>
internal static class DeviceRequirements
{
    /// <summary>Set to 1 to start on a GPU that lacks something, for trying one out. What it lacks is then a warning.</summary>
    public const string Override = "VULTURED_ALLOW_UNSUPPORTED_GPU";

    /// <summary>The most storage buffers and colour outputs together that one fragment shader uses.</summary>
    internal const uint FragmentOutputs = 10;
    /// <summary>The most invocations in a workgroup: the ocean's Fourier transform.</summary>
    internal const uint WorkgroupInvocations = 128;
    /// <summary>The most textures one fragment shader samples, with those of a custom shader.</summary>
    internal const uint FragmentSamplers = 58 + ShaderParameters.MaxTextures;
    /// <summary>The most bytes of a uniform block, which is what every driver takes.</summary>
    internal const uint UniformBytes = 16384;
    private const uint SceneSets = 4;
    private const uint ColorAttachments = 2;

    public const ImageUsageFlags WindowUsage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit;

    public static readonly IReadOnlyList<(Format Format, FormatFeatureFlags Uses)> Formats =
    [
        // Shadow maps compare with linear filtering.
        (RenderTarget.DepthFormat, FormatFeatureFlags.DepthStencilAttachmentBit | FormatFeatureFlags.SampledImageBit
            | FormatFeatureFlags.SampledImageFilterLinearBit),
        (RenderTarget.HdrFormat, FormatFeatureFlags.ColorAttachmentBlendBit | FormatFeatureFlags.SampledImageFilterLinearBit
            | FormatFeatureFlags.StorageImageBit),
    ];

    public static readonly IReadOnlyList<DeviceRequirement> All =
    [
        new("Vulkan version", "1.3", gpu => gpu.ApiVersion >= new Version(1, 3) ? null : gpu.ApiVersion.ToString(2)),
        new("queue", "graphics, compute and presentation to the window in one", gpu => gpu.HasQueue ? null : "none"),
        new(KhrSwapchain.ExtensionName, "yes", gpu => gpu.Extensions.Contains(KhrSwapchain.ExtensionName) ? null : "no"),
        new("window image usage", Flags(WindowUsage), gpu => Lacking(WindowUsage, gpu.WindowUsage)),
        new("imageCubeArray", "yes", gpu => gpu.Features.ImageCubeArray ? null : "no"),
        .. Formats.Select(item => new DeviceRequirement($"format {item.Format}", Flags(item.Uses),
            gpu => Lacking(item.Uses, gpu.Formats.GetValueOrDefault(item.Format)))),
        Limit("maxBoundDescriptorSets", SceneSets, limits => limits.MaxBoundDescriptorSets),
        // The layouts hold more textures than any shader samples. About one in fifteen Windows GPUs allows 64, between the two.
        Limit("maxPerStageDescriptorSamplers", MostInOneStage(DescriptorType.CombinedImageSampler), limits => limits.MaxPerStageDescriptorSamplers, FragmentSamplers),
        Limit("maxPerStageDescriptorSampledImages", MostInOneStage(DescriptorType.CombinedImageSampler), limits => limits.MaxPerStageDescriptorSampledImages, FragmentSamplers),
        Limit("maxPerStageDescriptorStorageBuffers", MostInOneStage(DescriptorType.StorageBuffer), limits => limits.MaxPerStageDescriptorStorageBuffers),
        Limit("maxPerStageResources", MostInOneStage(null) + ColorAttachments, limits => limits.MaxPerStageResources),
        Limit("maxFragmentCombinedOutputResources", FragmentOutputs, limits => limits.MaxFragmentCombinedOutputResources),
        Limit("maxPushConstantsSize", Renderer.EffectPushBytes, limits => limits.MaxPushConstantsSize),
        Limit("maxUniformBufferRange", UniformBytes, limits => limits.MaxUniformBufferRange),
        Limit("maxComputeWorkGroupInvocations", WorkgroupInvocations, limits => limits.MaxComputeWorkGroupInvocations),
    ];

    /// <summary>What <paramref name="gpu"/> lacks, one line each.</summary>
    public static IReadOnlyList<string> Missing(GpuCapabilities gpu) => Below(gpu, tolerated: false);

    private static string[] Below(GpuCapabilities gpu, bool tolerated) =>
        [.. All.Select(item => (item, has: item.Has(gpu))).Where(pair => pair.has is not null && (pair.item.Tolerates?.Invoke(gpu) ?? false) == tolerated)
            .Select(pair => $"{pair.item.Name}: needs {pair.item.Needs}, has {pair.has}")];

    /// <summary>The GPU to draw with: a discrete one if there is one, among those that lack nothing.</summary>
    /// <param name="allowUnsupported">Takes the GPU that lacks the least when none has everything.</param>
    /// <exception cref="UnsupportedGpuException">No GPU can be used.</exception>
    public static int Choose(IReadOnlyList<GpuCapabilities> gpus, bool allowUnsupported)
    {
        if (gpus.Count == 0) throw NoDriver();
        var ranked = gpus.Select((gpu, index) => (gpu, index, missing: Missing(gpu)))
            .OrderBy(item => item.missing.Count).ThenByDescending(item => item.gpu.Discrete).ToArray();
        if (ranked[0].missing.Count == 0)
        {
            foreach (var line in Below(ranked[0].gpu, tolerated: true)) Log.Warning($"{ranked[0].gpu.Name} is below a limit, and its driver may refuse to draw. {line}.");
            return ranked[0].index;
        }

        var report = string.Join(Environment.NewLine, ranked.Select(item =>
            $"{item.gpu.Name} lacks:{string.Concat(item.missing.Select(line => $"{Environment.NewLine}  - {line}"))}"));
        // Without these no Vulkan call the renderer makes would work.
        var startable = ranked.Where(item => item.gpu.HasQueue && item.gpu.ApiVersion >= new Version(1, 3)
            && item.gpu.Extensions.Contains(KhrSwapchain.ExtensionName)).ToArray();
        if (!allowUnsupported || startable.Length == 0)
            throw new UnsupportedGpuException($"This device's graphics hardware or driver is not supported.{Environment.NewLine}{report}{Environment.NewLine}"
                + "Update the graphics driver, or use another GPU.");
        Log.Warning($"{Override} is set: starting on {startable[0].gpu.Name}, which is not supported.{Environment.NewLine}{report}");
        return startable[0].index;
    }

    public static UnsupportedGpuException NoDriver(Exception? inner = null) =>
        new("No GPU with a Vulkan 1.3 driver was found. Install or update the graphics driver.", inner);

    /// <summary>
    /// Opens the window of the game. Without a Vulkan driver that already fails, before there is a GPU to ask, and with a
    /// message about the window library.
    /// </summary>
    /// <param name="hasVulkan">Whether a driver is there. Asked only when the window does not open.</param>
    /// <exception cref="UnsupportedGpuException">There is no driver.</exception>
    public static void OpenWindow(Action open, Func<bool> hasVulkan)
    {
        try { open(); }
        catch (Exception error) when (!hasVulkan()) { throw NoDriver(error); }
    }

    private static DeviceRequirement Limit(string name, uint needs, Func<PhysicalDeviceLimits, uint> read, uint? least = null) =>
        new(name, needs.ToString(), gpu => read(gpu.Limits) is var has && has >= needs ? null : has.ToString(),
            least is { } enough ? gpu => read(gpu.Limits) >= enough : null);

    /// <summary>The most descriptors of a type, or of all, that a pipeline layout of the scene shows to one shader stage.</summary>
    private static uint MostInOneStage(DescriptorType? type)
    {
        var frame = Renderer.FrameBindings(ShaderStageFlags.None);
        var material = Renderer.MaterialBindings(ShaderStageFlags.None);
        (DescriptorType Type, ShaderStageFlags Stages)[][] layouts =
        [
            [.. frame, .. material, .. Renderer.CustomParameterBindings(), .. Renderer.MirrorBindings],
            [.. frame, .. material, .. Light2DRenderer.Bindings],
        ];
        return (uint)layouts.Max(layout => new[] { ShaderStageFlags.VertexBit, ShaderStageFlags.FragmentBit, ShaderStageFlags.ComputeBit }
            .Max(stage => layout.Count(binding => (type is null || binding.Type == type) && binding.Stages.HasFlag(stage))));
    }

    private static string? Lacking<T>(T needs, T has) where T : struct, Enum =>
        (Convert.ToUInt32(needs) & ~Convert.ToUInt32(has)) is var lacking and not 0
            ? "no " + Flags((T)Enum.ToObject(typeof(T), lacking)) : null;

    // Each flag has several names in the enum. The shortest is Vulkan's without its prefix.
    private static string Flags<T>(T flags) where T : struct, Enum => string.Join(", ", Enum.GetNames<T>()
        .GroupBy(name => Convert.ToUInt32(Enum.Parse<T>(name)))
        .Where(names => System.Numerics.BitOperations.IsPow2(names.Key) && (Convert.ToUInt32(flags) & names.Key) != 0)
        .Select(names => names.MinBy(name => name.Length)!.Replace("Bit", "")));
}
