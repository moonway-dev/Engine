using VkImageLayout = Silk.NET.Vulkan.ImageLayout;
using VkSemaphore = Silk.NET.Vulkan.Semaphore;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using VkFormat = Silk.NET.Vulkan.Format;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using TemporalFunction = Engine.RHI.TemporalNativeSession.VulkanFunction;

namespace Engine.Backends.Vulkan;

internal unsafe sealed class VulkanSwapchain : ISwapchain, IDisposable
{
    private readonly Vk _vk;
    private readonly VulkanDevice _device;
    private readonly KhrSurface _khrSurface;
    private readonly SurfaceKHR _surface;
    private readonly ILogger _log;
    private readonly TemporalNativeSession? _temporal;
    private readonly bool _startupFsr;
    private readonly bool _streamlineSurface;
    private readonly Action _waitForRecreation;
    private SwapchainKHR _handle;
    private SwapchainHooks _hooks;
    private bool _ffxWrapped;
    private bool _streamlineWrapped;
    private bool _nativeAttached;
    private bool _stockOnly;
    private ImageView[] _imageViews = [];
    private VulkanSwapchainImage[] _renderTargets = [];
    private Image[] _images = [];
    private Size2D _requestedExtent;
    private bool _dirty;

    public bool IsSuspended { get; private set; }

    public ulong Generation { get; private set; }

    public TextureFormat Format { get; private set; } = TextureFormat.Unknown;

    public Engine.RHI.ImageLayout PresentLayout => _streamlineWrapped
        ? Engine.RHI.ImageLayout.TransferSrcOptimal : Engine.RHI.ImageLayout.PresentSrcKhr;

    public VkFormat VulkanFormat { get; private set; }

    public Size2D Extent { get; private set; }

    public uint ImageCount => (uint)_imageViews.Length;

    public ITexture GetRenderTarget(uint imageIndex) => _renderTargets[imageIndex];

    public SwapchainKHR Handle => _handle;

    public bool VSync { get; set; }

    public void RequestRecreation() => _dirty = true;

    public VulkanSwapchain(Vk vk, VulkanDevice device, KhrSurface khrSurface, SurfaceKHR surface, bool vsync, Size2D fallbackExtent,
        ILogger log, TemporalNativeSession? temporal, FrameGenerationMode startupMode, bool streamlineSurface, Action waitForRecreation)
    {
        _vk = vk;
        _device = device;
        _khrSurface = khrSurface;
        _surface = surface;
        _log = log;
        _temporal = temporal;
        _startupFsr = startupMode == FrameGenerationMode.Fsr;
        _streamlineSurface = streamlineSurface;
        _waitForRecreation = waitForRecreation;
        VSync = vsync;
        Extent = fallbackExtent;
        _requestedExtent = fallbackExtent;
        CreateOrRecreate(fallbackExtent);
    }

    public void Resize(Size2D newExtent)
    {
        _requestedExtent = newExtent;
        if (newExtent.Width == 0 || newExtent.Height == 0)
        {
            IsSuspended = true;
            return;
        }
        IsSuspended = false;
        if (newExtent != Extent || _dirty)
        {
            Extent = newExtent;
            _dirty = true;
        }
    }

    public void EnsureValid()
    {
        if (IsSuspended || _requestedExtent.Width == 0 || _requestedExtent.Height == 0)
            return;
        if (_dirty)
        {
            lock (_device.PresentationLock)
                _temporal?.PausePresentation();
            _waitForRecreation();
            DestroySwapchainObjects();
            CreateOrRecreate(_requestedExtent);
            _dirty = false;
        }
    }

