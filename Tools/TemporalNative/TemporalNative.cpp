#include "TemporalNative.h"

using namespace temporal;

#if !defined(ENGINE_WITH_STREAMLINE)
std::unique_ptr<Provider> temporal::CreateStreamline(const std::filesystem::path&, uint32_t, int32_t) { return {}; }
#endif

#if !defined(ENGINE_WITH_FIDELITYFX)
std::unique_ptr<Provider> temporal::CreateFidelityFx(const std::filesystem::path&, uint32_t, int32_t) { return {}; }
#endif

namespace
{
    constexpr EtSupport NoStreamline{ 0, "The NVIDIA Streamline runtime is unavailable.", nullptr };
    constexpr EtSupport NoFidelityFx{ 0, "The AMD FidelityFX runtime is unavailable.", nullptr };
    constexpr EtSupport NoPresenter{ 0, "The SDK could not attach to the game swapchain.", nullptr };

    bool IsAmd(int32_t feature)
    {
        return feature == FsrSr || feature == FsrFg;
    }

    bool IsGeneration(int32_t feature)
    {
        return feature == DlssFg || feature == FsrFg;
    }

    bool IsDlssMode(int32_t mode)
    {
        return mode == Dlss2X || (mode >= Dlss3X && mode <= Dlss6X);
    }

    template<class Factory>
    std::unique_ptr<Provider> Load(Factory create, const std::filesystem::path& path, uint32_t backend, int32_t mode) noexcept
    {
        try { return create(path, backend, mode); }
        catch (...) { return {}; }
    }

    struct Session
    {
        std::unique_ptr<Provider> streamline;
        std::unique_ptr<Provider> fidelityFx;
        int32_t startupMode;
        int32_t activeMode = Off;
        bool presenterReady = false;
        bool presenterAttempted = false;
        bool vsync = false;

        Session(const std::filesystem::path& path, uint32_t backend, int32_t mode)
            : streamline(Load(CreateStreamline, path / L"streamline", backend, mode)),
              fidelityFx(Load(CreateFidelityFx, path / L"fidelityfx", backend, mode)), startupMode(mode) {}

        Provider* For(int32_t feature) const
        {
            return IsAmd(feature) ? fidelityFx.get() : streamline.get();
        }

        Provider* Presenter() const
        {
            return startupMode == Fsr2X ? fidelityFx.get() : IsDlssMode(startupMode) ? streamline.get() : nullptr;
        }

        Provider* SwapchainHooks() const
        {
            return startupMode == Fsr2X && fidelityFx ? fidelityFx.get() : streamline.get();
        }

        EtSupport Support(int32_t feature, int32_t mode, bool synchronized) const
        {
            if (feature < DlssSr || feature > DlssRr)
                return { 0, "Unknown temporal feature.", nullptr };
            auto provider = For(feature);
            if (!provider)
                return IsAmd(feature) ? NoFidelityFx : NoStreamline;
            auto support = provider->Support(feature, mode, synchronized);
            if (support.supported && IsGeneration(feature) && provider == Presenter() && presenterAttempted && !presenterReady)
                return NoPresenter;
            return support;
        }

        void SetMode(int32_t mode, bool synchronized)
        {
            vsync = synchronized;
            auto provider = Presenter();
            if (!provider)
                return;
            auto feature = mode == Fsr2X ? FsrFg : DlssFg;
            if (mode == Off || provider != For(feature) || !presenterReady || !Support(feature, mode, vsync).supported)
                mode = Off;
            provider->SetMode(mode, vsync);
            activeMode = mode;
        }
    };

    template<class T, class Action>
    T Use(void* handle, T fallback, Action action) noexcept
    {
        if (!handle)
            return fallback;
        try { return action(*static_cast<Session*>(handle)); }
        catch (...) { return fallback; }
    }

