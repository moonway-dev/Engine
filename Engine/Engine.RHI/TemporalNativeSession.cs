using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;

namespace Engine.RHI;

public sealed unsafe class TemporalNativeSession : ITemporalGraphics, IDisposable
{
    private const uint AbiVersion = 1;
    private readonly nint _library;
    private readonly Exports _exports;
    private readonly Func<ICommandBuffer, nuint> _getCommandHandle;
    private readonly Func<ICommandBuffer, ITexture, bool, Texture> _getTexture;
    private readonly Action<ICommandBuffer> _afterRecord;
    private readonly Dictionary<TemporalFeature, string> _unavailable = [];
    private nuint _context;
    private bool _vsync;
    private bool _frameOpen;
    private bool _simulationEnded;
    private bool _framePrepared;
    private ulong _frameId;
    private ulong _lastPreparation;
    private ulong _lastSubmittedPreparation;
    private ulong _drainedThrough;
    private FrameGenerationMode _requestedMode;
    private FrameGenerationMode _nativeMode;

    private TemporalNativeSession(nint library, Exports exports, nuint context, bool vsync,
        Func<ICommandBuffer, nuint> getCommandHandle, Func<ICommandBuffer, ITexture, bool, Texture> getTexture,
        Action<ICommandBuffer> afterRecord)
    {
        _library = library;
        _exports = exports;
        _context = context;
        _vsync = vsync;
        _getCommandHandle = getCommandHandle;
        _getTexture = getTexture;
        _afterRecord = afterRecord;
    }

    public object SynchronizationRoot { get; } = new();