    private void CreateOrRecreate(Size2D requestedExtent)
    {
        SurfaceCapabilitiesKHR capabilities = GetCapabilities();
        Extent = SelectExtent(capabilities, requestedExtent);
        SurfaceFormatKHR[] formats = GetSurfaceFormats();
        SurfaceFormatKHR stockFormat = SelectFormat(formats);
        PresentModeKHR presentMode = SelectPresentMode();
        bool streamlineGeneration = _streamlineSurface && (presentMode is PresentModeKHR.ImmediateKhr or PresentModeKHR.MailboxKhr) &&
            (capabilities.SupportedUsageFlags & ImageUsageFlags.TransferSrcBit) != 0;
        SurfaceFormatKHR? temporalFormat = SelectTemporalFormat(formats, streamlineGeneration);

        uint imageCount = presentMode == PresentModeKHR.MailboxKhr
            ? capabilities.MinImageCount + 1
            : Math.Max(capabilities.MinImageCount, 2);
        if (capabilities.MaxImageCount > 0 && imageCount > capabilities.MaxImageCount)
            imageCount = capabilities.MaxImageCount;

        uint graphicsFamily = _device.Physical.GraphicsFamilyIndex;
        uint presentFamily = _device.Physical.PresentFamilyIndex;
        SharingMode sharingMode = graphicsFamily == presentFamily ? SharingMode.Exclusive : SharingMode.Concurrent;
        uint[] familyIndices = [graphicsFamily, presentFamily];
        fixed (uint* familyPointer = sharingMode == SharingMode.Concurrent ? familyIndices : null)
        {
            SwapchainCreateInfoKHR createInfo = new()
            {
                SType = StructureType.SwapchainCreateInfoKhr,
                Surface = _surface,
                MinImageCount = imageCount,
                ImageFormat = stockFormat.Format,
                ImageColorSpace = stockFormat.ColorSpace,
                ImageExtent = new Extent2D((uint)Extent.Width, (uint)Extent.Height),
                ImageArrayLayers = 1,
                ImageUsage = (capabilities.SupportedUsageFlags & ImageUsageFlags.TransferSrcBit) != 0
                    ? ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit
                    : ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit,
                ImageSharingMode = sharingMode,
                QueueFamilyIndexCount = sharingMode == SharingMode.Concurrent ? 2u : 0u,
                PQueueFamilyIndices = familyPointer,
                PreTransform = capabilities.CurrentTransform,
                CompositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr,
                PresentMode = presentMode,
                Clipped = true,
            };
            lock (_device.PresentationLock)
            lock (_device.QueueLock)
                _handle = CreateSwapchain(&createInfo, temporalFormat, streamlineGeneration);
            _supportedUsage = createInfo.ImageUsage;
            VulkanFormat = createInfo.ImageFormat;
            Format = VulkanHelpers.FromVulkanFormat(VulkanFormat);
        }

        try
        {
            _images = GetSwapchainImages();
            _imageViews = new ImageView[_images.Length];
            _renderTargets = new VulkanSwapchainImage[_images.Length];
            CreateImageViews();
        }
        catch
        {
            DestroySwapchainObjects();
            throw;
        }
        _temporal?.SetVSync(presentMode is PresentModeKHR.FifoKhr or PresentModeKHR.FifoRelaxedKhr);
        Generation++;
        _log.Debug($"Vulkan swapchain created: {Extent.Width}x{Extent.Height}, {_imageViews.Length} images, format {VulkanFormat}, vsync {VSync}, present {presentMode}");
    }

