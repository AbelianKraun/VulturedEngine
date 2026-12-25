using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;

namespace Vultured;

public sealed unsafe partial class GraphicsDevice : IDisposable
{
    public bool SupportsTessellation { get; private set; }
    /// <summary>Whether pipelines can draw the edges of triangles.</summary>
    public bool SupportsWireframe { get; private set; }

    public Vk Vk { get; }
    /// <summary>What a frame capture knows of the images and pipelines.</summary>
    internal GpuObjects Objects { get; }
    internal VulkanHooks Hooks { get; }
    public Instance Instance { get; }
    public KhrSurface KhrSurface { get; }
    public SurfaceKHR Surface { get; }
    public PhysicalDevice PhysicalDevice { get; }
    public Device Device { get; }
    public uint QueueFamily { get; }
    internal bool GraphicsQueueSupportsCompute { get; }
    public Queue Queue { get; }
    public string AdapterName { get; }
    public GpuAllocator Allocator { get; }
    public bool SupportsBcTextures { get; private set; }
    public bool SupportsRayQuery => AccelerationStructures is not null;
    internal bool SupportsRayMaterials { get; private set; }
    internal KhrAccelerationStructure? AccelerationStructures { get; }
    internal PhysicalDeviceAccelerationStructurePropertiesKHR AccelerationStructureLimits { get; }

    /// <summary>Passed to every pipeline creation; persisted to <see cref="PipelineCachePath"/> on dispose.</summary>
    public PipelineCache PipelineCache { get; private set; }
    public string PipelineCachePath { get; }

    /// <summary>Bytes of pipeline cache data loaded from disk at startup, 0 for an empty cache.</summary>
    public int LoadedPipelineCacheBytes { get; private set; }

    public int ValidationErrorCount { get; private set; }

    /// <summary>Highest anisotropic filtering level available, or 1 when unsupported.</summary>
    public float MaxAnisotropy { get; private set; }

    /// <summary>Highest MSAA sample count usable for both colour and depth, capped at 8.</summary>
    public SampleCountFlags MaxSampleCount { get; private set; }

    private const string ValidationLayer = "VK_LAYER_KHRONOS_validation";
    private readonly DebugUtilsMessengerCallbackFunctionEXT _debugCallback;
    private readonly ExtDebugUtils? _debugUtils;
    private readonly DebugUtilsMessengerEXT _debugMessenger;
    private readonly CommandPool _transientPool;
    private readonly Queue<Action<CommandBuffer, int>> _textureUpdates = new();
    private readonly DeferredDestroyQueue _deferred = new(Renderer.FramesInFlight);

