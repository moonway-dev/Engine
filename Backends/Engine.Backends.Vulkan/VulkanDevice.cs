using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.RHI;
using Silk.NET.Core;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Engine.Backends.Vulkan;

internal unsafe sealed class VulkanDevice : IDisposable
{
    private readonly Vk _vk;
    private readonly Instance _instance;
    private readonly ILogger _log;
    private KhrSwapchain? _swapchainExtension;
    private KhrAccelerationStructure? _accelerationStructureExtension;
    private KhrRayTracingPipeline? _rayTracingPipelineExtension;
    private readonly TemporalNativeSession? _temporal;
    private readonly object _presentationLock = new();
    internal object QueueLock { get; } = new();
    internal object PresentationLock => _temporal?.SynchronizationRoot ?? _presentationLock;

    public VulkanPhysicalDevice Physical { get; }

    public Device Handle { get; }

    public Queue GraphicsQueue { get; }

    public Queue PresentQueue { get; }

    public Queue ComputeQueue { get; }

    public Queue TransferQueue { get; }

    public bool SupportsCompute { get; }

    public bool SupportsBcCompression { get; }
    public bool SupportsSamplerAnisotropy { get; }

    public bool SupportsRayTracing { get; }

    public bool SupportsAccelerationStructures { get; }

    public bool SupportsRayQuery { get; }

    public bool SupportsBufferDeviceAddress { get; }

    public bool SupportsMemoryBudget { get; }

    public IReadOnlyList<string> EnabledExtensions { get; }

    public string? RayTracingUnavailableReason { get; }

    public KhrSwapchain SwapchainExtension =>
        _swapchainExtension ?? throw new VulkanException(Result.ErrorExtensionNotPresent, "VK_KHR_swapchain extension");

    public KhrAccelerationStructure AccelerationStructureExtension =>
        _accelerationStructureExtension ?? throw new VulkanException(Result.ErrorExtensionNotPresent, "VK_KHR_acceleration_structure extension");

    public KhrRayTracingPipeline RayTracingPipelineExtension =>
        _rayTracingPipelineExtension ?? throw new VulkanException(Result.ErrorExtensionNotPresent, "VK_KHR_ray_tracing_pipeline extension");