    private SwapchainKHR CreateSwapchain(SwapchainCreateInfoKHR* createInfo, SurfaceFormatKHR? temporalFormat, bool streamlineGeneration)
    {
        if (_stockOnly || (_streamlineSurface && (!streamlineGeneration || temporalFormat is null)))
            return CreateStockSwapchain(createInfo);

        SwapchainCreateInfoKHR hookedInfo = *createInfo;
        if (temporalFormat is { } compatible)
        {
            hookedInfo.ImageFormat = compatible.Format;
            hookedInfo.ImageColorSpace = compatible.ColorSpace;
        }
        if (_startupFsr && temporalFormat is not null && _temporal is not null)
        {
            ulong wrapped = 0;
            _nativeAttached = true;
            if (_temporal.SetVulkanSwapchain(&hookedInfo, ref wrapped) && wrapped != 0)
            {
                *createInfo = hookedInfo;
                _ffxWrapped = true;
                _hooks = SwapchainHooks.Load(_temporal);
                return new SwapchainKHR(wrapped);
            }
        }

        nuint create = _temporal?.GetVulkanFunction(TemporalFunction.CreateSwapchain) ?? 0;
        SwapchainHooks hooks = SwapchainHooks.Load(_temporal);
        if (create == 0 || hooks.Destroy == 0 || (streamlineGeneration &&
            (hooks.Images == 0 || hooks.Acquire == 0 || hooks.Present == 0 ||
                _temporal!.GetVulkanFunction(TemporalFunction.DeviceWaitIdle) == 0)))
        {
            if (streamlineGeneration)
            {
                const string reason = "The Streamline Vulkan swapchain hooks are incomplete.";
                _temporal?.DisableFeature(TemporalFeature.DlssFrameGeneration, reason);
                _stockOnly = true;
                _log.Warning($"{reason} Falling back to VK_KHR_swapchain.");
            }
            return CreateStockSwapchain(createInfo);
        }
        _hooks = hooks;
        SwapchainKHR swapchain = default;
        Result result = ((delegate* unmanaged[Stdcall]<Device, SwapchainCreateInfoKHR*, AllocationCallbacks*, SwapchainKHR*, Result>)create)(
            _device.Handle, &hookedInfo, null, &swapchain);
        if (result == Result.Success && swapchain.Handle != 0)
        {
            ulong handle = swapchain.Handle;
            bool attached = _temporal!.SetVulkanSwapchain(&hookedInfo, ref handle);
            _nativeAttached = true;
            if (!streamlineGeneration || attached)
            {
                *createInfo = hookedInfo;
                _streamlineWrapped = streamlineGeneration;
                return handle != 0 ? new SwapchainKHR(handle) : swapchain;
            }
        }

        _temporal?.ReleaseSwapchain();
        if (swapchain.Handle != 0)
            DestroySwapchain(swapchain);
        _nativeAttached = false;
        _hooks = default;
        _stockOnly = true;
        _log.Warning($"Vulkan temporal swapchain creation or attachment failed ({result}, format {hookedInfo.ImageFormat}, usage {hookedInfo.ImageUsage}); falling back to VK_KHR_swapchain.");
        _temporal?.DisableFeature(TemporalFeature.DlssFrameGeneration, "Could not create the Vulkan frame generation swapchain.");
        return CreateStockSwapchain(createInfo);
    }

    private SwapchainKHR CreateStockSwapchain(SwapchainCreateInfoKHR* createInfo)
    {
        VulkanHelpers.Throw(_device.SwapchainExtension.CreateSwapchain(_device.Handle, createInfo, null, out SwapchainKHR swapchain),
            "vkCreateSwapchainKHR");
        return swapchain;
    }

    private SurfaceCapabilitiesKHR GetCapabilities()
    {
        VulkanHelpers.Throw(
            _khrSurface.GetPhysicalDeviceSurfaceCapabilities(_device.Physical.Handle, _surface, out SurfaceCapabilitiesKHR capabilities),
            "vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        return capabilities;
    }

    private Size2D SelectExtent(SurfaceCapabilitiesKHR capabilities, Size2D requested)
    {
        if (capabilities.CurrentExtent.Width != uint.MaxValue && capabilities.CurrentExtent.Height != uint.MaxValue)
            return new Size2D((int)capabilities.CurrentExtent.Width, (int)capabilities.CurrentExtent.Height);
        int width = Math.Clamp(requested.Width, (int)capabilities.MinImageExtent.Width, (int)capabilities.MaxImageExtent.Width);
        int height = Math.Clamp(requested.Height, (int)capabilities.MinImageExtent.Height, (int)capabilities.MaxImageExtent.Height);
        return new Size2D(width, height);
    }

    private SurfaceFormatKHR[] GetSurfaceFormats()
    {
        uint count = 0;
        VulkanHelpers.Throw(
            _khrSurface.GetPhysicalDeviceSurfaceFormats(_device.Physical.Handle, _surface, &count, null),
            "vkGetPhysicalDeviceSurfaceFormatsKHR");
        SurfaceFormatKHR[] formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* pointer = formats)
            VulkanHelpers.Throw(
                _khrSurface.GetPhysicalDeviceSurfaceFormats(_device.Physical.Handle, _surface, &count, pointer),
                "vkGetPhysicalDeviceSurfaceFormatsKHR");
        return formats;
    }