    public static TemporalNativeSession? TryCreate(GraphicsBackend backend, FrameGenerationMode startupMode, bool vsync,
        ILogger log, Func<ICommandBuffer, nuint> getCommandHandle, Func<ICommandBuffer, ITexture, bool, Texture> getTexture,
        Action<ICommandBuffer> afterRecord)
    {
        uint nativeBackend = backend switch
        {
            GraphicsBackend.DirectX12 => 1,
            GraphicsBackend.Vulkan => 2,
            _ => 0,
        };
        if (nativeBackend == 0 || !OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return null;

        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Data", "ThirdParty"));
        string path = Path.Combine(root, "Engine.Temporal.Native.dll");
        if (!NativeLibrary.TryLoad(path, out nint library))
        {
            if (File.Exists(path))
                log.Warning($"Could not load the temporal graphics bridge at '{path}'. Using the native renderer without vendor features.");
            return null;
        }

        bool ownsLibrary = false;
        try
        {
            if (!NativeLibrary.TryGetExport(library, "et_abi_version", out nint version) ||
                ((delegate* unmanaged[Cdecl]<uint>)version)() != AbiVersion)
            {
                log.Warning("The temporal graphics bridge ABI is incompatible. Vendor features are disabled.");
                return null;
            }

            Exports exports = new(library);
            nuint context;
            fixed (char* rootPointer = root)
                context = exports.Create(rootPointer, nativeBackend, (int)startupMode);
            if (context == 0)
            {
                log.Warning("The temporal graphics bridge could not initialize. Vendor features are disabled.");
                return null;
            }

            TemporalNativeSession session = new(library, exports, context, vsync, getCommandHandle, getTexture, afterRecord);
            ownsLibrary = true;
            log.Information($"Temporal graphics bridge initialized for {backend} (startup frame generation {startupMode}).");
            return session;
        }
        catch (EntryPointNotFoundException exception)
        {
            log.Warning($"The temporal graphics bridge is missing a required export. Vendor features are disabled. {exception.Message}");
            return null;
        }
        finally
        {
            if (!ownsLibrary)
                NativeLibrary.Free(library);
        }
    }

    public void SetDxDevice(nuint device, nuint queue, ulong adapterLuid) => _exports.DxDevice(_context, device, queue, adapterLuid);

    public nuint GetDxDeviceInterface(nuint device) => _exports.DxDeviceInterface(_context, device);

    public nuint GetDxQueueInterface(nuint queue) => _exports.DxQueueInterface(_context, queue);

    public nuint GetDxFactory(nuint factory) => _exports.DxFactory(_context, factory);

    public bool SetDxSwapchain(nuint factory, nuint hwnd, ref nuint swapchain)
    {
        fixed (nuint* pointer = &swapchain)
            return _exports.DxSwapchain(_context, factory, hwnd, pointer) != 0;
    }

    public IReadOnlyList<string> GetVulkanRequirements(TemporalFeature feature, VulkanRequirement group)
    {
        if (_unavailable.ContainsKey(feature))
            return [];
        List<string> requirements = [];
        for (int index = 0; ; index++)
        {
            nint pointer = _exports.VkRequirement(_context, (int)feature, (int)group, index);
            if (pointer == 0)
                return requirements;
            if (Marshal.PtrToStringUTF8(pointer) is { Length: > 0 } requirement)
                requirements.Add(requirement);
        }
    }

    public QueueRequirements GetVulkanQueueRequirements(TemporalFeature feature)
    {
        QueueRequirements requirements = default;
        if (!_unavailable.ContainsKey(feature))
            _exports.VkQueues(_context, (int)feature, &requirements);
        return requirements;
    }

    public void SetVulkanDevice(in VulkanDeviceInfo device)
    {
        fixed (VulkanDeviceInfo* pointer = &device)
            _exports.VkDevice(_context, pointer);
    }

    public nuint GetVulkanFunction(VulkanFunction function)
    {
        lock (SynchronizationRoot)
            return _context == 0 ? 0 : _exports.VkFunction(_context, (int)function);
    }

    public bool SetVulkanSwapchain(void* createInfo, ref ulong swapchain)
    {
        fixed (ulong* pointer = &swapchain)
            return _exports.VkSwapchain(_context, createInfo, pointer) != 0;
    }

    public void ReleaseSwapchain() => _exports.ReleaseSwapchain(_context);

    public void DisableFeature(TemporalFeature feature, string reason)
    {
        if (_unavailable.TryAdd(feature, reason))
            _exports.DisableFeature(_context, (int)feature);
    }

    public TemporalFeatureSupport GetSupport(TemporalFeature feature, FrameGenerationMode mode = FrameGenerationMode.Off)
    {
        lock (SynchronizationRoot)
        {
            if (_context == 0)
                return new(false, "The temporal graphics session is closed.");
            if (_unavailable.TryGetValue(feature, out string? reason))
                return new(false, reason);
            Support support = default;
            _exports.Support(_context, (int)feature, (int)mode, _vsync ? 1 : 0, &support);
            return new(support.Supported != 0, Marshal.PtrToStringUTF8(support.Reason) ?? string.Empty,
                Marshal.PtrToStringUTF8(support.Implementation));
        }
    }

    public Size2D GetRenderSize(TemporalFeature feature, TemporalQuality quality, Size2D output)
    {
        lock (SynchronizationRoot)
        {
            if (_context == 0 || _unavailable.ContainsKey(feature) || output.Width <= 0 || output.Height <= 0)
                return default;
            uint width = 0, height = 0;
            return _exports.Size(_context, (int)feature, (int)quality, (uint)output.Width, (uint)output.Height, &width, &height) != 0 &&
                width > 0 && height > 0 && width <= (uint)output.Width && height <= (uint)output.Height
                ? new Size2D((int)width, (int)height) : default;
        }
    }

    public bool Evaluate(ICommandBuffer commandBuffer, in TemporalFrame frame)
    {
        lock (SynchronizationRoot)
            return EvaluateCore(commandBuffer, frame);
    }

    private bool EvaluateCore(ICommandBuffer commandBuffer, in TemporalFrame frame)
    {
        if (!_frameOpen || _unavailable.ContainsKey(frame.Feature) || !ValidSizes(frame.Parameters))
            return false;
        nuint command = _getCommandHandle(commandBuffer);
        if (command == 0)
            return false;
        NativeFrame native = new()
        {
            Parameters = new FrameParameters(frame.Parameters, _frameId),
            Feature = (int)frame.Feature,
            Quality = (int)frame.Quality,
            Color = Describe(commandBuffer, frame.Color),
            Depth = Describe(commandBuffer, frame.Depth),
            Motion = Describe(commandBuffer, frame.Motion),
            Output = Describe(commandBuffer, frame.Output, output: true),
            ReactiveMask = Describe(commandBuffer, frame.ReactiveMask),
            CompositionMask = Describe(commandBuffer, frame.CompositionMask),
            DiffuseAlbedo = Describe(commandBuffer, frame.DiffuseAlbedo),
            SpecularAlbedo = Describe(commandBuffer, frame.SpecularAlbedo),
            NormalRoughness = Describe(commandBuffer, frame.NormalRoughness),
            SpecularHitDistance = Describe(commandBuffer, frame.SpecularHitDistance),
        };
        if (native.Color.Resource == 0 || native.Depth.Resource == 0 || native.Motion.Resource == 0 || native.Output.Resource == 0 ||
            native.Output.Resource == native.Color.Resource)
            return false;
        if (frame.Feature == TemporalFeature.DlssRayReconstruction && (native.DiffuseAlbedo.Resource == 0 ||
            native.SpecularAlbedo.Resource == 0 || native.NormalRoughness.Resource == 0 || native.SpecularHitDistance.Resource == 0))
            return false;
        EndSimulation();
        bool success = _exports.Evaluate(_context, command, &native) != 0;
        _afterRecord(commandBuffer);
        return success;
    }

    public bool PrepareFrameGeneration(ICommandBuffer commandBuffer, in TemporalPresentationFrame frame)
    {
        lock (SynchronizationRoot)
            return PrepareFrameGenerationCore(commandBuffer, frame);
    }

    private bool PrepareFrameGenerationCore(ICommandBuffer commandBuffer, in TemporalPresentationFrame frame)
    {
        _framePrepared = false;
        if (!_frameOpen || frame.Mode == FrameGenerationMode.Off || frame.Mode != _requestedMode || !ValidSizes(frame.Parameters))
            return false;
        TemporalFeature feature = frame.Mode == FrameGenerationMode.Fsr ? TemporalFeature.FsrFrameGeneration : TemporalFeature.DlssFrameGeneration;
        nuint command = _getCommandHandle(commandBuffer);
        if (command == 0 || !GetSupport(feature, frame.Mode).Supported)
            return false;
        Presentation native = new()
        {
            Parameters = new FrameParameters(frame.Parameters, _frameId),
            Mode = (int)frame.Mode,
            HudlessColor = Describe(commandBuffer, frame.HudlessColor),
            Depth = Describe(commandBuffer, frame.Depth),
            Motion = Describe(commandBuffer, frame.Motion),
            UiColor = Describe(commandBuffer, frame.UiColor),
        };
        if (native.HudlessColor.Resource == 0 || native.Depth.Resource == 0 || native.Motion.Resource == 0 ||
            (frame.UiColor is not null && native.UiColor.Resource == 0))
            return false;

        EndSimulation();
        SetNativeMode(frame.Mode);
        _lastPreparation = _frameId;
        _framePrepared = _exports.Prepare(_context, command, &native) != 0;
        _afterRecord(commandBuffer);
        if (!_framePrepared)
            SetNativeMode(FrameGenerationMode.Off);
        return _framePrepared;
    }

    private Texture Describe(ICommandBuffer commandBuffer, ITexture? texture, bool output = false) =>
        texture is null ? default : _getTexture(commandBuffer, texture, output);

    private static bool ValidSizes(in TemporalFrameParameters parameters) =>
        parameters.RenderSize.Width > 0 && parameters.RenderSize.Height > 0 &&
        parameters.OutputSize.Width > 0 && parameters.OutputSize.Height > 0;

    public int PresentedFrames { get; private set; } = 1;

    public ulong CurrentPresentation => _frameOpen && _lastPreparation == _frameId ? _frameId : 0;

    public void BeginFrame()
    {
        _frameId++;
        _frameOpen = true;
        _simulationEnded = false;
        _framePrepared = false;
        _exports.Marker(_context, 0, _frameId);
    }

    private void EndSimulation()
    {
        if (_simulationEnded)
            return;
        _exports.Marker(_context, 1, _frameId);
        _simulationEnded = true;
    }

    public void BeginSubmit()
    {
        if (!_framePrepared && _nativeMode != FrameGenerationMode.Off)
            PausePresentation();
        EndSimulation();
        _exports.Marker(_context, 2, _frameId);
    }

    public void EndSubmit() => _exports.Marker(_context, 3, _frameId);

    public void BeginPresent() => _exports.Marker(_context, 4, _frameId);

    public void EndPresent(bool presented)
    {
        _exports.Marker(_context, 5, _frameId);
        if (_lastPreparation == _frameId)
            _lastSubmittedPreparation = _frameId;
        _frameOpen = false;
        int reported = presented ? _exports.Presented(_context) : 0;
        PresentedFrames = presented ? (_framePrepared ? Math.Max(1, reported) : 1) : 0;
    }

    public void SetFrameGeneration(FrameGenerationMode mode)
    {
        lock (SynchronizationRoot)
        {
            if (_context == 0 || _requestedMode == mode)
                return;
            _requestedMode = mode;
            PausePresentation();
        }
    }

    public void SetVSync(bool vsync)
    {
        lock (SynchronizationRoot)
        {
            if (_context == 0 || _vsync == vsync)
                return;
            PausePresentation();
            _vsync = vsync;
            _exports.Mode(_context, (int)FrameGenerationMode.Off, _vsync ? 1 : 0);
        }
    }

    public void PausePresentation()
    {
        lock (SynchronizationRoot)
        {
            _framePrepared = false;
            SetNativeMode(FrameGenerationMode.Off);
            DrainThrough(_lastSubmittedPreparation);
        }
    }

    private void SetNativeMode(FrameGenerationMode mode)
    {
        if (_nativeMode == mode)
            return;
        _exports.Mode(_context, (int)mode, _vsync ? 1 : 0);
        _nativeMode = mode;
    }

    public void Invalidate(uint viewId)
    {
        lock (SynchronizationRoot)
        {
            if (_context != 0)
                _exports.Invalidate(_context, viewId);
        }
    }

    public void DrainThrough(ulong frameId)
    {
        lock (SynchronizationRoot)
        {
            if (frameId > _drainedThrough)
                Drain();
        }
    }

    public void Drain()
    {
        lock (SynchronizationRoot)
        {
            if (_context == 0)
                return;
            ulong submitted = Volatile.Read(ref _lastSubmittedPreparation);
            _exports.Drain(_context);
            _drainedThrough = submitted;
        }
    }

    public void Dispose()
    {
        lock (SynchronizationRoot)
        {
            if (_context == 0)
                return;
            _frameOpen = false;
            _exports.Destroy(_context);
            _context = 0;
            NativeLibrary.Free(_library);
        }
    }

    public enum VulkanRequirement { InstanceExtension, DeviceExtension, Feature12, Feature13 }

    public enum VulkanFunction
    {
        CreateSwapchain, DestroySwapchain, GetSwapchainImages, AcquireNextImage,
        QueuePresent, AcquireNextImage2, DeviceWaitIdle, CreateWin32Surface, DestroySurface,
    }

    [StructLayout(LayoutKind.Sequential)]
    public readonly struct Texture(nuint resource, nuint view, uint format, uint width, uint height, uint usage, uint state)
    {
        public readonly nuint Resource = resource, View = view;
        public readonly uint Format = format, Width = width, Height = height, Usage = usage, State = state;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VulkanDeviceInfo
    {
        public nuint Instance, Physical, Device, GraphicsQueue, PresentQueue, ComputeQueue, OpticalFlowQueue;
        public uint GraphicsFamily, PresentFamily, ComputeFamily, OpticalFlowFamily;
        public uint GraphicsIndex, PresentIndex, ComputeIndex, OpticalFlowIndex;
        public uint StreamlineGraphicsFamily, StreamlineComputeFamily, StreamlineGraphicsIndex, StreamlineComputeIndex;
        public nuint FfxPresentQueue, FfxImageAcquireQueue;
        public uint FfxPresentFamily, FfxImageAcquireFamily, FfxPresentIndex, FfxImageAcquireIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct QueueRequirements
    {
        public uint Graphics, Compute, OpticalFlow, Present, ImageAcquire;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct FrameParameters(in TemporalFrameParameters source, ulong frameId)
    {
        public readonly uint RenderWidth = (uint)source.RenderSize.Width, RenderHeight = (uint)source.RenderSize.Height;
        public readonly uint OutputWidth = (uint)source.OutputSize.Width, OutputHeight = (uint)source.OutputSize.Height;
        public readonly Matrix4x4 View = source.View, Projection = source.Projection;
        public readonly Matrix4x4 PreviousView = source.PreviousView, PreviousProjection = source.PreviousProjection;
        public readonly float JitterX = source.Jitter.X, JitterY = source.Jitter.Y, Exposure = source.Exposure;
        public readonly float NearPlane = source.NearPlane, FarPlane = source.FarPlane, VerticalFov = source.VerticalFov, DeltaTime = source.DeltaTime;
        public readonly uint Reset = source.Reset ? 1u : 0u;
        public readonly ulong FrameId = frameId;
        public readonly uint ViewId = source.ViewId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFrame
    {
        public FrameParameters Parameters;
        public int Feature, Quality;
        public Texture Color, Depth, Motion, Output, ReactiveMask, CompositionMask;
        public Texture DiffuseAlbedo, SpecularAlbedo, NormalRoughness, SpecularHitDistance;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Presentation
    {
        public FrameParameters Parameters;
        public int Mode;
        public Texture HudlessColor, Depth, Motion, UiColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Support
    {
        public int Supported;
        public nint Reason, Implementation;
    }

    private readonly struct Exports(nint library)
    {
        public readonly delegate* unmanaged[Cdecl]<char*, uint, int, nuint> Create = (delegate* unmanaged[Cdecl]<char*, uint, int, nuint>)NativeLibrary.GetExport(library, "et_create");
        public readonly delegate* unmanaged[Cdecl]<nuint, void> Destroy = (delegate* unmanaged[Cdecl]<nuint, void>)NativeLibrary.GetExport(library, "et_destroy");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, nuint, ulong, void> DxDevice = (delegate* unmanaged[Cdecl]<nuint, nuint, nuint, ulong, void>)NativeLibrary.GetExport(library, "et_dx_device");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, nuint> DxDeviceInterface = (delegate* unmanaged[Cdecl]<nuint, nuint, nuint>)NativeLibrary.GetExport(library, "et_dx_device_interface");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, nuint> DxQueueInterface = (delegate* unmanaged[Cdecl]<nuint, nuint, nuint>)NativeLibrary.GetExport(library, "et_dx_queue_interface");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, nuint> DxFactory = (delegate* unmanaged[Cdecl]<nuint, nuint, nuint>)NativeLibrary.GetExport(library, "et_dx_factory");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, nuint, nuint*, int> DxSwapchain = (delegate* unmanaged[Cdecl]<nuint, nuint, nuint, nuint*, int>)NativeLibrary.GetExport(library, "et_dx_swapchain");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, int, int, nint> VkRequirement = (delegate* unmanaged[Cdecl]<nuint, int, int, int, nint>)NativeLibrary.GetExport(library, "et_vk_requirement");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, QueueRequirements*, void> VkQueues = (delegate* unmanaged[Cdecl]<nuint, int, QueueRequirements*, void>)NativeLibrary.GetExport(library, "et_vk_queues");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, void> DisableFeature = (delegate* unmanaged[Cdecl]<nuint, int, void>)NativeLibrary.GetExport(library, "et_disable_feature");
        public readonly delegate* unmanaged[Cdecl]<nuint, VulkanDeviceInfo*, void> VkDevice = (delegate* unmanaged[Cdecl]<nuint, VulkanDeviceInfo*, void>)NativeLibrary.GetExport(library, "et_vk_device");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, nuint> VkFunction = (delegate* unmanaged[Cdecl]<nuint, int, nuint>)NativeLibrary.GetExport(library, "et_vk_function");
        public readonly delegate* unmanaged[Cdecl]<nuint, void*, ulong*, int> VkSwapchain = (delegate* unmanaged[Cdecl]<nuint, void*, ulong*, int>)NativeLibrary.GetExport(library, "et_vk_swapchain");
        public readonly delegate* unmanaged[Cdecl]<nuint, void> ReleaseSwapchain = (delegate* unmanaged[Cdecl]<nuint, void>)NativeLibrary.GetExport(library, "et_release_swapchain");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, int, int, Support*, void> Support = (delegate* unmanaged[Cdecl]<nuint, int, int, int, Support*, void>)NativeLibrary.GetExport(library, "et_support");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, int, uint, uint, uint*, uint*, int> Size = (delegate* unmanaged[Cdecl]<nuint, int, int, uint, uint, uint*, uint*, int>)NativeLibrary.GetExport(library, "et_size");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, NativeFrame*, int> Evaluate = (delegate* unmanaged[Cdecl]<nuint, nuint, NativeFrame*, int>)NativeLibrary.GetExport(library, "et_evaluate");
        public readonly delegate* unmanaged[Cdecl]<nuint, nuint, Presentation*, int> Prepare = (delegate* unmanaged[Cdecl]<nuint, nuint, Presentation*, int>)NativeLibrary.GetExport(library, "et_prepare");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, int, void> Mode = (delegate* unmanaged[Cdecl]<nuint, int, int, void>)NativeLibrary.GetExport(library, "et_mode");
        public readonly delegate* unmanaged[Cdecl]<nuint, uint, void> Invalidate = (delegate* unmanaged[Cdecl]<nuint, uint, void>)NativeLibrary.GetExport(library, "et_invalidate");
        public readonly delegate* unmanaged[Cdecl]<nuint, void> Drain = (delegate* unmanaged[Cdecl]<nuint, void>)NativeLibrary.GetExport(library, "et_drain");
        public readonly delegate* unmanaged[Cdecl]<nuint, int, ulong, void> Marker = (delegate* unmanaged[Cdecl]<nuint, int, ulong, void>)NativeLibrary.GetExport(library, "et_marker");
        public readonly delegate* unmanaged[Cdecl]<nuint, int> Presented = (delegate* unmanaged[Cdecl]<nuint, int>)NativeLibrary.GetExport(library, "et_presented");
    }
}