    template<class Action>
    void Use(void* handle, Action action) noexcept
    {
        if (!handle)
            return;
        try { action(*static_cast<Session*>(handle)); }
        catch (...) {}
    }
}

#define ET_EXPORT extern "C" __declspec(dllexport)

ET_EXPORT uint32_t et_abi_version() noexcept
{
    return 1;
}

ET_EXPORT void* et_create(const wchar_t* root, uint32_t backend, int32_t mode) noexcept
{
    if (!root || (backend != Dx12 && backend != Vulkan))
        return nullptr;
    try { return new Session(root, backend, mode); }
    catch (...) { return nullptr; }
}

ET_EXPORT void et_destroy(void* handle) noexcept
{
    delete static_cast<Session*>(handle);
}

ET_EXPORT uintptr_t et_dx_device_interface(void* handle, uintptr_t device) noexcept
{
    return Use(handle, device, [&](Session& session) {
        auto provider = session.Presenter();
        return provider ? provider->DxDeviceInterface(device) : device;
    });
}

ET_EXPORT uintptr_t et_dx_queue_interface(void* handle, uintptr_t queue) noexcept
{
    return Use(handle, queue, [&](Session& session) {
        return session.streamline ? session.streamline->DxQueueInterface(queue) : queue;
    });
}

ET_EXPORT void et_dx_device(void* handle, uintptr_t device, uintptr_t queue, uint64_t luid) noexcept
{
    Use(handle, [&](Session& session) {
        if (session.streamline) session.streamline->DxDevice(device, queue, luid);
    });
    Use(handle, [&](Session& session) {
        if (session.fidelityFx) session.fidelityFx->DxDevice(device, queue, luid);
    });
}

ET_EXPORT uintptr_t et_dx_factory(void* handle, uintptr_t factory) noexcept
{
    return Use(handle, factory, [&](Session& session) {
        auto provider = session.SwapchainHooks();
        return provider ? provider->DxFactory(factory) : factory;
    });
}

ET_EXPORT int32_t et_dx_swapchain(void* handle, uintptr_t factory, uintptr_t hwnd, uintptr_t* swapchain) noexcept
{
    if (!swapchain)
        return 0;
    return Use(handle, 0, [&](Session& session) {
        auto provider = session.SwapchainHooks();
        session.presenterAttempted = provider && provider == session.Presenter();
        session.presenterReady = provider && provider->DxSwapchain(factory, hwnd, *swapchain);
        return session.presenterReady ? 1 : 0;
    });
}

ET_EXPORT const char* et_vk_requirement(void* handle, int32_t feature, int32_t group, int32_t index) noexcept
{
    return Use(handle, static_cast<const char*>(nullptr), [&](Session& session) {
        auto provider = session.For(feature);
        return provider ? provider->VkRequirement(feature, group, index) : nullptr;
    });
}

ET_EXPORT void et_vk_queues(void* handle, int32_t feature, EtQueueRequirements* output) noexcept
{
    if (output)
        *output = Use(handle, EtQueueRequirements{}, [&](Session& session) {
            auto provider = session.For(feature);
            return provider ? provider->VkQueues(feature) : EtQueueRequirements{};
        });
}

ET_EXPORT void et_disable_feature(void* handle, int32_t feature) noexcept
{
    Use(handle, [&](Session& session) {
        if (auto provider = session.For(feature)) provider->DisableFeature(feature);
    });
}

ET_EXPORT void et_vk_device(void* handle, const EtVulkanDevice* device) noexcept
{
    if (!device)
        return;
    Use(handle, [&](Session& session) {
        if (session.streamline) session.streamline->VkDevice(*device);
    });
    Use(handle, [&](Session& session) {
        if (session.fidelityFx) session.fidelityFx->VkDevice(*device);
    });
}

ET_EXPORT uintptr_t et_vk_function(void* handle, int32_t slot) noexcept
{
    return Use(handle, uintptr_t{ 0 }, [&](Session& session) {
        auto provider = session.SwapchainHooks();
        return provider ? provider->VkFunction(slot) : uintptr_t{ 0 };
    });
}