    public VulkanDevice(Vk vk, Instance instance, VulkanPhysicalDevice physical, RayTracingMode rayTracingMode, ILogger log,
        KhrSurface surfaceExtension, SurfaceKHR surface, TemporalNativeSession? temporal)
    {
        _vk = vk;
        _instance = instance;
        _log = log;
        _temporal = temporal;
        Physical = physical;
        SupportsCompute = physical.SupportsCompute;
        bool enableOptionalRt = rayTracingMode != RayTracingMode.Off;
        SupportsBufferDeviceAddress = enableOptionalRt && physical.RayTracing.BufferDeviceAddress;
        SupportsAccelerationStructures = enableOptionalRt && physical.RayTracing.AccelerationStructures;
        SupportsRayTracing = enableOptionalRt && physical.RayTracing.Pipelines;
        SupportsRayQuery = enableOptionalRt && physical.RayTracing.RayQuery;
        RayTracingUnavailableReason = SupportsRayTracing ? null : physical.RayTracing.UnavailableReason;
        if (rayTracingMode == RayTracingMode.Required && !SupportsRayTracing)
            throw new VulkanException(Result.ErrorFeatureNotPresent,
                RayTracingUnavailableReason ?? "Ray tracing is required but unavailable.");

        List<string> requiredExtensions = [VulkanHelpers.ExtensionSwapchain];
        if (SupportsAccelerationStructures)
        {
            requiredExtensions.Add(VulkanHelpers.ExtensionDeferredHostOperations);
            requiredExtensions.Add(VulkanHelpers.ExtensionAccelerationStructure);
        }
        if (SupportsRayTracing)
            requiredExtensions.Add(VulkanHelpers.ExtensionRayTracingPipeline);
        if (SupportsRayQuery)
            requiredExtensions.Add(VulkanHelpers.ExtensionRayQuery);
        HashSet<string> availableExtensions = new(physical.GetDeviceExtensions(), StringComparer.Ordinal);
        foreach (string extension in requiredExtensions)
        {
            if (!availableExtensions.Contains(extension))
                throw new VulkanException(Result.ErrorExtensionNotPresent, $"Device extension '{extension}'");
        }
        SupportsMemoryBudget = availableExtensions.Contains("VK_EXT_memory_budget");

        PhysicalDeviceFeatures supportedCoreFeatures;
        vk.GetPhysicalDeviceFeatures(physical.Handle, &supportedCoreFeatures);
        SupportsBcCompression = supportedCoreFeatures.TextureCompressionBC;
        SupportsSamplerAnisotropy = supportedCoreFeatures.SamplerAnisotropy;
        PhysicalDeviceFeatures enabledCoreFeatures = new()
        {
            ShaderStorageImageReadWithoutFormat = SupportsCompute,
            ShaderStorageImageWriteWithoutFormat = SupportsCompute,
            SamplerAnisotropy = SupportsSamplerAnisotropy,
            TextureCompressionBC = supportedCoreFeatures.TextureCompressionBC,
        };
        PhysicalDeviceRayQueryFeaturesKHR rayQueryFeatures = new()
        {
            SType = StructureType.PhysicalDeviceRayQueryFeaturesKhr,
            RayQuery = SupportsRayQuery,
        };
        PhysicalDeviceRayTracingPipelineFeaturesKHR rayTracingPipelineFeatures = new()
        {
            SType = StructureType.PhysicalDeviceRayTracingPipelineFeaturesKhr,
            PNext = SupportsRayQuery ? &rayQueryFeatures : null,
            RayTracingPipeline = SupportsRayTracing,
        };
        PhysicalDeviceAccelerationStructureFeaturesKHR accelerationStructureFeatures = new()
        {
            SType = StructureType.PhysicalDeviceAccelerationStructureFeaturesKhr,
            PNext = SupportsRayTracing ? &rayTracingPipelineFeatures : SupportsRayQuery ? &rayQueryFeatures : null,
            AccelerationStructure = SupportsAccelerationStructures,
        };
        PhysicalDeviceVulkan12Features features12 = new()
        {
            SType = StructureType.PhysicalDeviceVulkan12Features,
            PNext = SupportsAccelerationStructures ? &accelerationStructureFeatures
                : SupportsRayTracing ? &rayTracingPipelineFeatures
                : SupportsRayQuery ? &rayQueryFeatures : null,
            BufferDeviceAddress = SupportsBufferDeviceAddress,
            ShaderSampledImageArrayNonUniformIndexing = SupportsRayTracing && physical.RayTracing.NonUniformSampledImages,
        };
        PhysicalDeviceVulkan11Features features11 = new()
        {
            SType = StructureType.PhysicalDeviceVulkan11Features,
            PNext = &features12,
            ShaderDrawParameters = true,
        };
        PhysicalDeviceVulkan13Features features13 = new()
        {
            SType = StructureType.PhysicalDeviceVulkan13Features,
            PNext = &features11,
            DynamicRendering = physical.SupportsDynamicRendering,
            Synchronization2 = physical.SupportsSynchronization2,
        };

        Dictionary<uint, uint> baseQueues = new()
        {
            [physical.GraphicsFamilyIndex] = 1,
            [physical.PresentFamilyIndex] = 1,
            [physical.ComputeFamilyIndex] = 1,
            [physical.TransferFamilyIndex] = 1,
        };
        TemporalDevicePlan? plan = temporal is null ? null : TemporalDevicePlan.Create(vk, physical, surfaceExtension,
            surface, temporal, requiredExtensions, availableExtensions, baseQueues, &features12, &features13);
        PhysicalDeviceFeatures baseCoreFeatures = enabledCoreFeatures;
        PhysicalDeviceVulkan12Features baseFeatures12 = features12;
        PhysicalDeviceVulkan13Features baseFeatures13 = features13;
        PhysicalDeviceOpticalFlowFeaturesNV opticalFlow = new() { SType = StructureType.PhysicalDeviceOpticalFlowFeaturesNV };
        PhysicalDeviceComputeShaderDerivativesFeaturesKHR derivatives = new()
        {
            SType = StructureType.PhysicalDeviceComputeShaderDerivativesFeaturesKhr,
            ComputeDerivativeGroupLinear = true,
        };
        PhysicalDevicePresentIdFeaturesKHR presentId = new()
        {
            SType = StructureType.PhysicalDevicePresentIDFeaturesKhr,
            PresentId = true,
        };
        List<string> extensions = [.. requiredExtensions];
        if (SupportsMemoryBudget)
            extensions.Add("VK_EXT_memory_budget");
        if (plan is not null)
        {
            extensions.AddRange(plan.Extensions);
            enabledCoreFeatures.ShaderInt16 = plan.ShaderInt16;
            foreach (int offset in plan.Features12)
                *(uint*)((byte*)&features12 + offset) = 1;
            foreach (int offset in plan.Features13)
                *(uint*)((byte*)&features13 + offset) = 1;
            if (plan.Extensions.Contains(TemporalDevicePlan.ComputeDerivativesExtension))
            {
                derivatives.PNext = features13.PNext;
                features13.PNext = &derivatives;
            }
            if (plan.Extensions.Contains(TemporalDevicePlan.PresentIdExtension))
            {
                presentId.PNext = features13.PNext;
                features13.PNext = &presentId;
            }
            if (plan.OpticalFlow.Exists)
            {
                opticalFlow.OpticalFlow = true;
                opticalFlow.PNext = features13.PNext;
                features13.PNext = &opticalFlow;
            }
        }
        Result createResult = CreateDevice(vk, physical.Handle, extensions, plan?.Queues ?? baseQueues,
            &enabledCoreFeatures, &features13, out Device device);
        if (createResult != Result.Success && plan is not null && plan.OpticalFlow.Exists)
        {
            log.Warning($"Vulkan device creation with native optical flow failed ({createResult}); retrying in optical flow interop mode.");
            extensions.Remove(TemporalDevicePlan.OpticalFlowExtension);
            plan.Queues.Remove(plan.OpticalFlow.Family);
            plan = plan with { OpticalFlow = QueueLocation.Missing };
            features13.PNext = opticalFlow.PNext;
            createResult = CreateDevice(vk, physical.Handle, extensions, plan.Queues, &enabledCoreFeatures, &features13, out device);
        }
        if (createResult != Result.Success && plan is { EnabledFeatures.Length: > 0 })
        {
            log.Warning($"Vulkan device creation with temporal requirements failed ({createResult}); retrying with base requirements.");
            foreach (TemporalFeature feature in plan.EnabledFeatures)
                temporal!.DisableFeature(feature, "Vulkan device creation with the required temporal features failed.");
            plan = null;
            extensions = [.. requiredExtensions];
            if (SupportsMemoryBudget)
                extensions.Add("VK_EXT_memory_budget");
            enabledCoreFeatures = baseCoreFeatures;
            features12 = baseFeatures12;
            features13 = baseFeatures13;
            createResult = CreateDevice(vk, physical.Handle, extensions, baseQueues, &enabledCoreFeatures, &features13, out device);
        }
        createResult.ThrowIfNotSuccess(log, "vkCreateDevice");
        Handle = device;
        EnabledExtensions = extensions.ToArray();

        GraphicsQueue = GetQueue(physical.GraphicsFamilyIndex);
        PresentQueue = GetQueue(physical.PresentFamilyIndex);
        ComputeQueue = GetQueue(physical.ComputeFamilyIndex);
        TransferQueue = GetQueue(physical.TransferFamilyIndex);

        if (!vk.TryGetDeviceExtension(instance, Handle, out KhrSwapchain? swapchainExtension))
            throw new VulkanException(Result.ErrorExtensionNotPresent, "Loading VK_KHR_swapchain");
        _swapchainExtension = swapchainExtension;
        if (SupportsAccelerationStructures)
        {
            if (!vk.TryGetDeviceExtension(instance, Handle, out KhrAccelerationStructure? accelerationStructureExtension))
                throw new VulkanException(Result.ErrorExtensionNotPresent, "Loading VK_KHR_acceleration_structure");
            _accelerationStructureExtension = accelerationStructureExtension;
        }
        if (SupportsRayTracing)
        {
            if (!vk.TryGetDeviceExtension(instance, Handle, out KhrRayTracingPipeline? rayTracingPipelineExtension))
                throw new VulkanException(Result.ErrorExtensionNotPresent, "Loading VK_KHR_ray_tracing_pipeline");
            _rayTracingPipelineExtension = rayTracingPipelineExtension;
        }
        if (_temporal is not null)
        {
            QueueLocation graphics = plan?.StreamlineGraphics ?? QueueLocation.Missing;
            QueueLocation compute = plan?.StreamlineCompute ?? QueueLocation.Missing;
            QueueLocation optical = plan?.OpticalFlow ?? QueueLocation.Missing;
            QueueLocation ffxPresent = plan?.FfxPresent ?? QueueLocation.Missing;
            QueueLocation ffxAcquire = plan?.FfxAcquire ?? QueueLocation.Missing;
            _temporal.SetVulkanDevice(new TemporalNativeSession.VulkanDeviceInfo
            {
                Instance = (nuint)instance.Handle,
                Physical = (nuint)physical.Handle.Handle,
                Device = (nuint)Handle.Handle,
                GraphicsQueue = (nuint)GraphicsQueue.Handle,
                PresentQueue = (nuint)PresentQueue.Handle,
                ComputeQueue = (nuint)ComputeQueue.Handle,
                OpticalFlowQueue = optical.Exists ? (nuint)GetQueue(optical.Family, optical.Index).Handle : 0,
                GraphicsFamily = physical.GraphicsFamilyIndex,
                PresentFamily = physical.PresentFamilyIndex,
                ComputeFamily = physical.ComputeFamilyIndex,
                OpticalFlowFamily = optical.Family,
                OpticalFlowIndex = optical.Index,
                StreamlineGraphicsFamily = graphics.Family,
                StreamlineGraphicsIndex = graphics.Index,
                StreamlineComputeFamily = compute.Family,
                StreamlineComputeIndex = compute.Index,
                FfxPresentQueue = ffxPresent.Exists ? (nuint)GetQueue(ffxPresent.Family, ffxPresent.Index).Handle : 0,
                FfxImageAcquireQueue = ffxAcquire.Exists ? (nuint)GetQueue(ffxAcquire.Family, ffxAcquire.Index).Handle : 0,
                FfxPresentFamily = ffxPresent.Family,
                FfxPresentIndex = ffxPresent.Index,
                FfxImageAcquireFamily = ffxAcquire.Family,
                FfxImageAcquireIndex = ffxAcquire.Index,
            });
        }
        log.Debug($"Vulkan logical device created ({(plan?.Queues ?? baseQueues).Count} queue family(ies), compute IBL: {SupportsCompute}, BDA: {SupportsBufferDeviceAddress}, AS: {SupportsAccelerationStructures}, RT pipeline: {SupportsRayTracing}, ray query: {SupportsRayQuery})");
    }

