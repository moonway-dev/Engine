#include "TemporalNative.h"

#if defined(ENGINE_WITH_STREAMLINE)

#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <DirectXMath.h>
#include <vulkan/vulkan.h>
#include <sl.h>
#include <sl_dlss.h>
#include <sl_dlss_d.h>
#include <sl_dlss_g.h>
#include <sl_helpers_vk.h>
#include <sl_pcl.h>
#include <sl_reflex.h>
#include <sl_security.h>

#include <algorithm>
#include <array>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <mutex>
#include <optional>
#include <string>
#include <unordered_map>
#include <vector>

namespace temporal
{
    namespace
    {
        using Microsoft::WRL::ComPtr;
        constexpr char Implementation[] = "NVIDIA Streamline 2.14.16";
        const sl::ViewportHandle PresentationViewport{0u};
        constexpr auto Ok = sl::Result::eOk;
        constexpr uint32_t MissingQueue = UINT32_MAX;
        std::atomic_flag EngineStreamlineActive = ATOMIC_FLAG_INIT;
        std::atomic_bool TraceStreamline{false};

        void LogMessage(sl::LogType type, const char* message)
        {
            if (!message)
                return;
            if (type != sl::LogType::eInfo)
                OutputDebugStringA(message);
            if (TraceStreamline.load(std::memory_order_relaxed))
                std::fprintf(stderr, "[Streamline] %s\n", message);
        }

        bool Check(sl::Result result, const char* action)
        {
            if (result == Ok)
                return true;
            char message[192];
            std::snprintf(message, sizeof(message), "%s returned %d", action, static_cast<int>(result));
            LogMessage(sl::LogType::eError, message);
            return false;
        }

        const char* Failure(sl::Result result)
        {
            switch (result)
            {
            case sl::Result::eErrorDriverOutOfDate: return "The NVIDIA display driver needs an update.";
            case sl::Result::eErrorOSOutOfDate: return "The installed Windows version does not meet the Streamline feature requirements.";
            case sl::Result::eErrorOSDisabledHWS: return "Hardware-accelerated GPU scheduling must be enabled for DLSS Frame Generation.";
            case sl::Result::eErrorNoSupportedAdapterFound:
            case sl::Result::eErrorAdapterNotSupported: return "The selected graphics adapter does not support this DLSS feature.";
            case sl::Result::eErrorFeatureNotSupported: return "Streamline reports this feature is unsupported on the current system.";
            case sl::Result::eErrorMissingOrInvalidAPI: return "The Streamline feature is unavailable on this graphics API.";
            case sl::Result::eErrorFeatureMissing:
            case sl::Result::eErrorFeatureFailedToLoad:
            case sl::Result::eErrorFeatureMissingDependency: return "The Streamline feature or its runtime dependencies could not be loaded.";
            default: return "Streamline could not validate the feature on this device.";
            }
        }

        uint32_t GeneratedFrames(int32_t mode)
        {
            switch (mode)
            {
            case Dlss2X: return 1;
            case Dlss3X: return 2;
            case Dlss4X: return 3;
            case Dlss5X: return 4;
            case Dlss6X: return 5;
            default: return 0;
            }
        }

        sl::DLSSMode DlssQuality(int32_t quality)
        {
            switch (quality)
            {
            case QualityMode: return sl::DLSSMode::eMaxQuality;
            case Balanced: return sl::DLSSMode::eBalanced;
            case Performance: return sl::DLSSMode::eMaxPerformance;
            case UltraPerformance: return sl::DLSSMode::eUltraPerformance;
            case NativeAA: return sl::DLSSMode::eDLAA;
            default: return sl::DLSSMode::eOff;
            }
        }

        struct Api
        {
            PFun_slInit* init{};
            PFun_slShutdown* shutdown{};
            PFun_slIsFeatureSupported* isSupported{};
            PFun_slGetFeatureRequirements* requirements{};
            PFun_slIsFeatureLoaded* isLoaded{};
            PFun_slSetFeatureLoaded* enable{};
            PFun_slGetFeatureFunction* featureFunction{};
            PFun_slGetNewFrameToken* frameToken{};
            PFun_slSetConstants* constants{};
            PFun_slSetTagForFrame* tags{};
            PFun_slEvaluateFeature* evaluate{};
            PFun_slFreeResources* freeResources{};
            PFun_slSetD3DDevice* dxDevice{};
            PFun_slUpgradeInterface* dxUpgrade{};
            PFun_slGetNativeInterface* dxNative{};
            PFun_slSetVulkanInfo* vkDevice{};
            PFN_vkGetInstanceProcAddr vkGetInstanceProcAddr{};
            PFN_vkGetDeviceProcAddr vkGetDeviceProcAddr{};

            template<class T>
            static T Import(HMODULE module, const char* name)
            {
                return reinterpret_cast<T>(GetProcAddress(module, name));
            }

            bool Load(HMODULE module, uint32_t backend)
            {
#define ET_SL_LOAD(member, name) ((member = Import<decltype(member)>(module, #name)) != nullptr)
                return ET_SL_LOAD(init, slInit) && ET_SL_LOAD(shutdown, slShutdown) &&
                    ET_SL_LOAD(isSupported, slIsFeatureSupported) && ET_SL_LOAD(requirements, slGetFeatureRequirements) &&
                    ET_SL_LOAD(isLoaded, slIsFeatureLoaded) && ET_SL_LOAD(enable, slSetFeatureLoaded) &&
                    ET_SL_LOAD(featureFunction, slGetFeatureFunction) && ET_SL_LOAD(frameToken, slGetNewFrameToken) &&
                    ET_SL_LOAD(constants, slSetConstants) && ET_SL_LOAD(tags, slSetTagForFrame) &&
                    ET_SL_LOAD(evaluate, slEvaluateFeature) && ET_SL_LOAD(freeResources, slFreeResources) &&
                    (backend == Dx12 ? ET_SL_LOAD(dxDevice, slSetD3DDevice) && ET_SL_LOAD(dxUpgrade, slUpgradeInterface) &&
                        ET_SL_LOAD(dxNative, slGetNativeInterface) : ET_SL_LOAD(vkDevice, slSetVulkanInfo) &&
                        ET_SL_LOAD(vkGetDeviceProcAddr, vkGetDeviceProcAddr) && ET_SL_LOAD(vkGetInstanceProcAddr, vkGetInstanceProcAddr));
#undef ET_SL_LOAD
            }

            template<class T>
            T FeatureFunction(sl::Feature feature, const char* name) const
            {
                void* address = nullptr;
                if (!Check(featureFunction(feature, name, address), name))
                    return nullptr;
                return reinterpret_cast<T>(address);
            }
        };

        struct FeatureState
        {
            sl::Feature id;
            const char* unavailable = "The Streamline feature has not been checked on the selected device.";
            sl::FeatureRequirementFlags flags{};
            EtQueueRequirements queues{};
            std::array<std::vector<std::string>, 4> vkRequirements;
            bool disabled{};
        };

        struct TextureTags
        {
            std::array<sl::Resource, 8> resources{};
            std::array<sl::ResourceTag, 8> tags{};
            uint32_t count{};

            void Add(const EtTexture& texture, sl::BufferType type, sl::ResourceLifecycle lifecycle)
            {
                auto& resource = resources[count];
                resource.type = sl::ResourceType::eTex2d;
                resource.native = reinterpret_cast<void*>(texture.resource);
                resource.view = reinterpret_cast<void*>(texture.view);
                resource.state = texture.state;
                resource.width = texture.width;
                resource.height = texture.height;
                resource.nativeFormat = texture.format;
                resource.mipLevels = 1;
                resource.arrayLayers = 1;
                resource.flags = 0;
                resource.usage = texture.usage;
                const sl::Extent extent{0, 0, texture.width, texture.height};
                tags[count++] = sl::ResourceTag{texture.resource ? &resource : nullptr, type, lifecycle, &extent};
            }
        };