    /// <param name="pipelineCachePath">File the pipeline cache is loaded from and saved to; null for the per-user default.</param>
    /// <param name="frameDebugger">Follows every image and descriptor, so that a frame capture can show them.</param>
    public GraphicsDevice(IWindow window, bool validation = false, string? pipelineCachePath = null, bool enableRayQuery = true, bool frameDebugger = false)
    {
        Objects = new(frameDebugger);
        PipelineCachePath = pipelineCachePath ?? PipelineCacheFile.DefaultPath;
        var vkSurface = window.VkSurface
            ?? throw DeviceRequirements.NoDriver();

        Vk = Vk.GetApi();
        _debugCallback = OnDebugMessage;
        if (validation && !IsLayerAvailable(ValidationLayer))
        {
            Log.Warning($"{ValidationLayer} not found: install the Vulkan SDK. Continuing without validation.");
            validation = false;
        }
        // Object names also help RenderDoc, so the extension is enabled without validation when present.
        var debugUtils = validation || IsInstanceExtensionAvailable(ExtDebugUtils.ExtensionName);
        Instance = CreateInstance(vkSurface, validation, debugUtils);
        if (debugUtils && !Vk.TryGetInstanceExtension(Instance, out _debugUtils) && validation)
            throw new VulkanException("VK_EXT_debug_utils is not available.");
        if (validation)
        {
            var messengerInfo = DebugMessengerInfo();
            _debugUtils!.CreateDebugUtilsMessenger(Instance, in messengerInfo, null, out _debugMessenger)
                .ThrowOnError("vkCreateDebugUtilsMessengerEXT");
        }

        if (!Vk.TryGetInstanceExtension(Instance, out KhrSurface khrSurface))
            throw new VulkanException("VK_KHR_surface is not available.");
        KhrSurface = khrSurface;
        Surface = vkSurface.Create<AllocationCallbacks>(Instance.ToHandle(), null).ToSurface();

        (PhysicalDevice, QueueFamily, GraphicsQueueSupportsCompute, AdapterName) = PickPhysicalDevice();
        Device = CreateDevice(enableRayQuery);
        Hooks = new(Vk, Objects);
        if (_enableRayQuery)
        {
            if (!Vk.TryGetDeviceExtension(Instance, Device, out KhrAccelerationStructure accelerationStructures))
                throw new VulkanException("Could not load VK_KHR_acceleration_structure.");
            AccelerationStructures = accelerationStructures;
            var limits = new PhysicalDeviceAccelerationStructurePropertiesKHR
            {
                SType = StructureType.PhysicalDeviceAccelerationStructurePropertiesKhr,
            };
            var properties = new PhysicalDeviceProperties2 { SType = StructureType.PhysicalDeviceProperties2, PNext = &limits };
            Vk.GetPhysicalDeviceProperties2(PhysicalDevice, &properties);
            AccelerationStructureLimits = limits;
        }
        Log.Info($"Hardware ray queries: {(SupportsRayQuery ? "available" : "unavailable")}");
        Vk.GetDeviceQueue(Device, QueueFamily, 0, out var queue);
        Queue = queue;

        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.TransientBit,
            QueueFamilyIndex = QueueFamily,
        };
        Vk.CreateCommandPool(Device, in poolInfo, null, out _transientPool).ThrowOnError("vkCreateCommandPool");
        Allocator = new GpuAllocator(this);
        CreatePipelineCache();
        SetName(_transientPool, "Transient command pool");
    }

    private bool IsInstanceExtensionAvailable(string extensionName)
    {
        uint count = 0;
        Vk.EnumerateInstanceExtensionProperties((byte*)null, ref count, null);
        var extensions = new ExtensionProperties[count];
        fixed (ExtensionProperties* p = extensions)
        {
            Vk.EnumerateInstanceExtensionProperties((byte*)null, ref count, p);
            for (var i = 0; i < count; i++)
                if (SilkMarshal.PtrToString((nint)p[i].ExtensionName) == extensionName)
                    return true;
        }
        return false;
    }

    private void CreatePipelineCache()
    {
        byte[]? initial = null;
        try
        {
            if (new FileInfo(PipelineCachePath) is { Exists: true, Length: <= PipelineCacheFile.MaxBytes })
            {
                Vk.GetPhysicalDeviceProperties(PhysicalDevice, out var properties);
                var uuid = new ReadOnlySpan<byte>(properties.PipelineCacheUuid, 16);
                initial = PipelineCacheFile.TryUnwrap(File.ReadAllBytes(PipelineCachePath),
                    properties.VendorID, properties.DeviceID, uuid);
                if (initial is null)
                    Log.Warning($"Pipeline cache '{PipelineCachePath}' is corrupt or from another device; starting empty.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"Pipeline cache '{PipelineCachePath}' could not be read: {e.Message}");
        }

        LoadedPipelineCacheBytes = initial?.Length ?? 0;
        fixed (byte* data = initial)
        {
            var info = new PipelineCacheCreateInfo
            {
                SType = StructureType.PipelineCacheCreateInfo,
                InitialDataSize = (nuint)LoadedPipelineCacheBytes,
                PInitialData = data,
            };
            Vk.CreatePipelineCache(Device, in info, null, out var cache).ThrowOnError("vkCreatePipelineCache");
            PipelineCache = cache;
        }
        SetName(PipelineCache, "Pipeline cache");
    }

    private void SavePipelineCache()
    {
        try
        {
            nuint size = 0;
            Vk.GetPipelineCacheData(Device, PipelineCache, ref size, null).ThrowOnError("vkGetPipelineCacheData");
            if (size == (nuint)LoadedPipelineCacheBytes) return; // This run built no new pipeline.
            var data = new byte[size];
            fixed (byte* p = data)
                Vk.GetPipelineCacheData(Device, PipelineCache, ref size, p).ThrowOnError("vkGetPipelineCacheData");
            PipelineCacheFile.Save(PipelineCachePath, data.AsSpan(0, (int)size));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or VulkanException)
        {
            Log.Warning($"Pipeline cache could not be saved: {e.Message}");
        }
    }

    /// <summary>Runs <paramref name="destroy"/> once the GPU has finished every frame that may have used the resource.</summary>
    public void DeferDestroy(Action destroy) => _deferred.Defer(destroy);

    /// <summary>Called by the renderer after a frame slot's fence wait: the frame that used the slot has finished.</summary>
    public void AdvanceFrame() => _deferred.Advance();

    /// <summary>
    /// Waits until the GPU is idle and runs every pending <see cref="DeferDestroy"/>, so resources released so far are
    /// really gone. For loading points such as a scene change, not for every frame.
    /// </summary>
    public void WaitIdle()
    {
        Vk.DeviceWaitIdle(Device).ThrowOnError("vkDeviceWaitIdle");
        _deferred.Flush();
    }

    internal void QueueTextureUpdate(Action<CommandBuffer, int> record) => _textureUpdates.Enqueue(record);

    internal bool HasTextureUpdates => _textureUpdates.Count > 0;

    internal void RecordTextureUpdates(CommandBuffer cmd, int frameIndex)
    {
        while (_textureUpdates.TryPeek(out var record))
        {
            record(cmd, frameIndex);
            _textureUpdates.Dequeue();
        }
    }

    /// <summary>Gives a Vulkan object a name shown in validation messages and RenderDoc. No-op without VK_EXT_debug_utils.</summary>
    public void SetName(ObjectType type, ulong handle, string name)
    {
        Objects.SetName(type, handle, name);
        if (_debugUtils is null) return;
        fixed (byte* pName = System.Text.Encoding.UTF8.GetBytes(name + "\0"))
        {
            var info = new DebugUtilsObjectNameInfoEXT
            {
                SType = StructureType.DebugUtilsObjectNameInfoExt,
                ObjectType = type,
                ObjectHandle = handle,
                PObjectName = pName,
            };
            _debugUtils.SetDebugUtilsObjectName(Device, in info);
        }
    }

    public void SetName(Silk.NET.Vulkan.Buffer h, string name) => SetName(ObjectType.Buffer, h.Handle, name);
    public void SetName(Image h, string name) => SetName(ObjectType.Image, h.Handle, name);
    public void SetName(ImageView h, string name) => SetName(ObjectType.ImageView, h.Handle, name);
    public void SetName(Sampler h, string name) => SetName(ObjectType.Sampler, h.Handle, name);
    public void SetName(Pipeline h, string name) => SetName(ObjectType.Pipeline, h.Handle, name);
    public void SetName(PipelineLayout h, string name) => SetName(ObjectType.PipelineLayout, h.Handle, name);
    public void SetName(PipelineCache h, string name) => SetName(ObjectType.PipelineCache, h.Handle, name);
    public void SetName(ShaderModule h, string name) => SetName(ObjectType.ShaderModule, h.Handle, name);
    public void SetName(DescriptorSet h, string name) => SetName(ObjectType.DescriptorSet, h.Handle, name);
    public void SetName(DescriptorSetLayout h, string name) => SetName(ObjectType.DescriptorSetLayout, h.Handle, name);
    public void SetName(DescriptorPool h, string name) => SetName(ObjectType.DescriptorPool, h.Handle, name);
    public void SetName(CommandPool h, string name) => SetName(ObjectType.CommandPool, h.Handle, name);
    public void SetName(CommandBuffer h, string name) => SetName(ObjectType.CommandBuffer, (ulong)h.Handle, name);
    public void SetName(DeviceMemory h, string name) => SetName(ObjectType.DeviceMemory, h.Handle, name);
    public void SetName(Fence h, string name) => SetName(ObjectType.Fence, h.Handle, name);
    public void SetName(Silk.NET.Vulkan.Semaphore h, string name) => SetName(ObjectType.Semaphore, h.Handle, name);

    private bool IsLayerAvailable(string layerName)
    {
        uint count = 0;
        Vk.EnumerateInstanceLayerProperties(ref count, null);
        var layers = new LayerProperties[count];
        fixed (LayerProperties* p = layers)
        {
            Vk.EnumerateInstanceLayerProperties(ref count, p);
            for (var i = 0; i < count; i++)
                if (SilkMarshal.PtrToString((nint)p[i].LayerName) == layerName)
                    return true;
        }
        return false;
    }

    private DebugUtilsMessengerCreateInfoEXT DebugMessengerInfo() => new()
    {
        SType = StructureType.DebugUtilsMessengerCreateInfoExt,
        MessageSeverity = DebugUtilsMessageSeverityFlagsEXT.WarningBitExt
            | DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt,
        MessageType = DebugUtilsMessageTypeFlagsEXT.GeneralBitExt
            | DebugUtilsMessageTypeFlagsEXT.ValidationBitExt
            | DebugUtilsMessageTypeFlagsEXT.PerformanceBitExt,
        PfnUserCallback = _debugCallback,
    };

    private uint OnDebugMessage(
        DebugUtilsMessageSeverityFlagsEXT severity, DebugUtilsMessageTypeFlagsEXT types,
        DebugUtilsMessengerCallbackDataEXT* data, void* userData)
    {
        if (severity.HasFlag(DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt)
            && types.HasFlag(DebugUtilsMessageTypeFlagsEXT.ValidationBitExt))
            ValidationErrorCount++;
        // A General message is about the Vulkan installation, such as a broken file of an overlay, and not about this program.
        var level = severity.HasFlag(DebugUtilsMessageSeverityFlagsEXT.ErrorBitExt) && types != DebugUtilsMessageTypeFlagsEXT.GeneralBitExt
            ? LogLevel.Error : LogLevel.Warning;
        Log.Write(level, $"Vulkan: {SilkMarshal.PtrToString((nint)data->PMessage)}", new(LogTopic.Renderer));
        return Vk.False;
    }

    private Instance CreateInstance(Silk.NET.Core.Contexts.IVkSurface vkSurface, bool validation, bool debugUtils)
    {
        var name = (byte*)SilkMarshal.StringToPtr("Vultured");
        byte** extensions = null;
        byte** layers = null;
        try
        {
            var appInfo = new ApplicationInfo
            {
                SType = StructureType.ApplicationInfo,
                PApplicationName = name,
                PEngineName = name,
                ApiVersion = Vk.Version13,
            };
            var required = vkSurface.GetRequiredExtensions(out var requiredCount);
            var extensionNames = SilkMarshal.PtrToStringArray((nint)required, (int)requiredCount).ToList();
            if (debugUtils) extensionNames.Add(ExtDebugUtils.ExtensionName);
            const string portability = "VK_KHR_portability_enumeration";
            var enumeratePortability = OperatingSystem.IsMacOS() && IsInstanceExtensionAvailable(portability);
            if (enumeratePortability && !extensionNames.Contains(portability)) extensionNames.Add(portability);
            extensions = (byte**)SilkMarshal.StringArrayToPtr(extensionNames);

            var createInfo = new InstanceCreateInfo
            {
                SType = StructureType.InstanceCreateInfo,
                Flags = enumeratePortability ? InstanceCreateFlags.EnumeratePortabilityBitKhr : 0,
                PApplicationInfo = &appInfo,
                EnabledExtensionCount = (uint)extensionNames.Count,
                PpEnabledExtensionNames = extensions,
            };
            var messengerInfo = DebugMessengerInfo();
            if (validation)
            {
                layers = (byte**)SilkMarshal.StringArrayToPtr([ValidationLayer]);
                createInfo.EnabledLayerCount = 1;
                createInfo.PpEnabledLayerNames = layers;
                createInfo.PNext = &messengerInfo;
            }
            var created = Vk.CreateInstance(in createInfo, null, out var instance);
            if (created == Result.ErrorIncompatibleDriver) throw DeviceRequirements.NoDriver();
            created.ThrowOnError("vkCreateInstance");
            return instance;
        }
        finally
        {
            SilkMarshal.Free((nint)name);
            if (extensions != null) SilkMarshal.Free((nint)extensions);
            if (layers != null) SilkMarshal.Free((nint)layers);
        }
    }

    private (PhysicalDevice, uint, bool, string) PickPhysicalDevice()
    {
        uint count = 0;
        Vk.EnumeratePhysicalDevices(Instance, ref count, null).ThrowOnError("vkEnumeratePhysicalDevices");
        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* p = devices)
            Vk.EnumeratePhysicalDevices(Instance, ref count, p).ThrowOnError("vkEnumeratePhysicalDevices");

        var capabilities = Array.ConvertAll(devices, ReadCapabilities);
        var chosen = DeviceRequirements.Choose(capabilities, Environment.GetEnvironmentVariable(DeviceRequirements.Override) == "1");
        var queue = FindQueueFamily(devices[chosen])!.Value;
        return (devices[chosen], queue.Family, queue.Compute, capabilities[chosen].Name);
    }

    private GpuCapabilities ReadCapabilities(PhysicalDevice device)
    {
        Vk.GetPhysicalDeviceProperties(device, out var properties);
        Vk.GetPhysicalDeviceFeatures(device, out var features);
        var formats = new Dictionary<Format, FormatFeatureFlags>();
        foreach (var (format, _) in DeviceRequirements.Formats)
        {
            Vk.GetPhysicalDeviceFormatProperties(device, format, out var uses);
            formats[format] = uses.OptimalTilingFeatures;
        }
        // Only a GPU that shows pictures in this window can be asked about it.
        var hasQueue = FindQueueFamily(device) is not null;
        SurfaceCapabilitiesKHR surface = default;
        if (hasQueue)
            KhrSurface.GetPhysicalDeviceSurfaceCapabilities(device, Surface, out surface).ThrowOnError("vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        var version = (Silk.NET.Core.Version32)properties.ApiVersion;
        return new GpuCapabilities
        {
            Name = SilkMarshal.PtrToString((nint)properties.DeviceName) ?? "unknown",
            Discrete = properties.DeviceType == PhysicalDeviceType.DiscreteGpu,
            ApiVersion = new Version((int)version.Major, (int)version.Minor),
            HasQueue = hasQueue, Extensions = DeviceExtensions(device), Features = features, Limits = properties.Limits,
            Formats = formats, WindowUsage = surface.SupportedUsageFlags,
        };
    }

    private (uint Family, bool Compute)? FindQueueFamily(PhysicalDevice device)
    {
        uint count = 0;
        Vk.GetPhysicalDeviceQueueFamilyProperties(device, ref count, null);
        var families = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* p = families)
            Vk.GetPhysicalDeviceQueueFamilyProperties(device, ref count, p);

        for (uint i = 0; i < count; i++)
        {
            if (!families[i].QueueFlags.HasFlag(QueueFlags.GraphicsBit | QueueFlags.ComputeBit)) continue;
            KhrSurface.GetPhysicalDeviceSurfaceSupport(device, i, Surface, out var canPresent);
            if (!canPresent) continue;
            return (i, true);
        }
        return null;
    }

    private bool _enableRayQuery;

    private HashSet<string> DeviceExtensions(PhysicalDevice device)
    {
        uint count = 0;
        Vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &count, null)
            .ThrowOnError("vkEnumerateDeviceExtensionProperties");
        var properties = new ExtensionProperties[count];
        var names = new HashSet<string>();
        fixed (ExtensionProperties* extensions = properties)
        {
            Vk.EnumerateDeviceExtensionProperties(device, (byte*)null, &count, extensions)
                .ThrowOnError("vkEnumerateDeviceExtensionProperties");
            for (var i = 0; i < count; i++)
                names.Add(SilkMarshal.PtrToString((nint)extensions[i].ExtensionName)!);
        }
        return names;
    }

    private Device CreateDevice(bool enableRayQuery)
    {
        var priority = 1.0f;
        var queueInfo = new DeviceQueueCreateInfo
        {
            SType = StructureType.DeviceQueueCreateInfo,
            QueueFamilyIndex = QueueFamily,
            QueueCount = 1,
            PQueuePriorities = &priority,
        };
        var features13 = new PhysicalDeviceVulkan13Features
        {
            SType = StructureType.PhysicalDeviceVulkan13Features,
            DynamicRendering = true,
            Synchronization2 = true,
        };
        Vk.GetPhysicalDeviceFeatures(PhysicalDevice, out var supported);
        Vk.GetPhysicalDeviceProperties(PhysicalDevice, out var properties);
        SupportsTessellation = supported.TessellationShader;
        SupportsWireframe = supported.FillModeNonSolid;
        SupportsBcTextures = supported.TextureCompressionBC;
        var features = new PhysicalDeviceFeatures
        {
            SamplerAnisotropy = supported.SamplerAnisotropy,
            ImageCubeArray = supported.ImageCubeArray,
            TessellationShader = supported.TessellationShader,
            TextureCompressionBC = supported.TextureCompressionBC,
            FillModeNonSolid = supported.FillModeNonSolid,
        };
        MaxAnisotropy = supported.SamplerAnisotropy ? Math.Min(16f, properties.Limits.MaxSamplerAnisotropy) : 1f;
        MaxSampleCount = HighestSampleCount(
            properties.Limits.FramebufferColorSampleCounts & properties.Limits.FramebufferDepthSampleCounts);

        var availableExtensions = DeviceExtensions(PhysicalDevice);
        string[] rayExtensions = ["VK_KHR_deferred_host_operations", "VK_KHR_acceleration_structure", "VK_KHR_ray_query"];
        var features12 = new PhysicalDeviceVulkan12Features { SType = StructureType.PhysicalDeviceVulkan12Features };
        var acceleration = new PhysicalDeviceAccelerationStructureFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr,
            PNext = &features12,
        };
        var rayQuery = new PhysicalDeviceRayQueryFeaturesKHR
        {
            SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr,
            PNext = &acceleration,
        };
        if (enableRayQuery && rayExtensions.All(availableExtensions.Contains))
        {
            var available = new PhysicalDeviceFeatures2 { SType = StructureType.PhysicalDeviceFeatures2, PNext = &rayQuery };
            Vk.GetPhysicalDeviceFeatures2(PhysicalDevice, &available);
            _enableRayQuery = rayQuery.RayQuery && acceleration.AccelerationStructure && features12.BufferDeviceAddress;
        }
        if (_enableRayQuery)
        {
            SupportsRayMaterials = features12.ShaderSampledImageArrayNonUniformIndexing &&
                properties.Limits.MaxPerStageDescriptorSamplers >= RayMaterialTable.TextureCount + 8 &&
                properties.Limits.MaxPerStageDescriptorSampledImages >= RayMaterialTable.TextureCount + 8;
            features12 = new PhysicalDeviceVulkan12Features
            {
                SType = StructureType.PhysicalDeviceVulkan12Features,
                BufferDeviceAddress = true,
                ShaderSampledImageArrayNonUniformIndexing = SupportsRayMaterials,
            };
            acceleration = new PhysicalDeviceAccelerationStructureFeaturesKHR
            {
                SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr,
                PNext = &features12,
                AccelerationStructure = true,
            };
            rayQuery.RayQuery = true;
            features13.PNext = &rayQuery;
        }
        string[] extensions = _enableRayQuery ? [KhrSwapchain.ExtensionName, .. rayExtensions] : [KhrSwapchain.ExtensionName];
        if (availableExtensions.Contains("VK_KHR_portability_subset"))
            extensions = [.. extensions, "VK_KHR_portability_subset"];
        var extensionNames = (byte**)SilkMarshal.StringArrayToPtr(extensions);
        try
        {
            var createInfo = new DeviceCreateInfo
            {
                SType = StructureType.DeviceCreateInfo,
                PNext = &features13,
                PEnabledFeatures = &features,
                QueueCreateInfoCount = 1,
                PQueueCreateInfos = &queueInfo,
                EnabledExtensionCount = (uint)extensions.Length,
                PpEnabledExtensionNames = extensionNames,
            };
            Vk.CreateDevice(PhysicalDevice, in createInfo, null, out var device).ThrowOnError("vkCreateDevice");
            return device;
        }
        finally
        {
            SilkMarshal.Free((nint)extensionNames);
        }
    }

    private static SampleCountFlags HighestSampleCount(SampleCountFlags supported)
    {
        foreach (var count in (ReadOnlySpan<SampleCountFlags>)
                 [SampleCountFlags.Count8Bit, SampleCountFlags.Count4Bit, SampleCountFlags.Count2Bit])
            if (supported.HasFlag(count)) return count;
        return SampleCountFlags.Count1Bit;
    }

    public uint FindMemoryType(uint typeBits, MemoryPropertyFlags properties)
    {
        Vk.GetPhysicalDeviceMemoryProperties(PhysicalDevice, out var memory);
        for (var i = 0; i < memory.MemoryTypeCount; i++)
            if ((typeBits & (1u << i)) != 0 && (memory.MemoryTypes[i].PropertyFlags & properties) == properties)
                return (uint)i;
        throw new VulkanException($"No memory type with properties {properties}.");
    }

    /// <summary>Whether the GPU has memory with all of <paramref name="properties"/>.</summary>
    internal bool HasMemoryType(MemoryPropertyFlags properties)
    {
        Vk.GetPhysicalDeviceMemoryProperties(PhysicalDevice, out var memory);
        for (var i = 0; i < memory.MemoryTypeCount; i++)
            if ((memory.MemoryTypes[i].PropertyFlags & properties) == properties) return true;
        return false;
    }

    /// <summary>Records commands, submits them and blocks until the GPU has run them.</summary>
    public void SubmitAndWait(Action<CommandBuffer> record)
    {
        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _transientPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        Vk.AllocateCommandBuffers(Device, in allocInfo, out var cmd).ThrowOnError("vkAllocateCommandBuffers");
        SetName(cmd, "SubmitAndWait");

        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        Vk.BeginCommandBuffer(cmd, in beginInfo).ThrowOnError("vkBeginCommandBuffer");
        record(cmd);
        Vk.EndCommandBuffer(cmd).ThrowOnError("vkEndCommandBuffer");

        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd,
        };
        Vk.QueueSubmit(Queue, 1, in submit, default).ThrowOnError("vkQueueSubmit");
        Vk.QueueWaitIdle(Queue).ThrowOnError("vkQueueWaitIdle");
        Vk.FreeCommandBuffers(Device, _transientPool, 1, in cmd);
        // The queue is idle, so nothing awaiting destruction can still be in use. This frees staging buffers
        // promptly during loading, when no frames advance the queue.
        _deferred.Flush();
    }

    public void Dispose()
    {
        Vk.DeviceWaitIdle(Device);
        Streaming.Dispose();
        _deferred.Flush();
        SavePipelineCache();
        Vk.DestroyPipelineCache(Device, PipelineCache, null);
        _textureUploadProfiler?.Dispose();
        Allocator.Dispose();
        Vk.DestroyCommandPool(Device, _transientPool, null);
        AccelerationStructures?.Dispose();
        Vk.DestroyDevice(Device, null);
        KhrSurface.DestroySurface(Instance, Surface, null);
        _debugUtils?.DestroyDebugUtilsMessenger(Instance, _debugMessenger, null);
        Vk.DestroyInstance(Instance, null);
        Vk.Dispose();
    }
}