    private static Result CreateDevice(Vk vk, PhysicalDevice physical, List<string> extensions, Dictionary<uint, uint> queues,
        PhysicalDeviceFeatures* core, PhysicalDeviceVulkan13Features* features13, out Device device)
    {
        DeviceQueueCreateInfo* infos = stackalloc DeviceQueueCreateInfo[queues.Count];
        int maxQueues = (int)queues.Values.Max();
        float* priorities = stackalloc float[maxQueues];
        new Span<float>(priorities, maxQueues).Fill(1f);
        int index = 0;
        foreach ((uint family, uint count) in queues)
        {
            infos[index++] = new DeviceQueueCreateInfo
            {
                SType = StructureType.DeviceQueueCreateInfo,
                QueueFamilyIndex = family,
                QueueCount = count,
                PQueuePriorities = priorities,
            };
        }

        byte** extensionPointers = VulkanHelpers.AllocUtf8Array(extensions, out uint extensionCount);
        try
        {
            DeviceCreateInfo createInfo = new()
            {
                SType = StructureType.DeviceCreateInfo,
                PNext = features13,
                QueueCreateInfoCount = (uint)queues.Count,
                PQueueCreateInfos = infos,
                EnabledExtensionCount = extensionCount,
                PpEnabledExtensionNames = extensionPointers,
                PEnabledFeatures = core,
            };
            return vk.CreateDevice(physical, &createInfo, null, out device);
        }
        finally
        {
            VulkanHelpers.FreeUtf8Array(extensionPointers, (int)extensionCount);
        }
    }