        sl::float4x4 SlMatrix(DirectX::FXMMATRIX matrix)
        {
            DirectX::XMFLOAT4X4 values;
            DirectX::XMStoreFloat4x4(&values, matrix);
            sl::float4x4 result{};
            for (size_t row = 0; row < 4; ++row)
                result[row] = {values.m[row][0], values.m[row][1], values.m[row][2], values.m[row][3]};
            return result;
        }

        DirectX::XMMATRIX RowVectorMatrix(const float* matrix)
        {
            const DirectX::XMFLOAT4X4 values(matrix);
            return DirectX::XMMatrixTranspose(DirectX::XMLoadFloat4x4(&values));
        }

        struct CameraConstants
        {
            sl::Constants common{};
            sl::float4x4 worldToCamera{};
            sl::float4x4 cameraToWorld{};
        };

        bool MakeConstants(const EtFrameParameters& frame, uint32_t backend, bool reset, CameraConstants& result)
        {
            using namespace DirectX;
            if (!frame.renderWidth || !frame.renderHeight || !frame.outputWidth || !frame.outputHeight ||
                !(std::isfinite(frame.jitterX) && std::isfinite(frame.jitterY) && std::isfinite(frame.nearPlane) &&
                  std::isfinite(frame.farPlane) && std::isfinite(frame.verticalFov)) ||
                frame.nearPlane <= 0 || frame.farPlane <= frame.nearPlane || frame.verticalFov <= 0 || frame.verticalFov >= XM_PI)
                return false;
            const float aspect = std::abs(frame.projection[5] / frame.projection[0]);
            if (!std::isfinite(aspect) || aspect <= 0)
                return false;

            const XMMATRIX viewConvention = XMMatrixScaling(1, 1, -1);
            const XMMATRIX clipConvention = XMMatrixScaling(1, backend == Vulkan ? -1.0f : 1.0f, 1);
            const XMMATRIX view = RowVectorMatrix(frame.view) * viewConvention;
            const XMMATRIX projection = viewConvention * RowVectorMatrix(frame.projection) * clipConvention;
            const XMMATRIX inverseView = XMMatrixInverse(nullptr, view);
            const XMMATRIX inverseProjection = XMMatrixInverse(nullptr, projection);
            XMMATRIX clipToPrevious = XMMatrixIdentity();
            if (!reset)
            {
                const XMMATRIX previousView = RowVectorMatrix(frame.previousView) * viewConvention;
                const XMMATRIX previousProjection = viewConvention * RowVectorMatrix(frame.previousProjection) * clipConvention;
                clipToPrevious = inverseProjection * (inverseView * previousView) * previousProjection;
            }
            const XMMATRIX previousToClip = XMMatrixInverse(nullptr, clipToPrevious);
            const auto invalid = [](FXMMATRIX matrix) { return XMMatrixIsNaN(matrix) || XMMatrixIsInfinite(matrix); };
            if (invalid(inverseView) || invalid(inverseProjection) || invalid(previousToClip) || invalid(clipToPrevious))
                return false;

            result.worldToCamera = SlMatrix(view);
            result.cameraToWorld = SlMatrix(inverseView);
            auto& constants = result.common;
            constants.cameraViewToClip = SlMatrix(projection);
            constants.clipToCameraView = SlMatrix(inverseProjection);
            constants.clipToPrevClip = SlMatrix(clipToPrevious);
            constants.prevClipToClip = SlMatrix(previousToClip);
            constants.cameraRight = {result.cameraToWorld[0].x, result.cameraToWorld[0].y, result.cameraToWorld[0].z};
            constants.cameraUp = {result.cameraToWorld[1].x, result.cameraToWorld[1].y, result.cameraToWorld[1].z};
            constants.cameraFwd = {result.cameraToWorld[2].x, result.cameraToWorld[2].y, result.cameraToWorld[2].z};
            constants.cameraPos = {result.cameraToWorld[3].x, result.cameraToWorld[3].y, result.cameraToWorld[3].z};
            constants.cameraNear = frame.nearPlane;
            constants.cameraFar = frame.farPlane;
            constants.cameraFOV = frame.verticalFov;
            constants.cameraAspectRatio = aspect;
            constants.cameraPinholeOffset = {0, 0};
            constants.jitterOffset = {frame.jitterX, frame.jitterY};
            constants.mvecScale = {1.0f / frame.renderWidth, 1.0f / frame.renderHeight};
            constants.depthInverted = sl::eFalse;
            constants.cameraMotionIncluded = sl::eTrue;
            constants.motionVectors3D = sl::eFalse;
            constants.motionVectorsJittered = sl::eFalse;
            constants.motionVectorsDilated = sl::eFalse;
            constants.reset = reset ? sl::eTrue : sl::eFalse;
            return true;
        }

        class StreamlineProvider final : public Provider
        {
        public:
            StreamlineProvider(uint32_t backend, int32_t startupMode)
                : backend_(backend), startupMode_(startupMode), wantsGeneration_(GeneratedFrames(startupMode) || startupMode == DlssDynamic) {}

            ~StreamlineProvider() override
            {
                if (initialized_)
                {
                    Suspend();
                    WaitIdle();
                    if (generationUsed_)
                        api_.freeResources(sl::kFeatureDLSS_G, PresentationViewport);
                    Check(api_.shutdown(), "slShutdown");
                }
                if (module_)
                    FreeLibrary(module_);
                if (ownsSession_)
                    EngineStreamlineActive.clear(std::memory_order_release);
            }

