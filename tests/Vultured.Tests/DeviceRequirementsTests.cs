using System.Buffers.Binary;
using Silk.NET.Vulkan;

namespace Vultured.Tests;

/// <summary>What the renderer asks of a GPU before it creates anything on it.</summary>
public sealed class DeviceRequirementsTests
{
    [Fact]
    public void A_desktop_gpu_lacks_nothing()
    {
        Assert.Empty(DeviceRequirements.Missing(Desktop));
        Assert.Equal(0, DeviceRequirements.Choose([Desktop], allowUnsupported: false));
    }

    /// <summary>
    /// The limits every phone of the Android 15 baseline (VP_ANDROID_vulkan_profile_2025) has at least, with a Vulkan 1.3
    /// driver as the Android plan asks. The list is what would have to change in the renderer to run on all of them.
    /// </summary>
    [Fact]
    public void A_phone_of_the_android_baseline_lacks_samplers_and_filtered_depth()
    {
        Assert.Equal(
        [
            "format D32Sfloat: has no SampledImageFilterLinear",
            "maxPerStageDescriptorSamplers: has 32",
            "maxPerStageDescriptorSampledImages: has 48",
            "maxFragmentCombinedOutputResources: has 8",
        ], Lacks(Phone));
    }

    /// <summary>A driver that gives only what Vulkan 1.3 promises.</summary>
    [Fact]
    public void The_vulkan_minimum_also_lacks_storage_buffers_and_cube_arrays()
    {
        var minimum = Phone with
        {
            Features = default,
            Limits = Phone.Limits with
            {
                MaxPerStageDescriptorSamplers = 16, MaxPerStageDescriptorSampledImages = 16, MaxPerStageDescriptorStorageBuffers = 4,
                MaxPerStageResources = 128, MaxFragmentCombinedOutputResources = 4, MaxUniformBufferRange = 16384,
                MaxComputeWorkGroupInvocations = 128,
            },
        };
        Assert.Equal(
        [
            "imageCubeArray: has no",
            "format D32Sfloat: has no SampledImageFilterLinear",
            "maxPerStageDescriptorSamplers: has 16",
            "maxPerStageDescriptorSampledImages: has 16",
            "maxPerStageDescriptorStorageBuffers: has 4",
            "maxFragmentCombinedOutputResources: has 4",
        ], Lacks(minimum));
    }

    [Fact]
    public void An_unsupported_gpu_stops_the_start_with_one_message_that_names_what_is_missing()
    {
        var old = Desktop with { Name = "Old GPU", ApiVersion = new Version(1, 1), Features = default };
        var hidden = Desktop with { Name = "Compute card", HasQueue = false, Extensions = new HashSet<string>() };

        var error = Assert.Throws<UnsupportedGpuException>(() => DeviceRequirements.Choose([old, hidden], allowUnsupported: false));

        Assert.Contains("Old GPU lacks:", error.Message);
        Assert.Contains("Vulkan version: needs 1.3, has 1.1", error.Message);
        Assert.Contains("imageCubeArray", error.Message);
        Assert.Contains("Compute card lacks:", error.Message);
        Assert.Contains("VK_KHR_swapchain", error.Message);
        Assert.Contains("Update the graphics driver", error.Message);
        Assert.Contains("driver", Assert.Throws<UnsupportedGpuException>(() => DeviceRequirements.Choose([], allowUnsupported: true)).Message);
    }