    private Queue GetQueue(uint familyIndex, uint queueIndex = 0)
    {
        _vk.GetDeviceQueue(Handle, familyIndex, queueIndex, out Queue queue);
        return queue;
    }

    public Result WaitIdle()
    {
        lock (PresentationLock)
        {
            _temporal?.Drain();
            lock (QueueLock)
            {
                nuint hook = _temporal?.GetVulkanFunction(TemporalNativeSession.VulkanFunction.DeviceWaitIdle) ?? 0;
                return hook != 0 ? ((delegate* unmanaged[Stdcall]<Device, Result>)hook)(Handle) : _vk.DeviceWaitIdle(Handle);
            }
        }
    }

    public void Dispose()
    {
        _vk.DestroyDevice(Handle, null);
    }

    private readonly record struct QueueLocation(uint Family, uint Index)
    {
        public static QueueLocation Missing => new(uint.MaxValue, uint.MaxValue);
        public bool Exists => Family != uint.MaxValue;
    }

    private sealed record TemporalDevicePlan(
        HashSet<string> Extensions, HashSet<int> Features12, HashSet<int> Features13, bool ShaderInt16,
        Dictionary<uint, uint> Queues, TemporalFeature[] EnabledFeatures,
        QueueLocation StreamlineGraphics, QueueLocation StreamlineCompute, QueueLocation OpticalFlow,
        QueueLocation FfxPresent, QueueLocation FfxAcquire)
    {
        public const string OpticalFlowExtension = "VK_NV_optical_flow";
        public const string ComputeDerivativesExtension = "VK_KHR_compute_shader_derivatives";
        public const string PresentIdExtension = "VK_KHR_present_id";
        private const string LowLatencyExtension = "VK_NV_low_latency2";
        private const QueueFlags TransferCapable = QueueFlags.GraphicsBit | QueueFlags.ComputeBit | QueueFlags.TransferBit;

        private static readonly Dictionary<string, int> Offsets12 = GetFeatureOffsets<PhysicalDeviceVulkan12Features>();
        private static readonly Dictionary<string, int> Offsets13 = GetFeatureOffsets<PhysicalDeviceVulkan13Features>();

        private static Dictionary<string, int> GetFeatureOffsets<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] T>() where T : unmanaged =>
            typeof(T).GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(field => field.FieldType == typeof(Bool32))
                .ToDictionary(field => field.Name, field => (int)Marshal.OffsetOf<T>(field.Name), StringComparer.OrdinalIgnoreCase);