            bool Open(const std::filesystem::path& directory)
            {
                if (!directory.is_absolute() || EngineStreamlineActive.test_and_set(std::memory_order_acquire))
                    return false;
                ownsSession_ = true;
                const auto interposer = directory / L"sl.interposer.dll";
                if (!std::filesystem::is_regular_file(interposer) || !sl::security::verifyEmbeddedSignature(interposer.c_str()))
                    return false;
                module_ = LoadLibraryExW(interposer.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
                if (!module_ || !api_.Load(module_, backend_))
                    return false;
                const std::array<sl::Feature, 5> features{sl::kFeatureDLSS, sl::kFeatureDLSS_RR, sl::kFeatureDLSS_G, sl::kFeatureReflex, sl::kFeaturePCL};
                const bool requestGeneration = wantsGeneration_ || (backend_ == Dx12 && startupMode_ == Off);
                runtimePath_ = directory.native();
                pluginPath_ = runtimePath_.c_str();
                sl::Preferences preferences{};
                preferences.pathsToPlugins = &pluginPath_;
                preferences.numPathsToPlugins = 1;
                preferences.featuresToLoad = features.data();
                preferences.numFeaturesToLoad = requestGeneration ? static_cast<uint32_t>(features.size()) : 2u;
                preferences.flags = sl::PreferenceFlags::eDisableCLStateTracking | sl::PreferenceFlags::eUseManualHooking |
                    sl::PreferenceFlags::eUseFrameBasedResourceTagging | sl::PreferenceFlags::eUseDXGIFactoryProxy;
                wchar_t trace[2]{};
                const bool traceEnabled = GetEnvironmentVariableW(L"ENGINE_STREAMLINE_LOG", trace, 2) == 1 && trace[0] == L'1';
                TraceStreamline.store(traceEnabled, std::memory_order_relaxed);
                if (traceEnabled)
                    preferences.logLevel = sl::LogLevel::eVerbose;
                preferences.logMessageCallback = LogMessage;
                preferences.engine = sl::EngineType::eCustom;
                preferences.engineVersion = "1.0";
                preferences.projectId = "86904e09-edb0-4579-b734-75e83dbd6e3e";
                preferences.renderAPI = backend_ == Dx12 ? sl::RenderAPI::eD3D12 : sl::RenderAPI::eVulkan;
                initialized_ = Check(api_.init(preferences, sl::kSDKVersion), "slInit");
                if (!initialized_)
                    return false;
                ReadRequirements(sr_, sr_.id);
                ReadRequirements(rr_, rr_.id);
                if (requestGeneration)
                {
                    ReadRequirements(fg_, fg_.id);
                    if (backend_ == Vulkan && !fg_.unavailable)
                    {
                        ReadRequirements(fg_, sl::kFeatureReflex);
                        if (!fg_.unavailable)
                            ReadRequirements(fg_, sl::kFeaturePCL);
                    }
                }
                else
                    fg_.unavailable = "Start with DLSS Frame Generation selected to configure its presentation requirements.";
                return true;
            }

            uintptr_t DxDeviceInterface(uintptr_t device) override
            {
                std::scoped_lock lock(mutex_);
                if (backend_ != Dx12 || !device)
                    return device;
                RegisterDxDevice(reinterpret_cast<ID3D12Device*>(device));
                if (!wantsGeneration_ || fg_.unavailable)
                    return device;
                void* upgraded = reinterpret_cast<void*>(device);
                if (Check(api_.dxUpgrade(&upgraded), "slUpgradeInterface (D3D12 device)") && upgraded != reinterpret_cast<void*>(device))
                {
                    reinterpret_cast<IUnknown*>(device)->Release();
                    return reinterpret_cast<uintptr_t>(upgraded);
                }
                return device;
            }

            void DxDevice(uintptr_t device, uintptr_t queue, uint64_t) override
            {
                std::scoped_lock lock(mutex_);
                if (backend_ != Dx12 || !device)
                    return;
                if (!dxDevice_)
                    RegisterDxDevice(reinterpret_cast<ID3D12Device*>(device));
                if (deviceReady_ && queue)
                {
                    void* native = nullptr;
                    if (Check(api_.dxNative(reinterpret_cast<void*>(queue), &native), "slGetNativeInterface (D3D12 queue)") && native)
                    {
                        dxQueueHooked_ = native != reinterpret_cast<void*>(queue);
                        registeredQueue_ = queue;
                        dxQueue_.Attach(static_cast<ID3D12CommandQueue*>(native));
                    }
                }
            }

            uintptr_t DxQueueInterface(uintptr_t queue) override
            {
                std::scoped_lock lock(mutex_);
                return dxQueue_ && registeredQueue_ == queue ? reinterpret_cast<uintptr_t>(dxQueue_.Get()) : queue;
            }

            uintptr_t DxFactory(uintptr_t factory) override
            {
                std::scoped_lock lock(mutex_);
                hookedFactory_ = 0;
                if (backend_ != Dx12 || !factory || !wantsGeneration_ || !dxQueueHooked_ || fg_.unavailable)
                    return factory;
                void* upgraded = reinterpret_cast<void*>(factory);
                if (Check(api_.dxUpgrade(&upgraded), "slUpgradeInterface (DXGI factory)") && upgraded != reinterpret_cast<void*>(factory))
                {
                    reinterpret_cast<IUnknown*>(factory)->Release();
                    hookedFactory_ = reinterpret_cast<uintptr_t>(upgraded);
                    return hookedFactory_;
                }
                return factory;
            }

            bool DxSwapchain(uintptr_t factory, uintptr_t, uintptr_t& swapchain) override
            {
                std::scoped_lock lock(mutex_);
                if (backend_ != Dx12 || !deviceReady_ || !swapchain)
                    return false;
                auto* chain = reinterpret_cast<IDXGISwapChain1*>(swapchain);
                void* native = nullptr;
                if (!Check(api_.dxNative(chain, &native), "slGetNativeInterface (DXGI swapchain)") || !native)
                    return false;
                const bool createdThroughProxy = native != chain;
                static_cast<IUnknown*>(native)->Release();
                if (!createdThroughProxy)
                {
                    void* upgraded = chain;
                    if (!Check(api_.dxUpgrade(&upgraded), "slUpgradeInterface (DXGI swapchain)") || upgraded == chain)
                        return false;
                    chain->Release();
                    chain = static_cast<IDXGISwapChain1*>(upgraded);
                    swapchain = reinterpret_cast<uintptr_t>(chain);
                }
                DXGI_SWAP_CHAIN_DESC1 description{};
                if (SUCCEEDED(chain->GetDesc1(&description)))
                {
                    backBufferFormat_ = description.Format;
                    backBufferCount_ = description.BufferCount;
                }
                presenterReady_ = wantsGeneration_ && dxQueueHooked_ && factory && factory == hookedFactory_ && createdThroughProxy;
                if (presenterReady_)
                    RefreshGenerationCaps();
                return wantsGeneration_ ? presenterReady_ : true;
            }

            const char* VkRequirement(int32_t feature, int32_t group, int32_t index) override
            {
                std::scoped_lock lock(mutex_);
                const auto* state = StateFor(feature);
                if (backend_ != Vulkan || !state || state->unavailable || state->disabled || group < 0 || group >= 4 || index < 0)
                    return nullptr;
                const auto& list = state->vkRequirements[group];
                return static_cast<size_t>(index) < list.size() ? list[index].c_str() : nullptr;
            }

            EtQueueRequirements VkQueues(int32_t feature) override
            {
                std::scoped_lock lock(mutex_);
                const auto* state = StateFor(feature);
                return backend_ == Vulkan && state && !state->unavailable && !state->disabled ? state->queues : EtQueueRequirements{};
            }

            void DisableFeature(int32_t feature) override
            {
                std::scoped_lock lock(mutex_);
                if (auto* state = StateFor(feature); state && !state->disabled)
                {
                    if (feature == DlssFg)
                    {
                        Suspend();
                        presenterReady_ = false;
                    }
                    Disable(*state, "The device was created without the requirements for this Streamline feature.");
                }
            }

            void VkDevice(const EtVulkanDevice& device) override
            {
                std::scoped_lock lock(mutex_);
                if (backend_ != Vulkan || vkDevice_ || !device.device || !device.instance || !device.physical || !device.graphicsQueue)
                    return;
                if (wantsGeneration_ && !fg_.unavailable &&
                    ((fg_.queues.graphics && (device.streamlineGraphicsFamily == MissingQueue || device.streamlineGraphicsIndex == MissingQueue)) ||
                     (fg_.queues.compute && (device.streamlineComputeFamily == MissingQueue || device.streamlineComputeIndex == MissingQueue)) ||
                     device.graphicsQueue != device.presentQueue))
                    Disable(fg_, "The Vulkan device does not provide the presentation and exclusive queues required by DLSS Frame Generation.");

                sl::VulkanInfo info{};
                info.device = reinterpret_cast<::VkDevice>(device.device);
                info.instance = reinterpret_cast<VkInstance>(device.instance);
                info.physicalDevice = reinterpret_cast<VkPhysicalDevice>(device.physical);
                const bool dedicatedGraphics = device.streamlineGraphicsFamily != MissingQueue && device.streamlineGraphicsIndex != MissingQueue;
                const bool dedicatedCompute = device.streamlineComputeFamily != MissingQueue && device.streamlineComputeIndex != MissingQueue;
                info.graphicsQueueFamily = dedicatedGraphics ? device.streamlineGraphicsFamily : device.graphicsFamily;
                info.graphicsQueueIndex = dedicatedGraphics ? device.streamlineGraphicsIndex : device.graphicsIndex;
                info.computeQueueFamily = dedicatedCompute ? device.streamlineComputeFamily : device.computeQueue ? device.computeFamily : device.graphicsFamily;
                info.computeQueueIndex = dedicatedCompute ? device.streamlineComputeIndex : device.computeQueue ? device.computeIndex : device.graphicsIndex;
                info.useNativeOpticalFlowMode = wantsGeneration_ && !fg_.unavailable && device.opticalFlowQueue &&
                    device.opticalFlowIndex == 0 && device.opticalFlowFamily != MissingQueue && device.opticalFlowFamily != device.graphicsFamily &&
                    device.opticalFlowFamily != device.computeFamily && device.opticalFlowFamily != device.presentFamily &&
                    device.opticalFlowFamily != info.graphicsQueueFamily && device.opticalFlowFamily != info.computeQueueFamily;
                if (info.useNativeOpticalFlowMode)
                {
                    info.opticalFlowQueueFamily = device.opticalFlowFamily;
                    info.opticalFlowQueueIndex = device.opticalFlowIndex;
                }

                VkPhysicalDeviceIDProperties identity{VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES};
                VkPhysicalDeviceProperties2 properties{VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, &identity};
                vkGetPhysicalDeviceProperties2(info.physicalDevice, &properties);
                sl::AdapterInfo adapter{};
                adapter.vkPhysicalDevice = info.physicalDevice;
                if (identity.deviceLUIDValid)
                {
                    adapter.deviceLUID = identity.deviceLUID;
                    adapter.deviceLUIDSizeInBytes = VK_LUID_SIZE;
                }
                if (properties.properties.vendorID != 0x10de)
                {
                    for (auto* state : {&sr_, &rr_, &fg_})
                        Disable(*state, "The selected Vulkan device is not an NVIDIA graphics adapter.");
                }
                if (sr_.unavailable && rr_.unavailable && fg_.unavailable)
                    return;
                deviceReady_ = Check(api_.vkDevice(info), "slSetVulkanInfo");
                if (!deviceReady_)
                    return;
                vkDevice_ = info.device;
                InitializeFeatures(adapter);

                constexpr std::array<const char*, 7> names{"vkCreateSwapchainKHR", "vkDestroySwapchainKHR", "vkGetSwapchainImagesKHR",
                    "vkAcquireNextImageKHR", "vkQueuePresentKHR", nullptr, "vkDeviceWaitIdle"};
                for (size_t i = 0; i < names.size(); ++i)
                    if (names[i])
                        vkHooks_[i] = api_.vkGetDeviceProcAddr(vkDevice_, names[i]);
                if (wantsGeneration_ && !fg_.unavailable)
                {
                    vkHooks_[7] = api_.vkGetInstanceProcAddr(info.instance, "vkCreateWin32SurfaceKHR");
                    vkHooks_[8] = api_.vkGetInstanceProcAddr(info.instance, "vkDestroySurfaceKHR");
                }
            }

            uintptr_t VkFunction(int32_t slot) override
            {
                std::scoped_lock lock(mutex_);
                if (backend_ != Vulkan || slot < 0 || static_cast<size_t>(slot) >= vkHooks_.size())
                    return 0;
                return reinterpret_cast<uintptr_t>(vkHooks_[slot]);
            }

            bool VkSwapchain(const void* createInfo, uint64_t& swapchain) override
            {
                std::scoped_lock lock(mutex_);
                if (backend_ != Vulkan || !createInfo || !swapchain || !vkHooks_[0] || !vkHooks_[1] || !vkHooks_[2] ||
                    !vkHooks_[3] || !vkHooks_[4] || !vkHooks_[6])
                    return false;
                const auto& info = *static_cast<const VkSwapchainCreateInfoKHR*>(createInfo);
                if (info.sType != VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR)
                    return false;
                backBufferFormat_ = info.imageFormat;
                vkExtent_ = info.imageExtent;
                vkVsync_ = info.presentMode != VK_PRESENT_MODE_IMMEDIATE_KHR && info.presentMode != VK_PRESENT_MODE_MAILBOX_KHR;
                presenterReady_ = wantsGeneration_ && !fg_.unavailable && !fg_.disabled;
                if (presenterReady_)
                    RefreshGenerationCaps();
                return wantsGeneration_ ? presenterReady_ && !vkVsync_ : true;
            }

            void ReleaseSwapchain() override
            {
                std::scoped_lock lock(mutex_);
                Suspend();
                if (generationUsed_)
                {
                    WaitIdle();
                    Check(api_.freeResources(sl::kFeatureDLSS_G, PresentationViewport), "slFreeResources (DLSS-G)");
                    generationUsed_ = false;
                }
                presenterReady_ = false;
                hookedFactory_ = 0;
                backBufferCount_ = 0;
                backBufferFormat_ = 0;
                vkExtent_ = {};
                vkVsync_ = false;
                desiredMode_ = Off;
                generationError_ = nullptr;
            }

            EtSupport Support(int32_t feature, int32_t mode, bool vsync) override
            {
                std::scoped_lock lock(mutex_);
                const auto* state = StateFor(feature);
                if (!state)
                    return {0, "The requested feature is not provided by Streamline.", nullptr};
                if (state->unavailable)
                    return {0, state->unavailable, Implementation};
                if (!deviceReady_)
                    return {0, "No graphics device was registered with Streamline.", Implementation};
                if (feature == DlssFg)
                    if (const char* reason = GenerationUnavailable(mode, vsync))
                        return {0, reason, Implementation};
                return {1, "", Implementation};
            }

            bool Size(int32_t feature, int32_t quality, uint32_t outputWidth, uint32_t outputHeight,
                uint32_t& renderWidth, uint32_t& renderHeight) override
            {
                std::scoped_lock lock(mutex_);
                const auto mode = DlssQuality(quality);
                if (!outputWidth || !outputHeight || mode == sl::DLSSMode::eOff)
                    return false;
                if (feature == DlssSr && srSize_ && !sr_.unavailable)
                {
                    sl::DLSSOptimalSettings settings{};
                    if (Check(srSize_(ScaleOptions<sl::DLSSOptions>(mode, outputWidth, outputHeight), settings), "slDLSSGetOptimalSettings"))
                        return SetSize(settings, outputWidth, outputHeight, renderWidth, renderHeight);
                }
                else if (feature == DlssRr && rrSize_ && !rr_.unavailable)
                {
                    sl::DLSSDOptimalSettings settings{};
                    auto options = ScaleOptions<sl::DLSSDOptions>(mode, outputWidth, outputHeight);
                    options.normalRoughnessMode = sl::DLSSDNormalRoughnessMode::ePacked;
                    if (Check(rrSize_(options, settings), "slDLSSDGetOptimalSettings"))
                        return SetSize(settings, outputWidth, outputHeight, renderWidth, renderHeight);
                }
                return false;
            }

            bool Evaluate(uintptr_t command, const EtFrame& frame) override
            {
                std::scoped_lock lock(mutex_);
                const auto& p = frame.parameters;
                const bool rayReconstruction = frame.feature == DlssRr;
                const auto mode = DlssQuality(frame.quality);
                const auto* state = StateFor(frame.feature);
                if (!command || !deviceReady_ || !state || state->unavailable || (frame.feature != DlssSr && !rayReconstruction) ||
                    mode == sl::DLSSMode::eOff || p.viewId >= UINT32_MAX - 1 || !srOptions_ ||
                    !Texture(frame.color, p.renderWidth, p.renderHeight) || !Hdr(frame.color) ||
                    !Texture(frame.depth, p.renderWidth, p.renderHeight) || !Depth(frame.depth) ||
                    !Texture(frame.motion, p.renderWidth, p.renderHeight) || !Motion(frame.motion) ||
                    !Texture(frame.output, p.outputWidth, p.outputHeight) || !Hdr(frame.output) || frame.output.resource == frame.color.resource ||
                    (backend_ == Vulkan && !(frame.output.usage & VK_IMAGE_USAGE_STORAGE_BIT)))
                    return false;
                if (rayReconstruction && (!rrOptions_ || !Texture(frame.diffuseAlbedo, p.renderWidth, p.renderHeight) ||
                    !Texture(frame.specularAlbedo, p.renderWidth, p.renderHeight) ||
                    !Texture(frame.normalRoughness, p.renderWidth, p.renderHeight) || !Hdr(frame.normalRoughness) ||
                    !Texture(frame.specularHitDistance, p.renderWidth, p.renderHeight) ||
                    (!Format(frame.specularHitDistance, DXGI_FORMAT_R32_FLOAT, VK_FORMAT_R32_SFLOAT) &&
                     !Format(frame.specularHitDistance, DXGI_FORMAT_R16_FLOAT, VK_FORMAT_R16_SFLOAT))))
                    return false;

                auto* token = Token(p.frameId);
                if (!token)
                    return false;
                auto& view = views_[p.viewId];
                const sl::ViewportHandle viewport{p.viewId + 1};
                const bool reset = p.reset || view.reset || view.feature != frame.feature;
                CameraConstants constants{};
                if (!MakeConstants(p, backend_, reset, constants))
                    return false;
                auto options = ScaleOptions<sl::DLSSOptions>(mode, p.outputWidth, p.outputHeight);
                options.useAutoExposure = sl::eTrue;
                if (!Check(srOptions_(viewport, options), "slDLSSSetOptions"))
                    return false;
                if (rayReconstruction)
                {
                    auto rr = ScaleOptions<sl::DLSSDOptions>(mode, p.outputWidth, p.outputHeight);
                    rr.normalRoughnessMode = sl::DLSSDNormalRoughnessMode::ePacked;
                    rr.worldToCameraView = constants.worldToCamera;
                    rr.cameraViewToWorld = constants.cameraToWorld;
                    if (!Check(rrOptions_(viewport, rr), "slDLSSDSetOptions"))
                        return false;
                }
                else if (view.feature == DlssRr && !Check(rrOptions_(viewport, sl::DLSSDOptions{}), "slDLSSDSetOptions (off)"))
                    return false;
                if (!StoreConstants(view.lastConstants, viewport, *token, p.frameId, constants.common))
                    return false;

                TextureTags tags;
                constexpr auto lifetime = sl::ResourceLifecycle::eValidUntilEvaluate;
                tags.Add(frame.color, sl::kBufferTypeScalingInputColor, lifetime);
                tags.Add(frame.depth, sl::kBufferTypeDepth, lifetime);
                tags.Add(frame.motion, sl::kBufferTypeMotionVectors, lifetime);
                tags.Add(frame.output, sl::kBufferTypeScalingOutputColor, lifetime);
                if (rayReconstruction)
                {
                    tags.Add(frame.diffuseAlbedo, sl::kBufferTypeAlbedo, lifetime);
                    tags.Add(frame.specularAlbedo, sl::kBufferTypeSpecularAlbedo, lifetime);
                    tags.Add(frame.normalRoughness, sl::kBufferTypeNormalRoughness, lifetime);
                    tags.Add(frame.specularHitDistance, sl::kBufferTypeSpecularHitDistance, lifetime);
                }
                std::array<const sl::BaseStructure*, 9> inputs{&viewport};
                for (uint32_t i = 0; i < tags.count; ++i)
                    inputs[i + 1] = &tags.tags[i];
                const auto result = api_.evaluate(state->id, *token, inputs.data(), tags.count + 1, reinterpret_cast<sl::CommandBuffer*>(command));
                const bool evaluated = result == sl::Result::eWarnOutOfVRAM || Check(result, rayReconstruction ? "slEvaluateFeature (DLSS-RR)" : "slEvaluateFeature (DLSS-SR)");
                view.reset = !evaluated;
                if (evaluated)
                    view.feature = frame.feature;
                return evaluated;
            }

            bool Prepare(uintptr_t command, const EtPresentation& frame) override
            {
                std::scoped_lock lock(mutex_);
                const auto& p = frame.parameters;
                if (!command || !presenterReady_ || frame.mode != desiredMode_ || frame.mode == Off ||
                    !GenerationSupported(frame.mode, desiredVsync_) ||
                    p.outputWidth < minGenerationExtent_ || p.outputHeight < minGenerationExtent_ ||
                    (backend_ == Vulkan && (p.outputWidth != vkExtent_.width || p.outputHeight != vkExtent_.height)) ||
                    !Texture(frame.hudlessColor, p.outputWidth, p.outputHeight) || !Texture(frame.depth, p.renderWidth, p.renderHeight) ||
                    !Depth(frame.depth) || !Texture(frame.motion, p.renderWidth, p.renderHeight) || !Motion(frame.motion) ||
                    (frame.uiColor.resource && (!Texture(frame.uiColor, p.outputWidth, p.outputHeight) || !UiFormat(frame.uiColor))))
                {
                    Suspend();
                    return false;
                }
                if (!SetReflex(true))
                    return false;
                auto* token = Token(p.frameId);
                CameraConstants constants{};
                const bool reset = p.reset || generationReset_ || p.viewId != sourceViewport_ ||
                    generationWidth_ != p.outputWidth || generationHeight_ != p.outputHeight ||
                    generationRenderWidth_ != p.renderWidth || generationRenderHeight_ != p.renderHeight;
                if (!token || !MakeConstants(p, backend_, reset, constants) ||
                    !StoreConstants(generationConstants_, PresentationViewport, *token, p.frameId, constants.common))
                {
                    Suspend();
                    return false;
                }

                TextureTags tags;
                constexpr auto lifetime = sl::ResourceLifecycle::eValidUntilPresent;
                tags.Add(frame.depth, sl::kBufferTypeDepth, lifetime);
                tags.Add(frame.motion, sl::kBufferTypeMotionVectors, lifetime);
                tags.Add(frame.hudlessColor, sl::kBufferTypeHUDLessColor, lifetime);
                tags.Add(frame.uiColor, sl::kBufferTypeUIColorAndAlpha, lifetime);
                if (!Check(api_.tags(*token, PresentationViewport, tags.tags.data(), tags.count, reinterpret_cast<sl::CommandBuffer*>(command)), "slSetTagForFrame (DLSS-G)"))
                {
                    ClearTags(*token);
                    Suspend();
                    return false;
                }

                sl::DLSSGOptions options{};
                options.mode = frame.mode == DlssDynamic ? sl::DLSSGMode::eDynamic : sl::DLSSGMode::eOn;
                options.numFramesToGenerate = frame.mode == DlssDynamic ? 1u : GeneratedFrames(frame.mode);
                options.flags = sl::DLSSGFlags::eRetainResourcesWhenOff;
                options.numBackBuffers = backBufferCount_;
                options.colorWidth = p.outputWidth;
                options.colorHeight = p.outputHeight;
                options.colorBufferFormat = backBufferFormat_;
                options.mvecDepthWidth = p.renderWidth;
                options.mvecDepthHeight = p.renderHeight;
                options.mvecBufferFormat = frame.motion.format;
                options.depthBufferFormat = frame.depth.format;
                options.hudLessBufferFormat = frame.hudlessColor.format;
                options.uiBufferFormat = frame.uiColor.format;
                options.enableUserInterfaceRecomposition = frame.uiColor.resource ? sl::eTrue : sl::eFalse;
                if (!Check(fgOptions_(PresentationViewport, options), "slDLSSGSetOptions"))
                {
                    ClearTags(*token);
                    Suspend();
                    return false;
                }
                generationUsed_ = generationEnabled_ = true;
                generationReset_ = false;
                preparedFrame_ = p.frameId;
                sourceViewport_ = p.viewId;
                generationWidth_ = p.outputWidth;
                generationHeight_ = p.outputHeight;
                generationRenderWidth_ = p.renderWidth;
                generationRenderHeight_ = p.renderHeight;
                return true;
            }

            void SetMode(int32_t mode, bool vsync) override
            {
                std::scoped_lock lock(mutex_);
                desiredVsync_ = vsync;
                if (!presenterReady_ || !GenerationSupported(mode, vsync))
                    mode = Off;
                if (desiredMode_ != mode)
                    Suspend();
                desiredMode_ = mode;
            }

            void Invalidate(uint32_t viewId) override
            {
                std::scoped_lock lock(mutex_);
                if (auto view = views_.find(viewId); view != views_.end())
                    view->second.reset = true;
                if (sourceViewport_ == viewId)
                {
                    Suspend();
                    generationError_ = nullptr;
                }
            }

            void Drain() override
            {
                std::scoped_lock lock(mutex_);
                WaitIdle();
            }

            void Marker(int32_t marker, uint64_t frameId) override
            {
                std::scoped_lock lock(mutex_);
                if (!presenterReady_ || marker < 0 || marker > 5)
                    return;
                auto* token = Token(frameId);
                if (!token)
                    return;
                if (marker == 0 && reflexSleep_)
                    Check(reflexSleep_(*token), "slReflexSleep");
                if (marker == 4 && preparedFrame_ != frameId && generationEnabled_)
                {
                    ClearTags(*token);
                    Suspend();
                }
                if (pclMarker_)
                    Check(pclMarker_(static_cast<sl::PCLMarker>(marker), *token), "slPCLSetMarker");
                if (marker == 5)
                    endedFrame_ = frameId;
            }

            int32_t Presented() override
            {
                std::scoped_lock lock(mutex_);
                if (!presenterReady_ || !fgState_ || !endedFrame_)
                    return 1;
                if (queriedFrame_ == endedFrame_)
                    return displayedFrames_;
                queriedFrame_ = endedFrame_;
                displayedFrames_ = 1;
                sl::DLSSGState state{};
                if (!Check(fgState_(PresentationViewport, state, nullptr), "slDLSSGGetState (present)"))
                    return displayedFrames_;
                RememberGenerationCaps(state);
                if (backend_ == Dx12 && state.inputsProcessingCompletionFence && state.lastPresentInputsProcessingCompletionFenceValue)
                {
                    lastInputsFence_ = static_cast<ID3D12Fence*>(state.inputsProcessingCompletionFence);
                    lastInputsFenceValue_ = state.lastPresentInputsProcessingCompletionFenceValue;
                }
                if (generationEnabled_ && preparedFrame_ == endedFrame_)
                {
                    if (state.status == sl::DLSSGStatus::eOk)
                        displayedFrames_ = static_cast<int32_t>(std::clamp(state.numFramesActuallyPresented, 1u, static_cast<uint32_t>(INT32_MAX)));
                    else
                    {
                        char message[96];
                        std::snprintf(message, sizeof(message), "[Streamline] DLSS-G present status 0x%08x\n", static_cast<uint32_t>(state.status));
                        OutputDebugStringA(message);
                        if (state.status & sl::DLSSGStatus::eFailHDRFormatNotSupported)
                            generationError_ = "DLSS Frame Generation does not support the swapchain's color format.";
                        else if (state.status & sl::DLSSGStatus::eFailReflexNotDetectedAtRuntime)
                            generationError_ = "DLSS Frame Generation could not detect NVIDIA Reflex on the presenting frame.";
                        else if (state.status & sl::DLSSGStatus::eFailGetCurrentBackBufferIndexNotCalled)
                            generationError_ = "DLSS Frame Generation could not track the current DXGI back buffer.";
                        else if (!(state.status & sl::DLSSGStatus::eFailResolutionTooLow))
                            generationError_ = "DLSS Frame Generation rejected the current presentation inputs.";
                        Suspend();
                    }
                }
                return displayedFrames_;
            }

        private:
            struct ViewState
            {
                int32_t feature = -1;
                bool reset = true;
                std::optional<uint64_t> lastConstants;
            };

            struct CachedToken
            {
                uint64_t frame{};
                sl::FrameToken* token{};
            };

            FeatureState* StateFor(int32_t feature)
            {
                switch (feature)
                {
                case DlssSr: return &sr_;
                case DlssRr: return &rr_;
                case DlssFg: return &fg_;
                default: return nullptr;
                }
            }

            void ReadRequirements(FeatureState& state, sl::Feature feature)
            {
                sl::FeatureRequirements req{};
                const auto result = api_.requirements(feature, req);
                if (result != Ok)
                {
                    state.unavailable = Failure(result);
                    return;
                }
                const auto backendFlag = backend_ == Dx12 ? sl::FeatureRequirementFlags::eD3D12Supported : sl::FeatureRequirementFlags::eVulkanSupported;
                if (!(req.flags & backendFlag))
                {
                    state.unavailable = "The Streamline feature is unavailable on this graphics API.";
                    return;
                }
                if (feature == state.id)
                    state.flags = req.flags;
                state.unavailable = nullptr;
                if (backend_ != Vulkan)
                    return;
                state.queues.graphics += req.vkNumGraphicsQueuesRequired;
                state.queues.compute += req.vkNumComputeQueuesRequired;
                state.queues.opticalFlow += req.vkNumOpticalFlowQueuesRequired;
                const auto add = [](std::vector<std::string>& list, const char* item) {
                    if (item && std::find(list.begin(), list.end(), item) == list.end())
                        list.emplace_back(item);
                };
                const auto append = [&add](std::vector<std::string>& list, const char* const* items, uint32_t count) {
                    for (uint32_t i = 0; items && i < count; ++i)
                        add(list, items[i]);
                };
                append(state.vkRequirements[0], req.vkInstanceExtensions, req.vkNumInstanceExtensions);
                auto& deviceExtensions = state.vkRequirements[1];
                append(deviceExtensions, req.vkDeviceExtensions, req.vkNumDeviceExtensions);
                add(deviceExtensions, VK_KHR_PUSH_DESCRIPTOR_EXTENSION_NAME);
                if (std::find(deviceExtensions.begin(), deviceExtensions.end(), VK_KHR_BUFFER_DEVICE_ADDRESS_EXTENSION_NAME) != deviceExtensions.end())
                    std::erase(deviceExtensions, VK_EXT_BUFFER_DEVICE_ADDRESS_EXTENSION_NAME);
                if (std::find(deviceExtensions.begin(), deviceExtensions.end(), VK_NV_LOW_LATENCY_2_EXTENSION_NAME) != deviceExtensions.end())
                    add(deviceExtensions, VK_KHR_PRESENT_ID_EXTENSION_NAME);
                append(state.vkRequirements[2], req.vkFeatures12, req.vkNumFeatures12);
                add(state.vkRequirements[2], "timelineSemaphore");
                append(state.vkRequirements[3], req.vkFeatures13, req.vkNumFeatures13);
                add(state.vkRequirements[3], "privateData");
            }

            bool Loaded(sl::Feature feature) const
            {
                bool loaded = false;
                return api_.isLoaded(feature, loaded) == Ok && loaded;
            }

            void Disable(FeatureState& state, const char* reason)
            {
                state.unavailable = reason;
                state.disabled = true;
                if (Loaded(state.id))
                    Check(api_.enable(state.id, false), "slSetFeatureLoaded (off)");
            }

            void RegisterDxDevice(ID3D12Device* device)
            {
                if (dxDevice_)
                    return;
                dxDevice_ = device;
                deviceReady_ = Check(api_.dxDevice(device), "slSetD3DDevice");
                if (!deviceReady_)
                    return;
                auto luid = device->GetAdapterLuid();
                sl::AdapterInfo adapter{};
                adapter.deviceLUID = reinterpret_cast<uint8_t*>(&luid);
                adapter.deviceLUIDSizeInBytes = sizeof(luid);
                InitializeFeatures(adapter);
            }

            void InitializeFeatures(const sl::AdapterInfo& adapter)
            {
                for (auto* state : {&sr_, &rr_, &fg_})
                {
                    if (state->unavailable)
                    {
                        if (state->disabled && Loaded(state->id))
                            Check(api_.enable(state->id, false), "slSetFeatureLoaded (off)");
                        continue;
                    }
                    const auto result = api_.isSupported(state->id, adapter);
                    if (result != Ok)
                        Disable(*state, Failure(result));
                    else if (!Loaded(state->id))
                        Disable(*state, "The Streamline feature failed to initialize on the selected device.");
                }

                if (!sr_.unavailable)
                {
                    srOptions_ = api_.FeatureFunction<PFun_slDLSSSetOptions*>(sr_.id, "slDLSSSetOptions");
                    srSize_ = api_.FeatureFunction<PFun_slDLSSGetOptimalSettings*>(sr_.id, "slDLSSGetOptimalSettings");
                    if (!srOptions_ || !srSize_)
                        Disable(sr_, "The installed DLSS Super Resolution plugin is incomplete.");
                }
                if (!rr_.unavailable)
                {
                    rrOptions_ = api_.FeatureFunction<PFun_slDLSSDSetOptions*>(rr_.id, "slDLSSDSetOptions");
                    rrSize_ = api_.FeatureFunction<PFun_slDLSSDGetOptimalSettings*>(rr_.id, "slDLSSDGetOptimalSettings");
                    if (!srOptions_ || !rrOptions_ || !rrSize_)
                        Disable(rr_, "The installed DLSS Ray Reconstruction or Super Resolution plugin is incomplete.");
                }
                if (!fg_.unavailable)
                {
                    if (api_.isSupported(sl::kFeatureReflex, adapter) == Ok && Loaded(sl::kFeatureReflex) &&
                        api_.isSupported(sl::kFeaturePCL, adapter) == Ok && Loaded(sl::kFeaturePCL))
                    {
                        reflexOptions_ = api_.FeatureFunction<PFun_slReflexSetOptions*>(sl::kFeatureReflex, "slReflexSetOptions");
                        reflexSleep_ = api_.FeatureFunction<PFun_slReflexSleep*>(sl::kFeatureReflex, "slReflexSleep");
                        pclMarker_ = api_.FeatureFunction<PFun_slPCLSetMarker*>(sl::kFeaturePCL, "slPCLSetMarker");
                    }
                    fgOptions_ = api_.FeatureFunction<PFun_slDLSSGSetOptions*>(fg_.id, "slDLSSGSetOptions");
                    fgState_ = api_.FeatureFunction<PFun_slDLSSGGetState*>(fg_.id, "slDLSSGGetState");
                    if (!fgOptions_ || !fgState_ || !reflexOptions_ || !reflexSleep_ || !pclMarker_ || !SetReflex(wantsGeneration_))
                        Disable(fg_, "DLSS Frame Generation or its required NVIDIA Reflex/PCL integration is unavailable.");
                    else
                    {
                        RefreshGenerationCaps();
                        if (!wantsGeneration_)
                            Check(api_.enable(fg_.id, false), "slSetFeatureLoaded (skip DLSS-G swapchain hooks)");
                    }
                }
            }

            const char* GenerationUnavailable(int32_t mode, bool vsync) const
            {
                if (fg_.unavailable)
                    return fg_.unavailable;
                if (generationError_)
                    return generationError_;
                if (!fgCapsKnown_ || maxGeneratedFrames_ == 0)
                    return "Streamline could not verify frame generation limits on the selected adapter.";
                if (mode == DlssDynamic && (backend_ != Dx12 || !supportsDynamic_))
                    return "Dynamic DLSS Frame Generation is unavailable on this graphics API, GPU, or driver.";
                if (mode != Off && mode != DlssDynamic && (!GeneratedFrames(mode) || GeneratedFrames(mode) > maxGeneratedFrames_))
                    return "The selected DLSS frame multiplier exceeds the adapter's supported frame generation limit.";
                if ((vsync || vkVsync_) && (backend_ != Dx12 || !supportsVsync_ || (fg_.flags & sl::FeatureRequirementFlags::eVSyncOffRequired)))
                    return "Disable VSync to use DLSS Frame Generation on this configuration.";
                return nullptr;
            }

            bool GenerationSupported(int32_t mode, bool vsync) const
            {
                return GenerationUnavailable(mode, vsync) == nullptr;
            }

            void RememberGenerationCaps(const sl::DLSSGState& state)
            {
                fgCapsKnown_ = true;
                maxGeneratedFrames_ = state.numFramesToGenerateMax;
                minGenerationExtent_ = state.minWidthOrHeight;
                supportsDynamic_ = state.bIsDynamicMFGSupported == sl::eTrue;
                supportsVsync_ = state.bIsVsyncSupportAvailable == sl::eTrue;
            }

            void RefreshGenerationCaps()
            {
                sl::DLSSGState state{};
                if (fgState_ && Check(fgState_(PresentationViewport, state, nullptr), "slDLSSGGetState (capabilities)"))
                    RememberGenerationCaps(state);
            }

            bool SetReflex(bool enabled)
            {
                if (!reflexOptions_)
                    return false;
                if (reflexEnabled_ == enabled)
                    return true;
                sl::ReflexOptions options{};
                options.mode = enabled ? sl::ReflexMode::eLowLatency : sl::ReflexMode::eOff;
                if (!Check(reflexOptions_(options), "slReflexSetOptions"))
                    return false;
                reflexEnabled_ = enabled;
                return true;
            }

            sl::FrameToken* Token(uint64_t frame)
            {
                const auto index = static_cast<uint32_t>(frame);
                for (const auto& entry : tokens_)
                    if (entry.token && entry.frame == frame && static_cast<uint32_t>(*entry.token) == index)
                        return entry.token;
                if (lastToken_ && frame <= *lastToken_)
                    return nullptr;
                sl::FrameToken* token = nullptr;
                if (!Check(api_.frameToken(token, &index), "slGetNewFrameToken") || !token)
                    return nullptr;
                tokens_[nextToken_] = {frame, token};
                nextToken_ = (nextToken_ + 1) % tokens_.size();
                lastToken_ = frame;
                return token;
            }

            bool StoreConstants(std::optional<uint64_t>& last, const sl::ViewportHandle& viewport, const sl::FrameToken& token,
                uint64_t frame, const sl::Constants& constants)
            {
                if (last == frame)
                    return true;
                if (!Check(api_.constants(constants, token, viewport), "slSetConstants"))
                    return false;
                last = frame;
                return true;
            }

            void ClearTags(const sl::FrameToken& token)
            {
                TextureTags tags;
                for (auto type : {sl::kBufferTypeDepth, sl::kBufferTypeMotionVectors, sl::kBufferTypeHUDLessColor, sl::kBufferTypeUIColorAndAlpha})
                    tags.Add({}, type, sl::ResourceLifecycle::eValidUntilPresent);
                Check(api_.tags(token, PresentationViewport, tags.tags.data(), tags.count, nullptr), "slSetTagForFrame (clear DLSS-G)");
            }

            void Suspend()
            {
                if (generationEnabled_ && fgOptions_)
                {
                    sl::DLSSGOptions off{};
                    off.flags = sl::DLSSGFlags::eRetainResourcesWhenOff;
                    if (Check(fgOptions_(PresentationViewport, off), "slDLSSGSetOptions (off)"))
                        generationEnabled_ = false;
                }
                preparedFrame_.reset();
                generationReset_ = true;
            }

            void WaitIdle()
            {
                if (vkDevice_)
                {
                    const auto wait = reinterpret_cast<PFN_vkDeviceWaitIdle>(vkHooks_[6]);
                    if ((wait ? wait(vkDevice_) : vkDeviceWaitIdle(vkDevice_)) != VK_SUCCESS)
                        OutputDebugStringA("[Streamline] vkDeviceWaitIdle failed\n");
                    return;
                }
                if (!dxQueue_ || !dxDevice_)
                    return;
                if (lastInputsFence_ && lastInputsFence_->GetCompletedValue() < lastInputsFenceValue_)
                    lastInputsFence_->SetEventOnCompletion(lastInputsFenceValue_, nullptr);
                lastInputsFence_.Reset();
                if (!idleFence_ && FAILED(dxDevice_->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&idleFence_))))
                    return;
                const auto value = ++idleFenceValue_;
                if (SUCCEEDED(dxQueue_->Signal(idleFence_.Get(), value)) && idleFence_->GetCompletedValue() < value)
                    idleFence_->SetEventOnCompletion(value, nullptr);
            }