    private static SurfaceFormatKHR SelectFormat(SurfaceFormatKHR[] formats)
    {
        foreach (SurfaceFormatKHR format in formats)
        {
            if (format.Format == VkFormat.B8G8R8A8Srgb && format.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                return format;
        }
        foreach (SurfaceFormatKHR format in formats)
        {
            if (format.Format == VkFormat.R8G8B8A8Srgb && format.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                return format;
        }
        return formats[0];
    }

    private SurfaceFormatKHR? SelectTemporalFormat(SurfaceFormatKHR[] formats, bool streamlineGeneration)
    {
        bool ffx = _startupFsr && _temporal?.GetSupport(TemporalFeature.FsrFrameGeneration, FrameGenerationMode.Fsr).Supported == true;
        if (!ffx && !streamlineGeneration)
            return null;

        foreach (SurfaceFormatKHR format in formats)
        {
            if (format.Format != VkFormat.B8G8R8A8Unorm || format.ColorSpace != ColorSpaceKHR.SpaceSrgbNonlinearKhr)
                continue;
            if (streamlineGeneration)
                return format;
            const ImageUsageFlags usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit |
                ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.ColorAttachmentBit;
            if (_vk.GetPhysicalDeviceImageFormatProperties(_device.Physical.Handle, format.Format, ImageType.Type2D,
                ImageTiling.Optimal, usage, 0, out ImageFormatProperties properties) == Result.Success &&
                properties.MaxExtent.Width >= (uint)Extent.Width && properties.MaxExtent.Height >= (uint)Extent.Height)
                return format;
        }
        if (ffx)
            _temporal!.DisableFeature(TemporalFeature.FsrFrameGeneration, "No storage-capable BGRA Vulkan surface format is available for FSR frame generation.");
        return null;
    }

    private PresentModeKHR SelectPresentMode()
    {
        uint count = 0;
        VulkanHelpers.Throw(
            _khrSurface.GetPhysicalDeviceSurfacePresentModes(_device.Physical.Handle, _surface, &count, null),
            "vkGetPhysicalDeviceSurfacePresentModesKHR");
        PresentModeKHR[] modes = new PresentModeKHR[count];
        fixed (PresentModeKHR* pointer = modes)
            VulkanHelpers.Throw(
                _khrSurface.GetPhysicalDeviceSurfacePresentModes(_device.Physical.Handle, _surface, &count, pointer),
                "vkGetPhysicalDeviceSurfacePresentModesKHR");

        if (!VSync)
        {
            foreach (PresentModeKHR mode in modes)
            {
                if (mode == PresentModeKHR.ImmediateKhr)
                    return mode;
            }
            foreach (PresentModeKHR mode in modes)
            {
                if (mode == PresentModeKHR.MailboxKhr)
                    return mode;
            }
        }
        return PresentModeKHR.FifoKhr;
    }

    private Image[] GetSwapchainImages()
    {
        uint count = 0;
        VulkanHelpers.Throw(GetImages(&count, null), "vkGetSwapchainImagesKHR");
        Image[] images = new Image[count];
        fixed (Image* pointer = images)
            VulkanHelpers.Throw(GetImages(&count, pointer), "vkGetSwapchainImagesKHR");
        return images;
    }

    private Result GetImages(uint* count, Image* images) => _hooks.Images != 0
        ? ((delegate* unmanaged[Stdcall]<Device, SwapchainKHR, uint*, Image*, Result>)_hooks.Images)(_device.Handle, _handle, count, images)
        : _device.SwapchainExtension.GetSwapchainImages(_device.Handle, _handle, count, images);

    private void CreateImageViews()
    {
        for (int i = 0; i < _images.Length; i++)
        {
            ImageViewCreateInfo createInfo = new()
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = _images[i],
                ViewType = ImageViewType.Type2D,
                Format = VulkanFormat,
                SubresourceRange = new ImageSubresourceRange
                {
                    AspectMask = ImageAspectFlags.ColorBit,
                    BaseMipLevel = 0,
                    LevelCount = 1,
                    BaseArrayLayer = 0,
                    LayerCount = 1,
                },
            };
            VulkanHelpers.Throw(
                _vk.CreateImageView(_device.Handle, &createInfo, null, out ImageView view),
                "vkCreateImageView");
            _imageViews[i] = view;
            _renderTargets[i] = new VulkanSwapchainImage(_vk, _device, _images[i], view, Format,
                (uint)Extent.Width, (uint)Extent.Height);
        }
    }

    public AcquireResult AcquireImage(VkSemaphore signalSemaphore, ulong timeout)
    {
        EnsureValid();
        uint imageIndex = 0;
        Result result;
        lock (_device.PresentationLock)
            result = AcquireNextImage(signalSemaphore, timeout, &imageIndex);
        if (result is Result.NotReady or Result.Timeout)
            return AcquireResult.NotReadyValue;
        if (result == Result.ErrorOutOfDateKhr)
        {
            _dirty = true;
            return AcquireResult.OutOfDateValue;
        }
        if (result == Result.SuboptimalKhr)
            _dirty = true;
        else
            VulkanHelpers.Throw(result, "vkAcquireNextImageKHR");
        return AcquireResult.Acquired(imageIndex);
    }

    private Result AcquireNextImage(VkSemaphore signalSemaphore, ulong timeout, uint* imageIndex)
    {
        if (_hooks.Acquire != 0)
        {
            return ((delegate* unmanaged[Stdcall]<Device, SwapchainKHR, ulong, VkSemaphore, Fence, uint*, Result>)_hooks.Acquire)(
                _device.Handle, _handle, timeout, signalSemaphore, default, imageIndex);
        }
        if (_hooks.Acquire2 != 0)
        {
            AcquireNextImageInfoKHR acquire = new()
            {
                SType = StructureType.AcquireNextImageInfoKhr,
                Swapchain = _handle,
                Timeout = timeout,
                Semaphore = signalSemaphore,
                DeviceMask = 1,
            };
            return ((delegate* unmanaged[Stdcall]<Device, AcquireNextImageInfoKHR*, uint*, Result>)_hooks.Acquire2)(
                _device.Handle, &acquire, imageIndex);
        }
        return _device.SwapchainExtension.AcquireNextImage(_device.Handle, _handle, timeout, signalSemaphore, default, imageIndex);
    }

    public Result Present(Queue queue, VkSemaphore waitSemaphore, uint imageIndex)
    {
        VkSemaphore wait = waitSemaphore;
        SwapchainKHR swapchain = _handle;
        uint imageIndexValue = imageIndex;
        Result swapchainResult = Result.Success;
        PresentInfoKHR presentInfo = new()
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &wait,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndexValue,
            PResults = &swapchainResult,
        };
        Result result = _hooks.Present != 0
            ? ((delegate* unmanaged[Stdcall]<Queue, PresentInfoKHR*, Result>)_hooks.Present)(
                _ffxWrapped ? _device.GraphicsQueue : queue, &presentInfo)
            : _device.SwapchainExtension.QueuePresent(queue, &presentInfo);
        if (result == Result.Success)
            result = swapchainResult;
        if (result == Result.ErrorOutOfDateKhr)
        {
            _dirty = true;
            return result;
        }
        if (result == Result.SuboptimalKhr)
        {
            _dirty = true;
            return Result.Success;
        }
        if (result == Result.ErrorValidationFailed && (_streamlineWrapped || _ffxWrapped))
        {
            TemporalFeature feature = _streamlineWrapped ? TemporalFeature.DlssFrameGeneration : TemporalFeature.FsrFrameGeneration;
            string reason = $"The Vulkan {(_streamlineWrapped ? "Streamline" : "FidelityFX")} presenter returned {result}.";
            _temporal?.DisableFeature(feature, reason);
            _stockOnly = _dirty = true;
            _log.Warning($"{reason} Falling back to VK_KHR_swapchain.");
            return result;
        }
        VulkanHelpers.Throw(result, "vkQueuePresentKHR");
        return result;
    }