        public static TemporalDevicePlan? Create(Vk vk, VulkanPhysicalDevice physical, KhrSurface surfaceExtension,
            SurfaceKHR surface, TemporalNativeSession temporal, List<string> baseExtensions, HashSet<string> availableExtensions,
            Dictionary<uint, uint> baseQueues, PhysicalDeviceVulkan12Features* base12, PhysicalDeviceVulkan13Features* base13)
        {
            bool opticalAvailable = availableExtensions.Contains(OpticalFlowExtension);
            bool derivativesAvailable = availableExtensions.Contains(ComputeDerivativesExtension);
            bool presentIdAvailable = availableExtensions.Contains(PresentIdExtension);
            PhysicalDeviceOpticalFlowFeaturesNV optical = new() { SType = StructureType.PhysicalDeviceOpticalFlowFeaturesNV };
            PhysicalDeviceComputeShaderDerivativesFeaturesKHR derivatives = new()
            {
                SType = StructureType.PhysicalDeviceComputeShaderDerivativesFeaturesKhr,
                PNext = opticalAvailable ? &optical : null,
            };
            PhysicalDevicePresentIdFeaturesKHR presentId = new()
            {
                SType = StructureType.PhysicalDevicePresentIDFeaturesKhr,
                PNext = derivativesAvailable ? &derivatives : derivatives.PNext,
            };
            PhysicalDeviceVulkan13Features supported13 = new()
            {
                SType = StructureType.PhysicalDeviceVulkan13Features,
                PNext = presentIdAvailable ? &presentId : presentId.PNext,
            };
            PhysicalDeviceVulkan12Features supported12 = new()
            {
                SType = StructureType.PhysicalDeviceVulkan12Features,
                PNext = &supported13,
            };
            PhysicalDeviceFeatures2 supported = new() { SType = StructureType.PhysicalDeviceFeatures2, PNext = &supported12 };
            vk.GetPhysicalDeviceFeatures2(physical.Handle, &supported);
            uint familyCount = 0;
            vk.GetPhysicalDeviceQueueFamilyProperties(physical.Handle, &familyCount, null);
            QueueFamilyProperties[] families = new QueueFamilyProperties[familyCount];
            fixed (QueueFamilyProperties* familyPointer = families)
                vk.GetPhysicalDeviceQueueFamilyProperties(physical.Handle, &familyCount, familyPointer);
            bool[] presentSupport = new bool[familyCount];
            for (uint family = 0; family < familyCount; family++)
                presentSupport[family] = surfaceExtension.GetPhysicalDeviceSurfaceSupport(physical.Handle, family, surface, out Bool32 present) == Result.Success && present;

            HashSet<string> extensions = new(StringComparer.Ordinal);
            HashSet<int> features12 = [];
            HashSet<int> features13 = [];
            List<TemporalFeature> enabledFeatures = [];
            bool shaderInt16 = false;
            TemporalNativeSession.QueueRequirements demands = default;
            Dictionary<uint, uint> queues = new(baseQueues);
            QueueLocation[] locations = [QueueLocation.Missing, QueueLocation.Missing, QueueLocation.Missing, QueueLocation.Missing];
            foreach (TemporalFeature feature in Enum.GetValues<TemporalFeature>())
            {
                IReadOnlyList<string> rawExtensions = temporal.GetVulkanRequirements(feature, TemporalNativeSession.VulkanRequirement.DeviceExtension);
                TemporalNativeSession.QueueRequirements request = temporal.GetVulkanQueueRequirements(feature);
                string[] required = rawExtensions.Where(extension => extension != OpticalFlowExtension).ToArray();
                if (required.Contains(LowLatencyExtension) && !required.Contains(PresentIdExtension))
                    required = [.. required, PresentIdExtension];
                bool needsInt16 = (feature is TemporalFeature.FsrUpscaling or TemporalFeature.FsrFrameGeneration) && rawExtensions.Count != 0;
                string? missingExtension = required.FirstOrDefault(extension => !availableExtensions.Contains(extension));
                if (missingExtension is not null)
                {
                    temporal.DisableFeature(feature, $"Required Vulkan device extension {missingExtension} is not available.");
                    continue;
                }
                if (required.Contains(ComputeDerivativesExtension) && !derivatives.ComputeDerivativeGroupLinear)
                {
                    temporal.DisableFeature(feature, "Required Vulkan device feature computeDerivativeGroupLinear is not available.");
                    continue;
                }
                if (required.Contains(PresentIdExtension) && !presentId.PresentId)
                {
                    temporal.DisableFeature(feature, "Required Vulkan device feature presentId is not available.");
                    continue;
                }
                if (needsInt16 && !supported.Features.ShaderInt16)
                {
                    temporal.DisableFeature(feature, "Required Vulkan device feature shaderInt16 is not available.");
                    continue;
                }
                if (!TryGetFeatureOffsets(temporal.GetVulkanRequirements(feature, TemporalNativeSession.VulkanRequirement.Feature12),
                        Offsets12, &supported12, base12, out List<int> required12, out string? missingFeature) ||
                    !TryGetFeatureOffsets(temporal.GetVulkanRequirements(feature, TemporalNativeSession.VulkanRequirement.Feature13),
                        Offsets13, &supported13, base13, out List<int> required13, out missingFeature))
                {
                    temporal.DisableFeature(feature, $"Required Vulkan device feature {missingFeature} is not available.");
                    continue;
                }

                TemporalNativeSession.QueueRequirements combined = new()
                {
                    Graphics = demands.Graphics + request.Graphics,
                    Compute = demands.Compute + request.Compute,
                    OpticalFlow = demands.OpticalFlow + request.OpticalFlow,
                    Present = demands.Present + request.Present,
                    ImageAcquire = demands.ImageAcquire + request.ImageAcquire,
                };
                if (!TryPlanQueues(physical, families, presentSupport, baseQueues, combined,
                        out Dictionary<uint, uint> candidateQueues, out QueueLocation[] candidateLocations))
                {
                    temporal.DisableFeature(feature, "The Vulkan device has insufficient compatible queues for this temporal feature.");
                    continue;
                }

                string[] extraExtensions = required.Where(extension => !baseExtensions.Contains(extension)).ToArray();
                if (extraExtensions.Length > 0 || required12.Count > 0 || required13.Count > 0 || needsInt16 ||
                    request.Graphics != 0 || request.Compute != 0 || request.Present != 0 || request.ImageAcquire != 0)
                    enabledFeatures.Add(feature);
                shaderInt16 |= needsInt16;
                extensions.UnionWith(extraExtensions);
                features12.UnionWith(required12);
                features13.UnionWith(required13);
                demands = combined;
                queues = candidateQueues;
                locations = candidateLocations;
            }

            QueueLocation opticalQueue = QueueLocation.Missing;
            if (demands.OpticalFlow != 0 && opticalAvailable && optical.OpticalFlow)
            {
                for (uint family = 0; family < familyCount; family++)
                {
                    QueueFamilyProperties properties = families[family];
                    if ((properties.QueueFlags & QueueFlags.OpticalFlowBitNV) == 0 || (properties.QueueFlags & TransferCapable) != 0)
                        continue;
                    if (!queues.ContainsKey(family) && properties.QueueCount >= demands.OpticalFlow)
                    {
                        queues.Add(family, demands.OpticalFlow);
                        opticalQueue = new QueueLocation(family, 0);
                        extensions.Add(OpticalFlowExtension);
                    }
                    break;
                }
            }
            if (extensions.Count == 0 && enabledFeatures.Count == 0)
                return null;
            return new TemporalDevicePlan(extensions, features12, features13, shaderInt16, queues, enabledFeatures.ToArray(),
                locations[1], locations[2], opticalQueue, locations[0], locations[3]);
        }