            template<class Options>
            static Options ScaleOptions(sl::DLSSMode mode, uint32_t width, uint32_t height)
            {
                Options options{};
                options.mode = mode;
                options.outputWidth = width;
                options.outputHeight = height;
                options.colorBuffersHDR = sl::eTrue;
                return options;
            }

            template<class Settings>
            static bool SetSize(const Settings& settings, uint32_t width, uint32_t height, uint32_t& renderWidth, uint32_t& renderHeight)
            {
                if (!settings.optimalRenderWidth || !settings.optimalRenderHeight || settings.optimalRenderWidth > width || settings.optimalRenderHeight > height)
                    return false;
                renderWidth = settings.optimalRenderWidth;
                renderHeight = settings.optimalRenderHeight;
                return true;
            }

            bool Texture(const EtTexture& texture, uint32_t width, uint32_t height) const
            {
                return texture.resource && width && height && width == texture.width && height == texture.height &&
                    texture.format && texture.state != UINT32_MAX && (backend_ != Vulkan || (texture.view && texture.usage && texture.state != VK_IMAGE_LAYOUT_UNDEFINED));
            }

            bool Format(const EtTexture& texture, DXGI_FORMAT dx, VkFormat vk) const
            {
                return texture.format == (backend_ == Dx12 ? static_cast<uint32_t>(dx) : static_cast<uint32_t>(vk));
            }