    public ImageView GetImageView(uint imageIndex) => _imageViews[imageIndex];

    public Image GetImage(uint imageIndex) => _images[imageIndex];

    public byte[]? ReadPixels(uint imageIndex, VulkanReadback readback)
    {
        if ((_supportedUsage & ImageUsageFlags.TransferSrcBit) == 0 || imageIndex >= (uint)_images.Length)
            return null;
        _temporal?.Drain();
        VulkanSwapchainImage target = _renderTargets[imageIndex];
        return readback.ReadTexturePixels(target, VulkanHelpers.ToVulkanLayout(PresentLayout));
    }

    public byte[]? ReadAllPixels(VulkanReadback readback)
    {
        if ((_supportedUsage & ImageUsageFlags.TransferSrcBit) == 0)
            return null;
        _temporal?.Drain();
        List<byte> combined = [];
        for (uint i = 0; i < (uint)_images.Length; i++)
        {
            byte[] pixels = readback.ReadTexturePixels(_renderTargets[i], VulkanHelpers.ToVulkanLayout(PresentLayout));
            combined.AddRange(pixels);
        }
        return [.. combined];
    }

    public uint SwapchainImageCount => (uint)_images.Length;

    private ImageUsageFlags _supportedUsage;

    private void DestroySwapchainObjects()
    {
        for (int i = 0; i < _renderTargets.Length; i++)
        {
            if (_renderTargets[i] is { } renderTarget)
                renderTarget.Dispose();
            else if (_imageViews[i].Handle != 0)
                _vk.DestroyImageView(_device.Handle, _imageViews[i], null);
        }
        _renderTargets = [];
        _imageViews = [];
        _images = [];
        lock (_device.PresentationLock)
        lock (_device.QueueLock)
        {
            if (_nativeAttached)
                _temporal?.ReleaseSwapchain();
            if (_handle.Handle != 0)
                DestroySwapchain(_handle);
        }
        _handle = default;
        _hooks = default;
        _ffxWrapped = false;
        _streamlineWrapped = false;
        _nativeAttached = false;
    }