        private static bool TryGetFeatureOffsets(IReadOnlyList<string> names, Dictionary<string, int> offsets,
            void* supported, void* enabled, out List<int> required, out string? missing)
        {
            required = [];
            foreach (string name in names)
            {
                if (!offsets.TryGetValue(name, out int offset) || *(uint*)((byte*)supported + offset) == 0)
                {
                    missing = name;
                    return false;
                }
                if (*(uint*)((byte*)enabled + offset) == 0)
                    required.Add(offset);
            }
            missing = null;
            return true;
        }

        private static bool TryPlanQueues(VulkanPhysicalDevice physical, QueueFamilyProperties[] families, bool[] presentSupport,
            Dictionary<uint, uint> baseQueues, TemporalNativeSession.QueueRequirements demand,
            out Dictionary<uint, uint> queues, out QueueLocation[] locations)
        {
            Dictionary<uint, uint> counts = new(baseQueues);
            QueueLocation[] allocated = [QueueLocation.Missing, QueueLocation.Missing, QueueLocation.Missing, QueueLocation.Missing];
            uint[] needs = [demand.Present, demand.Graphics, demand.Compute, demand.ImageAcquire];
            uint[] preferred = [physical.PresentFamilyIndex, physical.GraphicsFamilyIndex, physical.ComputeFamilyIndex, physical.TransferFamilyIndex];
            queues = counts;
            locations = allocated;
            return Find(0);

            bool Find(int role)
            {
                if (role == needs.Length)
                    return true;
                uint required = needs[role];
                if (required == 0)
                    return Find(role + 1);
                uint first = preferred[role];
                if (Use(first))
                    return true;
                for (uint family = 0; family < families.Length; family++)
                    if (family != first && Use(family))
                        return true;
                return false;

                bool Use(uint family)
                {
                    QueueFamilyProperties properties = families[family];
                    QueueFlags flags = properties.QueueFlags;
                    bool compatible = role switch
                    {
                        0 => presentSupport[family] && (flags & TransferCapable) != 0,
                        1 => (flags & QueueFlags.GraphicsBit) != 0,
                        2 => (flags & QueueFlags.ComputeBit) != 0,
                        _ => (flags & TransferCapable) != 0,
                    };
                    uint used = counts.GetValueOrDefault(family);
                    if (!compatible || used > properties.QueueCount || required > properties.QueueCount - used)
                        return false;
                    counts[family] = used + required;
                    allocated[role] = new QueueLocation(family, used);
                    if (Find(role + 1))
                        return true;
                    if (used == 0)
                        counts.Remove(family);
                    else
                        counts[family] = used;
                    allocated[role] = QueueLocation.Missing;
                    return false;
                }
            }
        }
    }
}