            bool Hdr(const EtTexture& texture) const { return Format(texture, DXGI_FORMAT_R16G16B16A16_FLOAT, VK_FORMAT_R16G16B16A16_SFLOAT); }
            bool Motion(const EtTexture& texture) const { return Format(texture, DXGI_FORMAT_R16G16_FLOAT, VK_FORMAT_R16G16_SFLOAT); }
            bool Depth(const EtTexture& texture) const
            {
                return Format(texture, DXGI_FORMAT_D32_FLOAT, VK_FORMAT_D32_SFLOAT) || (backend_ == Dx12 && texture.format == DXGI_FORMAT_R32_TYPELESS);
            }

            bool UiFormat(const EtTexture& texture) const
            {
                return Hdr(texture) || Format(texture, DXGI_FORMAT_R8G8B8A8_UNORM, VK_FORMAT_R8G8B8A8_UNORM) ||
                    Format(texture, DXGI_FORMAT_B8G8R8A8_UNORM, VK_FORMAT_B8G8R8A8_UNORM) ||
                    Format(texture, DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, VK_FORMAT_R8G8B8A8_SRGB) ||
                    Format(texture, DXGI_FORMAT_B8G8R8A8_UNORM_SRGB, VK_FORMAT_B8G8R8A8_SRGB);
            }