    private void DestroySwapchain(SwapchainKHR swapchain)
    {
        if (_hooks.Destroy != 0)
            ((delegate* unmanaged[Stdcall]<Device, SwapchainKHR, AllocationCallbacks*, void>)_hooks.Destroy)(_device.Handle, swapchain, null);
        else
            _device.SwapchainExtension.DestroySwapchain(_device.Handle, swapchain, null);
    }

    public void Dispose() => DestroySwapchainObjects();

    private readonly record struct SwapchainHooks(nuint Destroy, nuint Images, nuint Acquire, nuint Present, nuint Acquire2)
    {
        public static SwapchainHooks Load(TemporalNativeSession? session) => session is null ? default : new(
            session.GetVulkanFunction(TemporalFunction.DestroySwapchain),
            session.GetVulkanFunction(TemporalFunction.GetSwapchainImages),
            session.GetVulkanFunction(TemporalFunction.AcquireNextImage),
            session.GetVulkanFunction(TemporalFunction.QueuePresent),
            session.GetVulkanFunction(TemporalFunction.AcquireNextImage2));
    }

    public readonly struct AcquireResult
    {
        public bool OutOfDate { get; private init; }

        public bool NotReady { get; private init; }

        public static AcquireResult NotReadyValue => new() { NotReady = true };

        public uint ImageIndex { get; private init; }

        public static AcquireResult OutOfDateValue => new() { OutOfDate = true };

        public static AcquireResult Acquired(uint imageIndex) => new() { ImageIndex = imageIndex };
    }
}