    [Fact]
    public void A_window_that_does_not_open_without_a_vulkan_driver_says_that_the_driver_is_missing()
    {
        var failure = new InvalidOperationException("GLFW: Vulkan loader not found");
        void Fail() => throw failure;

        var error = Assert.Throws<UnsupportedGpuException>(() => DeviceRequirements.OpenWindow(Fail, () => false));
        Assert.Contains("graphics driver", error.Message);
        Assert.Same(failure, error.InnerException);
        // With a driver the window failed for a reason of its own.
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => DeviceRequirements.OpenWindow(Fail, () => true)));
    }

    [Fact]
    public void The_game_runs_on_a_gpu_that_lacks_nothing_and_prefers_a_discrete_one()
    {
        var integrated = Desktop with { Discrete = false };
        Assert.Equal(1, DeviceRequirements.Choose([integrated, Desktop, Desktop], allowUnsupported: false));
        Assert.Equal(1, DeviceRequirements.Choose([Phone with { Discrete = true }, integrated], allowUnsupported: false));
    }

    /// <summary>What many integrated GPUs report on Windows: more than any shader samples, less than the layouts hold.</summary>
    [Fact]
    public void A_gpu_with_64_samplers_starts_and_one_with_48_does_not()
    {
        Assert.Equal(0, DeviceRequirements.Choose([WithSamplers(64)], allowUnsupported: false));
        Assert.Throws<UnsupportedGpuException>(() => DeviceRequirements.Choose([WithSamplers(48)], allowUnsupported: false));

        static GpuCapabilities WithSamplers(uint count) => Desktop with { Limits = Desktop.Limits with { MaxPerStageDescriptorSamplers = count } };
    }

    [Fact]
    public void The_override_starts_only_where_vulkan_can()
    {
        Assert.Equal(1, DeviceRequirements.Choose([Desktop with { ApiVersion = new Version(1, 1) }, Phone], allowUnsupported: true));
        Assert.Throws<UnsupportedGpuException>(() =>
            DeviceRequirements.Choose([Desktop with { ApiVersion = new Version(1, 1) }], allowUnsupported: true));
    }

    /// <summary>The requirements against the shaders in the engine: a shader that uses more than is checked fails here, not on a player's GPU.</summary>
    [Fact]
    public void No_shader_uses_more_than_is_checked()
    {
        // Matrix, Shader, Tessellation (optional), SampledCubeArray, ImageQuery, and those of ray queries (optional).
        HashSet<uint> known = [0, 1, 3, 45, 50, 4472, 5301, 5307, 5347];
        var samplers = DeviceRequirements.FragmentSamplers - ShaderParameters.MaxTextures;
        Assert.True(DeviceRequirements.FragmentSamplers <= Needed("maxPerStageDescriptorSamplers"));
        var buffers = Needed("maxPerStageDescriptorStorageBuffers");
        var checkedShaders = 0;
        foreach (var name in typeof(Renderer).Assembly.GetManifestResourceNames().Where(name => name.EndsWith(".spv")))
        {
            var use = ShaderUse.Read(name);
            Assert.True(use.Capabilities.IsSubsetOf(known), $"{name} needs SPIR-V capabilities {string.Join(", ", use.Capabilities.Except(known))}: "
                + "check the feature behind it in DeviceRequirements.");
            Assert.True(use.Invocations <= DeviceRequirements.WorkgroupInvocations, $"{name}: {use.Invocations} invocations");
            if (use.Capabilities.Contains(4472)) continue; // Only made on a GPU with ray queries, which is asked for its own limits.
            Assert.True(use.Samplers <= samplers, $"{name}: {use.Samplers} samplers");
            Assert.True(use.StorageBuffers <= buffers, $"{name}: {use.StorageBuffers} storage buffers");
            if (name.Contains(".frag"))
                Assert.True(use.StorageBuffers + use.Outputs <= DeviceRequirements.FragmentOutputs, $"{name}: {use.StorageBuffers} storage buffers and {use.Outputs} outputs");
            checkedShaders++;
        }
        Assert.True(checkedShaders > 50);
        Assert.True(System.Runtime.CompilerServices.Unsafe.SizeOf<Renderer.FrameUniforms>() <= DeviceRequirements.UniformBytes);
    }

    [Fact]
    public void The_documented_table_has_the_numbers_of_the_code()
    {
        var table = File.ReadAllLines(Path.Combine(Root(), "docs", "ANDROID.md")).Where(line => line.StartsWith('|')).ToArray();
        foreach (var item in DeviceRequirements.All.Where(item => uint.TryParse(item.Needs, out _)))
            Assert.True(table.Any(line => line.StartsWith($"| `{item.Name}` | {item.Needs} |")),
                $"docs/ANDROID.md must say that {item.Name} needs {item.Needs}.");
    }

    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "Vultured.slnx"))) folder = folder.Parent;
        return folder.FullName;
    }

    private static uint Needed(string name) => uint.Parse(DeviceRequirements.All.Single(item => item.Name == name).Needs);

    /// <summary>What a GPU lacks, without how much is needed: that follows the renderer's bindings.</summary>
    private static string[] Lacks(GpuCapabilities gpu) =>
        [.. DeviceRequirements.All.Where(item => item.Has(gpu) is not null).Select(item => $"{item.Name}: has {item.Has(gpu)}")];

    private static readonly GpuCapabilities Desktop = new()
    {
        Name = "Desktop GPU", Discrete = true, ApiVersion = new Version(1, 4), HasQueue = true,
        Extensions = new HashSet<string> { "VK_KHR_swapchain" }, Features = new() { ImageCubeArray = true },
        Limits = new()
        {
            MaxBoundDescriptorSets = 32, MaxPerStageDescriptorSamplers = 1048576, MaxPerStageDescriptorSampledImages = 1048576,
            MaxPerStageDescriptorStorageBuffers = 1048576, MaxPerStageResources = 4294967295, MaxFragmentCombinedOutputResources = 4294967295,
            MaxPushConstantsSize = 256, MaxUniformBufferRange = 65536, MaxComputeWorkGroupInvocations = 1024,
        },
        Formats = DeviceRequirements.Formats.ToDictionary(item => item.Format, item => item.Uses),
        WindowUsage = DeviceRequirements.WindowUsage,
    };

    private static readonly GpuCapabilities Phone = Desktop with
    {
        Name = "Phone GPU", Discrete = false, ApiVersion = new Version(1, 3),
        Limits = new()
        {
            MaxBoundDescriptorSets = 4, MaxPerStageDescriptorSamplers = 32, MaxPerStageDescriptorSampledImages = 48,
            MaxPerStageDescriptorStorageBuffers = 35, MaxPerStageResources = 224, MaxFragmentCombinedOutputResources = 8,
            MaxPushConstantsSize = 128, MaxUniformBufferRange = 65536, MaxComputeWorkGroupInvocations = 256,
        },
        Formats = new Dictionary<Format, FormatFeatureFlags>(Desktop.Formats)
        {
            [Format.D32Sfloat] = FormatFeatureFlags.DepthStencilAttachmentBit | FormatFeatureFlags.SampledImageBit | FormatFeatureFlags.BlitSrcBit,
        },
    };

    /// <summary>What a SPIR-V module declares, which for the engine's shaders is what they use.</summary>
    private sealed record ShaderUse(HashSet<uint> Capabilities, uint Invocations, int Samplers, int StorageBuffers, int Outputs)
    {
        public static ShaderUse Read(string resource)
        {
            using var stream = typeof(Renderer).Assembly.GetManifestResourceStream(resource)!;
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            uint Word(int index) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index * 4));

            var capabilities = new HashSet<uint>();
            var pointers = new Dictionary<uint, uint>();
            var arrays = new Dictionary<uint, (uint Element, uint Length)>();
            var constants = new Dictionary<uint, uint>();
            var sampledImages = new HashSet<uint>();
            var storageBlocks = new HashSet<uint>();
            var located = new HashSet<uint>();
            var variables = new List<(uint Pointer, uint Id, uint Storage)>();
            var invocations = 0u;
            for (var i = 5; i < bytes.Length / 4; i += (int)(Word(i) >> 16))
                switch (Word(i) & 0xffff)
                {
                    case 16 when Word(i + 2) == 17: invocations = Word(i + 3) * Word(i + 4) * Word(i + 5); break; // LocalSize
                    case 17: capabilities.Add(Word(i + 1)); break;
                    case 27: sampledImages.Add(Word(i + 1)); break;
                    case 28: arrays[Word(i + 1)] = (Word(i + 2), Word(i + 3)); break;
                    case 32: pointers[Word(i + 1)] = Word(i + 3); break;
                    case 43: constants[Word(i + 2)] = Word(i + 3); break;
                    case 59: variables.Add((Word(i + 1), Word(i + 2), Word(i + 3))); break;
                    case 71 when Word(i + 2) == 3: storageBlocks.Add(Word(i + 1)); break; // BufferBlock
                    case 71 when Word(i + 2) == 30: located.Add(Word(i + 1)); break; // Location
                }

            int samplers = 0, buffers = 0, outputs = 0;
            foreach (var (pointer, id, storage) in variables)
            {
                var type = pointers[pointer];
                var count = 1;
                if (arrays.TryGetValue(type, out var array) && constants.TryGetValue(array.Length, out var length)) (type, count) = (array.Element, (int)length);
                if (storage == 0 && sampledImages.Contains(type)) samplers += count;
                if (storage == 12 || (storage == 2 && storageBlocks.Contains(type))) buffers += count;
                if (storage == 3 && located.Contains(id)) outputs += count;
            }
            return new ShaderUse(capabilities, invocations, samplers, buffers, outputs);
        }
    }
}