            const uint32_t backend_;
            const int32_t startupMode_;
            const bool wantsGeneration_;
            std::mutex mutex_;
            bool ownsSession_{};
            bool initialized_{};
            bool deviceReady_{};
            HMODULE module_{};
            Api api_;
            std::wstring runtimePath_;
            const wchar_t* pluginPath_{};
            FeatureState sr_{sl::kFeatureDLSS}, rr_{sl::kFeatureDLSS_RR}, fg_{sl::kFeatureDLSS_G};
            PFun_slDLSSSetOptions* srOptions_{};
            PFun_slDLSSGetOptimalSettings* srSize_{};
            PFun_slDLSSDSetOptions* rrOptions_{};
            PFun_slDLSSDGetOptimalSettings* rrSize_{};
            PFun_slDLSSGSetOptions* fgOptions_{};
            PFun_slDLSSGGetState* fgState_{};
            PFun_slReflexSetOptions* reflexOptions_{};
            PFun_slReflexSleep* reflexSleep_{};
            PFun_slPCLSetMarker* pclMarker_{};
            std::optional<bool> reflexEnabled_;
            ComPtr<ID3D12Device> dxDevice_;
            ComPtr<ID3D12CommandQueue> dxQueue_;
            ComPtr<ID3D12Fence> idleFence_;
            ComPtr<ID3D12Fence> lastInputsFence_;
            uint64_t idleFenceValue_{};
            uint64_t lastInputsFenceValue_{};
            uintptr_t hookedFactory_{};
            uintptr_t registeredQueue_{};
            bool dxQueueHooked_{};
            ::VkDevice vkDevice_{};
            std::array<PFN_vkVoidFunction, 9> vkHooks_{};
            VkExtent2D vkExtent_{};
            bool vkVsync_{};
            uint32_t backBufferFormat_{};
            uint32_t backBufferCount_{};
            std::array<CachedToken, sl::MAX_FRAMES_IN_FLIGHT> tokens_{};
            size_t nextToken_{};
            std::optional<uint64_t> lastToken_;
            std::unordered_map<uint32_t, ViewState> views_;
            bool presenterReady_{};
            bool fgCapsKnown_{};
            uint32_t maxGeneratedFrames_{};
            uint32_t minGenerationExtent_{};
            bool supportsDynamic_{};
            bool supportsVsync_{};
            int32_t desiredMode_ = Off;
            bool desiredVsync_{};
            bool generationUsed_{};
            bool generationEnabled_{};
            bool generationReset_ = true;
            const char* generationError_{};
            uint32_t sourceViewport_ = UINT32_MAX;
            uint32_t generationWidth_{}, generationHeight_{}, generationRenderWidth_{}, generationRenderHeight_{};
            std::optional<uint64_t> generationConstants_;
            std::optional<uint64_t> preparedFrame_, endedFrame_, queriedFrame_;
            int32_t displayedFrames_ = 1;
        };
    }

    std::unique_ptr<Provider> CreateStreamline(const std::filesystem::path& directory, uint32_t backend, int32_t startupMode)
    {
        if (backend != Dx12 && backend != Vulkan)
            return {};
        auto provider = std::make_unique<StreamlineProvider>(backend, startupMode);
        return provider->Open(directory) ? std::move(provider) : nullptr;
    }
}

#else

std::unique_ptr<temporal::Provider> temporal::CreateStreamline(const std::filesystem::path&, uint32_t, int32_t)
{
    return {};
}

#endif