ET_EXPORT int32_t et_vk_swapchain(void* handle, const void* createInfo, uint64_t* swapchain) noexcept
{
    if (!createInfo || !swapchain)
        return 0;
    return Use(handle, 0, [&](Session& session) {
        auto provider = session.SwapchainHooks();
        session.presenterAttempted = provider && provider == session.Presenter();
        session.presenterReady = provider && provider->VkSwapchain(createInfo, *swapchain);
        return session.presenterReady ? 1 : 0;
    });
}

ET_EXPORT void et_release_swapchain(void* handle) noexcept
{
    Use(handle, [](Session& session) {
        if (auto provider = session.SwapchainHooks())
        {
            session.SetMode(Off, session.vsync);
            provider->Drain();
            provider->ReleaseSwapchain();
        }
        session.presenterReady = false;
        session.presenterAttempted = false;
    });
}

ET_EXPORT void et_support(void* handle, int32_t feature, int32_t mode, int32_t vsync, EtSupport* support) noexcept
{
    if (support)
        *support = Use(handle, IsAmd(feature) ? NoFidelityFx : NoStreamline, [&](Session& session) {
            return session.Support(feature, mode, vsync != 0);
        });
}

ET_EXPORT int32_t et_size(void* handle, int32_t feature, int32_t quality, uint32_t outputWidth,
    uint32_t outputHeight, uint32_t* renderWidth, uint32_t* renderHeight) noexcept
{
    if (!renderWidth || !renderHeight || outputWidth == 0 || outputHeight == 0)
        return 0;
    return Use(handle, 0, [&](Session& session) {
        auto provider = session.For(feature);
        return provider && provider->Size(feature, quality, outputWidth, outputHeight, *renderWidth, *renderHeight) ? 1 : 0;
    });
}

ET_EXPORT int32_t et_evaluate(void* handle, uintptr_t command, const EtFrame* frame) noexcept
{
    if (!command || !frame)
        return 0;
    return Use(handle, 0, [&](Session& session) {
        auto provider = session.For(frame->feature);
        return provider && provider->Evaluate(command, *frame) ? 1 : 0;
    });
}

ET_EXPORT int32_t et_prepare(void* handle, uintptr_t command, const EtPresentation* frame) noexcept
{
    if (!command || !frame)
        return 0;
    return Use(handle, 0, [&](Session& session) {
        auto provider = session.Presenter();
        return provider && session.presenterReady && frame->mode == session.activeMode
            && frame->mode != Off && provider->Prepare(command, *frame) ? 1 : 0;
    });
}

ET_EXPORT void et_mode(void* handle, int32_t mode, int32_t vsync) noexcept
{
    Use(handle, [&](Session& session) { session.SetMode(mode, vsync != 0); });
}

ET_EXPORT void et_invalidate(void* handle, uint32_t viewId) noexcept
{
    Use(handle, [&](Session& session) {
        if (session.streamline) session.streamline->Invalidate(viewId);
    });
    Use(handle, [&](Session& session) {
        if (session.fidelityFx) session.fidelityFx->Invalidate(viewId);
    });
}

ET_EXPORT void et_drain(void* handle) noexcept
{
    Use(handle, [](Session& session) {
        if (auto provider = session.Presenter()) provider->Drain();
    });
}

ET_EXPORT void et_marker(void* handle, int32_t marker, uint64_t frameId) noexcept
{
    Use(handle, [&](Session& session) {
        if (session.presenterReady && IsDlssMode(session.startupMode))
            session.streamline->Marker(marker, frameId);
    });
}

ET_EXPORT int32_t et_presented(void* handle) noexcept
{
    return Use(handle, 1, [](Session& session) {
        auto provider = session.Presenter();
        return provider && session.presenterReady ? provider->Presented() : 1;
    });
}
