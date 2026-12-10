#include "TemporalNative.h"

#if defined(ENGINE_WITH_FIDELITYFX)

#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <dx12/ffx_api_framegeneration_dx12.h>
#define PfnFfxResourceAllocatorFunc PfnFfxVulkanResourceAllocatorFunc
#define PfnFfxResourceDeallocatorFunc PfnFfxVulkanResourceDeallocatorFunc
#define FFX_API_CONFIGURE_FG_SWAPCHAIN_KEY_WAITCALLBACK FFX_API_CONFIGURE_FG_SWAPCHAIN_KEY_WAITCALLBACK_VK
#define FFX_API_CONFIGURE_FG_SWAPCHAIN_KEY_FRAMEPACINGTUNING FFX_API_CONFIGURE_FG_SWAPCHAIN_KEY_FRAMEPACINGTUNING_VK
#include <vk/ffx_api_framegeneration_vk.h>
#undef FFX_API_CONFIGURE_FG_SWAPCHAIN_KEY_FRAMEPACINGTUNING
#undef FFX_API_CONFIGURE_FG_SWAPCHAIN_KEY_WAITCALLBACK
#undef PfnFfxResourceDeallocatorFunc
#undef PfnFfxResourceAllocatorFunc
#include <ffx_framegeneration.h>
#include <ffx_upscale.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <limits>
#include <map>
#include <mutex>
#include <set>
#include <string>
#include <vector>

namespace temporal
{
    namespace
    {
        using Microsoft::WRL::ComPtr;

        template<class T>
        T Descriptor(ffxStructType_t type, ffxApiHeader* next = nullptr)
        {
            T desc{};
            desc.header = { type, next };
            return desc;
        }

        struct Api
        {
            HMODULE module = nullptr;
            PfnFfxCreateContext create = nullptr;
            PfnFfxDestroyContext destroy = nullptr;
            PfnFfxConfigure configure = nullptr;
            PfnFfxQuery query = nullptr;
            PfnFfxDispatch dispatch = nullptr;

            ~Api() { if (module) FreeLibrary(module); }
            Api() = default;
            Api(const Api&) = delete;
            Api& operator=(const Api&) = delete;

            void Load(const std::filesystem::path& path)
            {
                module = LoadLibraryExW(path.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
                if (!module)
                    return;
                create = reinterpret_cast<PfnFfxCreateContext>(GetProcAddress(module, "ffxCreateContext"));
                destroy = reinterpret_cast<PfnFfxDestroyContext>(GetProcAddress(module, "ffxDestroyContext"));
                configure = reinterpret_cast<PfnFfxConfigure>(GetProcAddress(module, "ffxConfigure"));
                query = reinterpret_cast<PfnFfxQuery>(GetProcAddress(module, "ffxQuery"));
                dispatch = reinterpret_cast<PfnFfxDispatch>(GetProcAddress(module, "ffxDispatch"));
            }

            explicit operator bool() const { return create && destroy && configure && query && dispatch; }

            void Destroy(ffxContext& context) const
            {
                if (context)
                    destroy(&context, nullptr);
                context = nullptr;
            }
        };

        struct Version
        {
            uint64_t id = 0;
            const char* name = nullptr;
        };

        constexpr uint64_t DriverVersionBit = uint64_t{1} << 31;
        constexpr uint64_t EffectVersion(uint64_t id) { return id & (DriverVersionBit - 1); }

        struct BackendDesc
        {
            ffxCreateBackendDX12Desc dx{};
            ffxCreateBackendVKDesc vk{};
            ffxApiHeader* header;

            BackendDesc(ID3D12Device* device, VkDeviceContext context, ffxApiHeader* next = nullptr)
            {
                if (device)
                {
                    dx = Descriptor<ffxCreateBackendDX12Desc>(FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12, next);
                    dx.device = device;
                    header = &dx.header;
                }
                else
                {
                    vk = Descriptor<ffxCreateBackendVKDesc>(FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_VK, next);
                    vk.deviceContext = context;
                    header = &vk.header;
                }
            }
        };

        struct VulkanSwapchain
        {
            VkDevice device = VK_NULL_HANDLE;
            VkFormat format = VK_FORMAT_UNDEFINED;
            ffxQueryDescSwapchainReplacementFunctionsVK functions{};
            bool released = false;
        };

        std::mutex vulkanSwapchainMutex;
        std::map<VkSwapchainKHR, VulkanSwapchain> vulkanSwapchains;

        VulkanSwapchain LookupSwapchain(VkSwapchainKHR swapchain)
        {
            std::scoped_lock lock(vulkanSwapchainMutex);
            auto it = vulkanSwapchains.find(swapchain);
            return it != vulkanSwapchains.end() ? it->second : VulkanSwapchain{};
        }

        VkResult VKAPI_CALL CreateVulkanSwapchain(VkDevice device, const VkSwapchainCreateInfoKHR* createInfo,
            const VkAllocationCallbacks* allocator, VkSwapchainKHR* output)
        {
            if (!createInfo || !output || !createInfo->oldSwapchain)
                return VK_ERROR_INITIALIZATION_FAILED;
            const auto old = createInfo->oldSwapchain;
            const auto entry = LookupSwapchain(old);
            if (entry.device != device || entry.released || !entry.functions.pOutCreateSwapchainFFXAPI || createInfo->imageFormat != entry.format)
                return VK_ERROR_INITIALIZATION_FAILED;
            auto replacement = old;
            auto desc = *createInfo;
            desc.oldSwapchain = VK_NULL_HANDLE;
            const auto result = entry.functions.pOutCreateSwapchainFFXAPI(device, &desc, allocator, &replacement,
                reinterpret_cast<void*>(old));
            if (result != VK_SUCCESS)
                return result;
            if (replacement != old)
                return VK_ERROR_INITIALIZATION_FAILED;
            *output = replacement;
            return VK_SUCCESS;
        }

        void VKAPI_CALL DestroyVulkanSwapchain(VkDevice device, VkSwapchainKHR swapchain, const VkAllocationCallbacks* allocator)
        {
            PFN_vkDestroySwapchainFFXAPI destroy = nullptr;
            {
                std::scoped_lock lock(vulkanSwapchainMutex);
                const auto it = vulkanSwapchains.find(swapchain);
                if (it == vulkanSwapchains.end() || it->second.device != device || !it->second.released)
                    return;
                destroy = it->second.functions.pOutDestroySwapchainFFXAPI;
                vulkanSwapchains.erase(it);
            }
            if (destroy)
                destroy(device, swapchain, allocator, nullptr);
        }

        VkResult VKAPI_CALL AcquireVulkanImage2(VkDevice device, const VkAcquireNextImageInfoKHR* info, uint32_t* imageIndex)
        {
            if (!info || info->deviceMask != 1 || info->pNext)
                return VK_ERROR_INITIALIZATION_FAILED;
            const auto entry = LookupSwapchain(info->swapchain);
            const auto acquire = entry.functions.pOutAcquireNextImageKHR;
            if (entry.device != device || entry.released || !acquire)
                return VK_ERROR_OUT_OF_DATE_KHR;
            return acquire(device, info->swapchain, info->timeout, info->semaphore, info->fence, imageIndex);
        }

        uint32_t QualityModeFor(int32_t quality)
        {
            switch (quality)
            {
            case QualityMode: return FFX_UPSCALE_QUALITY_MODE_QUALITY;
            case Balanced: return FFX_UPSCALE_QUALITY_MODE_BALANCED;
            case Performance: return FFX_UPSCALE_QUALITY_MODE_PERFORMANCE;
            case UltraPerformance: return FFX_UPSCALE_QUALITY_MODE_ULTRA_PERFORMANCE;
            case NativeAA: return FFX_UPSCALE_QUALITY_MODE_NATIVEAA;
            default: return std::numeric_limits<uint32_t>::max();
            }
        }

        bool MatchesSize(const EtTexture& texture, uint32_t width, uint32_t height)
        {
            return texture.resource && texture.width == width && texture.height == height;
        }

        bool ValidFrame(const EtFrameParameters& frame)
        {
            return frame.renderWidth && frame.renderHeight && frame.outputWidth && frame.outputHeight &&
                frame.renderWidth <= frame.outputWidth && frame.renderHeight <= frame.outputHeight &&
                frame.outputWidth <= static_cast<uint32_t>(std::numeric_limits<int32_t>::max()) &&
                frame.outputHeight <= static_cast<uint32_t>(std::numeric_limits<int32_t>::max()) &&
                std::isfinite(frame.nearPlane) && frame.nearPlane > 0.f && frame.farPlane > frame.nearPlane &&
                std::isfinite(frame.verticalFov) && frame.verticalFov > 0.f && frame.verticalFov < 3.141593f &&
                std::isfinite(frame.jitterX) && std::isfinite(frame.jitterY) &&
                std::isfinite(frame.deltaTime) && frame.deltaTime >= 0.f;
        }

        bool InvertedDepth(const EtFrameParameters& frame)
        {
            const float* p = frame.projection;
            const float direction = p[14] > 0.f ? 1.f : -1.f;
            const auto projectDepth = [p, direction](float distance)
            {
                const float z = distance * direction;
                return (p[10] * z + p[11]) / (p[14] * z + p[15]);
            };
            const float probe = std::min(frame.farPlane, frame.nearPlane * 2.f);
            return projectDepth(frame.nearPlane) > projectDepth(probe);
        }

        void SetCamera(ffxDispatchDescFrameGenerationPrepareV2& prepare, const float* view)
        {
            for (size_t i = 0; i != 3; ++i)
            {
                prepare.cameraRight[i] = view[i];
                prepare.cameraUp[i] = view[4 + i];
                prepare.cameraForward[i] = -view[8 + i];
                prepare.cameraPosition[i] = -view[i] * view[3] - view[4 + i] * view[7] - view[8 + i] * view[11];
            }
        }

        uint32_t DxState(uint32_t state)
        {
            switch (state)
            {
            case D3D12_RESOURCE_STATE_COMMON: return FFX_API_RESOURCE_STATE_COMMON;
            case D3D12_RESOURCE_STATE_UNORDERED_ACCESS: return FFX_API_RESOURCE_STATE_UNORDERED_ACCESS;
            case D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE: return FFX_API_RESOURCE_STATE_COMPUTE_READ;
            case D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE: return FFX_API_RESOURCE_STATE_PIXEL_READ;
            case D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE | D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE:
                return FFX_API_RESOURCE_STATE_PIXEL_COMPUTE_READ;
            case D3D12_RESOURCE_STATE_COPY_SOURCE: return FFX_API_RESOURCE_STATE_COPY_SRC;
            case D3D12_RESOURCE_STATE_COPY_DEST: return FFX_API_RESOURCE_STATE_COPY_DEST;
            case D3D12_RESOURCE_STATE_RENDER_TARGET: return FFX_API_RESOURCE_STATE_RENDER_TARGET;
            case D3D12_RESOURCE_STATE_DEPTH_WRITE: return FFX_API_RESOURCE_STATE_DEPTH_ATTACHMENT;
            case D3D12_RESOURCE_STATE_GENERIC_READ: return FFX_API_RESOURCE_STATE_GENERIC_READ;
            default: return 0;
            }
        }

        EtTexture ShaderDepth(uint32_t backend, EtTexture depth)
        {
            if (backend == Dx12)
            {
                if (depth.state & D3D12_RESOURCE_STATE_DEPTH_READ)
                    depth.state = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            }
            else if (depth.state == VK_IMAGE_LAYOUT_DEPTH_STENCIL_READ_ONLY_OPTIMAL || depth.state == VK_IMAGE_LAYOUT_DEPTH_READ_ONLY_OPTIMAL)
                depth.state = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            return depth;
        }

        class ScopedDepthRead
        {
        public:
            ScopedDepthRead(uint32_t backend, uintptr_t command, const EtTexture& depth, uint32_t shaderState)
                : backend_(backend), command_(command), depth_(depth), shaderState_(shaderState)
            {
                Transition(depth_.state, shaderState_, false);
            }

            ~ScopedDepthRead() { Transition(shaderState_, depth_.state, true); }
            ScopedDepthRead(const ScopedDepthRead&) = delete;
            ScopedDepthRead& operator=(const ScopedDepthRead&) = delete;

        private:
            void Transition(uint32_t from, uint32_t to, bool restore) const
            {
                if (from == to)
                    return;
                if (backend_ == Dx12)
                {
                    D3D12_RESOURCE_BARRIER barrier{};
                    barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
                    barrier.Transition = { reinterpret_cast<ID3D12Resource*>(depth_.resource), D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES,
                        static_cast<D3D12_RESOURCE_STATES>(from), static_cast<D3D12_RESOURCE_STATES>(to) };
                    reinterpret_cast<ID3D12GraphicsCommandList*>(command_)->ResourceBarrier(1, &barrier);
                    return;
                }
                VkImageMemoryBarrier barrier{};
                barrier.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER;
                barrier.oldLayout = static_cast<VkImageLayout>(from);
                barrier.newLayout = static_cast<VkImageLayout>(to);
                barrier.srcQueueFamilyIndex = barrier.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
                barrier.image = reinterpret_cast<VkImage>(depth_.resource);
                barrier.subresourceRange = { VK_IMAGE_ASPECT_DEPTH_BIT, 0, 1, 0, 1 };
                if (ffxApiIsStencilFormat(static_cast<VkFormat>(depth_.format)))
                    barrier.subresourceRange.aspectMask |= VK_IMAGE_ASPECT_STENCIL_BIT;
                constexpr auto depthAccess = VK_ACCESS_SHADER_READ_BIT | VK_ACCESS_DEPTH_STENCIL_ATTACHMENT_READ_BIT;
                barrier.srcAccessMask = restore ? VK_ACCESS_SHADER_READ_BIT : depthAccess;
                barrier.dstAccessMask = restore ? depthAccess : VK_ACCESS_SHADER_READ_BIT;
                constexpr auto depthStages = VK_PIPELINE_STAGE_EARLY_FRAGMENT_TESTS_BIT | VK_PIPELINE_STAGE_LATE_FRAGMENT_TESTS_BIT |
                    VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT | VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT;
                vkCmdPipelineBarrier(reinterpret_cast<VkCommandBuffer>(command_),
                    restore ? VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT : depthStages,
                    restore ? depthStages : VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT, 0, 0, nullptr, 0, nullptr, 1, &barrier);
            }

            uint32_t backend_;
            uintptr_t command_;
            const EtTexture& depth_;
            uint32_t shaderState_;
        };

        struct UpscaleView
        {
            ffxContext context = nullptr;
            uint32_t renderWidth = 0, renderHeight = 0, outputWidth = 0, outputHeight = 0, flags = 0;
            uint64_t frameId = 0, version = 0;
            bool reset = true;
        };

        struct GenerationState
        {
            ffxContext context = nullptr;
            PfnFfxDispatch dispatch = nullptr;
            std::atomic<bool> reset{true};
        };

        ffxReturnCode_t GenerateFrame(ffxDispatchDescFrameGeneration* params, void* data)
        {
            auto& state = *static_cast<GenerationState*>(data);
            params->reset = params->reset || state.reset.load();
            return state.dispatch(&state.context, &params->header);
        }

        class FidelityFxProvider final : public Provider
        {
        public:
            FidelityFxProvider(const std::filesystem::path& directory, uint32_t backend, int32_t mode)
                : backend_(backend), startupMode_(mode)
            {
                const auto path = std::filesystem::absolute(directory);
                upscaler_.Load(path / (backend == Dx12 ? L"amd_fidelityfx_upscaler_dx12.dll" : L"amd_fidelityfx_upscaler_vk.dll"));
                frameGeneration_.Load(path / (backend == Dx12 ? L"amd_fidelityfx_framegeneration_dx12.dll" : L"amd_fidelityfx_framegeneration_vk.dll"));
            }

            ~FidelityFxProvider() override
            {
                ReleaseSwapchain();
                DestroyRetiredSwapchain();
                if (!upscaleViews_.empty())
                    WaitGameQueue();
                for (auto& [id, view] : upscaleViews_)
                    upscaler_.Destroy(view.context);
            }

            bool Available() const { return upscaler_ || frameGeneration_; }

            void DxDevice(uintptr_t device, uintptr_t queue, uint64_t) override
            {
                if (backend_ != Dx12 || !device || !queue || dxDevice_)
                    return;
                dxDevice_ = reinterpret_cast<ID3D12Device*>(device);
                dxQueue_ = reinterpret_cast<ID3D12CommandQueue*>(queue);
                if (FAILED(dxDevice_->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&dxFence_))))
                    return;
                ReadDeviceSupport(dxDevice_.Get());
            }

            bool DxSwapchain(uintptr_t, uintptr_t hwnd, uintptr_t& swapchain) override
            {
                if (backend_ != Dx12 || !CanAttach() || !swapchain)
                    return false;
                auto* original = reinterpret_cast<IDXGISwapChain1*>(swapchain);
                DXGI_SWAP_CHAIN_DESC1 desc{};
                DXGI_SWAP_CHAIN_FULLSCREEN_DESC fullscreen{};
                ComPtr<IDXGIFactory2> factory;
                HWND window = nullptr;
                if (FAILED(original->GetDesc1(&desc)) || FAILED(original->GetFullscreenDesc(&fullscreen)) ||
                    !fullscreen.Windowed || FAILED(original->GetHwnd(&window)) || !window ||
                    (hwnd && window != reinterpret_cast<HWND>(hwnd)) ||
                    FAILED(original->GetParent(IID_PPV_ARGS(&factory))))
                    return false;

                original->Release();
                swapchain = 0;
                IDXGISwapChain4* replacement = nullptr;
                auto version = Descriptor<ffxCreateContextDescFrameGenerationSwapChainVersionDX12>(
                    FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_VERSION_DX12);
                version.version = FFX_FRAMEGENERATION_SWAPCHAIN_DX12_VERSION;
                auto create = Descriptor<ffxCreateContextDescFrameGenerationSwapChainForHwndDX12>(
                    FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12, &version.header);
                create.swapchain = &replacement;
                create.hwnd = window;
                create.desc = &desc;
                create.fullscreenDesc = &fullscreen;
                create.dxgiFactory = factory.Get();
                create.gameQueue = dxQueue_.Get();
                if (frameGeneration_.create(&swapchainContext_, &create.header, nullptr) == FFX_API_RETURN_OK && replacement)
                {
                    dxSwapchain_ = replacement;
                    swapchain = reinterpret_cast<uintptr_t>(replacement);
                    return true;
                }

                frameGeneration_.Destroy(swapchainContext_);
                if (replacement)
                    replacement->Release();
                ComPtr<IDXGISwapChain1> native;
                ComPtr<IDXGISwapChain4> fallback;
                if (SUCCEEDED(factory->CreateSwapChainForHwnd(dxQueue_.Get(), window, &desc, &fullscreen, nullptr, &native)) &&
                    SUCCEEDED(native.As(&fallback)))
                    swapchain = reinterpret_cast<uintptr_t>(fallback.Detach());
                return false;
            }

            const char* VkRequirement(int32_t feature, int32_t group, int32_t index) override
            {
                if (backend_ != Vulkan || index < 0 ||
                    (feature == FsrSr ? !upscaler_ || srDisabled_ : feature != FsrFg || !frameGeneration_ || fgDisabled_))
                    return nullptr;
                if (group == 1 && index == 0)
                    return feature == FsrSr ? "VK_KHR_compute_shader_derivatives" : VK_KHR_SWAPCHAIN_EXTENSION_NAME;
                if (group == 2)
                {
                    if (index == 0)
                        return "shaderFloat16";
                    if (index == 1 && feature == FsrFg)
                        return "timelineSemaphore";
                }
                if (group == 3 && index == 0)
                    return "subgroupSizeControl";
                return nullptr;
            }

            EtQueueRequirements VkQueues(int32_t feature) override
            {
                if (backend_ == Vulkan && feature == FsrFg && startupMode_ == Fsr2X && frameGeneration_ && !fgDisabled_)
                    return { 0, 0, 0, 1, 1 };
                return {};
            }

            void VkDevice(const EtVulkanDevice& device) override
            {
                if (backend_ != Vulkan || vk_.device || !device.device || !device.physical || !device.graphicsQueue)
                    return;
                vk_ = device;
                vkContext_ = { reinterpret_cast<::VkDevice>(device.device), reinterpret_cast<VkPhysicalDevice>(device.physical), vkGetDeviceProcAddr };
                ReadDeviceSupport(&vkContext_);
            }

            uintptr_t VkFunction(int32_t slot) override
            {
                if (backend_ != Vulkan || !vkSwapchain_)
                    return 0;
                const auto entry = LookupSwapchain(vkSwapchain_);
                switch (slot)
                {
                case 0: return reinterpret_cast<uintptr_t>(CreateVulkanSwapchain);
                case 1: return reinterpret_cast<uintptr_t>(DestroyVulkanSwapchain);
                case 2: return reinterpret_cast<uintptr_t>(entry.functions.pOutGetSwapchainImagesKHR);
                case 3: return reinterpret_cast<uintptr_t>(entry.functions.pOutAcquireNextImageKHR);
                case 4: return reinterpret_cast<uintptr_t>(entry.functions.pOutQueuePresentKHR);
                case 5: return reinterpret_cast<uintptr_t>(AcquireVulkanImage2);
                default: return 0;
                }
            }

            bool VkSwapchain(const void* info, uint64_t& swapchain) override
            {
                if (backend_ != Vulkan || !info || !CanAttach() || !VulkanQueuesReady())
                    return false;
                const auto& source = *static_cast<const VkSwapchainCreateInfoKHR*>(info);
                if (source.sType != VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR ||
                    ffxApiGetSurfaceFormatVK(source.imageFormat) == FFX_API_SURFACE_FORMAT_UNKNOWN ||
                    (source.oldSwapchain && reinterpret_cast<uint64_t>(source.oldSwapchain) != swapchain))
                    return false;
                DestroyRetiredSwapchain();
                const ::VkDevice device = vkContext_.vkDevice;
                auto vkCreate = reinterpret_cast<PFN_vkCreateSwapchainKHR>(vkGetDeviceProcAddr(device, "vkCreateSwapchainKHR"));
                auto vkDestroy = reinterpret_cast<PFN_vkDestroySwapchainKHR>(vkGetDeviceProcAddr(device, "vkDestroySwapchainKHR"));
                if (!vkCreate || !vkDestroy)
                    return false;
                auto desc = source;
                desc.oldSwapchain = VK_NULL_HANDLE;
                const auto original = reinterpret_cast<VkSwapchainKHR>(swapchain);
                if (original)
                {
                    vkDestroy(device, original, nullptr);
                    swapchain = 0;
                }
                auto version = Descriptor<ffxCreateContextDescFrameGenerationSwapChainVersionVK>(
                    FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_VERSION_VK);
                version.version = FFX_FRAMEGENERATION_SWAPCHAIN_VK_VERSION;
                auto composition = Descriptor<ffxCreateContextDescFrameGenerationSwapChainModeVK>(
                    FFX_API_CREATE_CONTEXT_DESC_TYPE_FGSWAPCHAIN_MODE_VK, &version.header);
                auto create = Descriptor<ffxCreateContextDescFrameGenerationSwapChainVK>(
                    FFX_API_CREATE_CONTEXT_DESC_TYPE_FGSWAPCHAIN_VK, &composition.header);
                VkSwapchainKHR replacement = VK_NULL_HANDLE;
                create.physicalDevice = vkContext_.vkPhysicalDevice;
                create.device = device;
                create.swapchain = &replacement;
                create.createInfo = desc;
                create.gameQueue = { reinterpret_cast<VkQueue>(vk_.graphicsQueue), vk_.graphicsFamily, nullptr };
                create.presentQueue = { reinterpret_cast<VkQueue>(vk_.ffxPresentQueue), vk_.ffxPresentFamily, nullptr };
                create.imageAcquireQueue = { reinterpret_cast<VkQueue>(vk_.ffxImageAcquireQueue), vk_.ffxImageAcquireFamily, nullptr };
                auto functions = Descriptor<ffxQueryDescSwapchainReplacementFunctionsVK>(FFX_API_QUERY_DESC_TYPE_FGSWAPCHAIN_FUNCTIONS_VK);
                if (frameGeneration_.create(&swapchainContext_, &create.header, nullptr) == FFX_API_RETURN_OK && replacement)
                {
                    if (frameGeneration_.query(&swapchainContext_, &functions.header) == FFX_API_RETURN_OK &&
                        functions.pOutCreateSwapchainFFXAPI && functions.pOutDestroySwapchainFFXAPI &&
                        functions.pOutGetSwapchainImagesKHR && functions.pOutAcquireNextImageKHR && functions.pOutQueuePresentKHR)
                    {
                        bool registered = false;
                        try
                        {
                            std::scoped_lock lock(vulkanSwapchainMutex);
                            registered = vulkanSwapchains.emplace(replacement, VulkanSwapchain{ device, desc.imageFormat, functions }).second;
                        }
                        catch (const std::bad_alloc&) {}
                        if (registered)
                        {
                            vkSwapchain_ = replacement;
                            swapchain = reinterpret_cast<uint64_t>(replacement);
                            return true;
                        }
                    }
                }

                frameGeneration_.Destroy(swapchainContext_);
                if (replacement && functions.pOutDestroySwapchainFFXAPI)
                    functions.pOutDestroySwapchainFFXAPI(device, replacement, nullptr, nullptr);
                if (original)
                {
                    VkSwapchainKHR fallback = VK_NULL_HANDLE;
                    if (vkCreate(device, &desc, nullptr, &fallback) == VK_SUCCESS)
                        swapchain = reinterpret_cast<uint64_t>(fallback);
                }
                return false;
            }

            void ReleaseSwapchain() override
            {
                mode_ = Off;
                if (!swapchainContext_)
                    return;
                DisableGeneration();
                Drain();
                frameGeneration_.Destroy(generation_.context);
                frameGeneration_.Destroy(swapchainContext_);
                if (vkSwapchain_)
                {
                    std::scoped_lock lock(vulkanSwapchainMutex);
                    if (auto it = vulkanSwapchains.find(vkSwapchain_); it != vulkanSwapchains.end())
                        it->second.released = true;
                    retiredSwapchain_ = vkSwapchain_;
                    vkSwapchain_ = VK_NULL_HANDLE;
                }
                dxSwapchain_ = nullptr;
                lastPresentCount_ = 0;
            }

            EtSupport Support(int32_t feature, int32_t mode, bool) override
            {
                if (feature == FsrSr)
                {
                    if (!upscaler_)
                        return { 0, "The AMD FSR upscaler DLL is missing or incompatible.", nullptr };
                    if (srDisabled_)
                        return { 0, "The Vulkan device was created without the required FSR upscaling features.", nullptr };
                    if (!DeviceReady())
                        return { 0, "The graphics device is not available to AMD FSR.", nullptr };
                    if (srVersions_.empty())
                        return { 0, "AMD FSR reported no compatible upscaling provider for this device.", nullptr };
                    return { 1, "", srVersion_.name };
                }
                if (feature != FsrFg)
                    return { 0, "This feature is not provided by AMD FSR.", nullptr };
                if (mode != Off && mode != Fsr2X)
                    return { 0, "AMD FSR frame generation supports the FSR 2x mode only.", nullptr };
                if (!frameGeneration_)
                    return { 0, "The AMD FSR frame-generation DLL is missing or incompatible.", nullptr };
                if (fgDisabled_)
                    return { 0, "The Vulkan device lacks the required AMD FSR frame-generation features or queues.", nullptr };
                if (!DeviceReady())
                    return { 0, "The graphics device is not available to AMD FSR.", nullptr };
                if (fgVersions_.empty() || swapchainVersions_.empty())
                    return { 0, "AMD FSR reported no compatible frame-generation and swapchain providers.", nullptr };
                if (!typedStorage_)
                    return { 0, "AMD FSR frame generation requires typed storage access to R16G16B16A16_UNORM.", nullptr };
                if (backend_ == Vulkan && startupMode_ == Fsr2X && !VulkanQueuesReady())
                    return { 0, "AMD FSR requires distinct Vulkan graphics, presentation, and image-acquire queues.", nullptr };
                return { 1, "", fgVersion_.name };
            }

            bool Size(int32_t feature, int32_t quality, uint32_t outputWidth, uint32_t outputHeight,
                uint32_t& renderWidth, uint32_t& renderHeight) override
            {
                const auto qualityMode = QualityModeFor(quality);
                if (feature != FsrSr || qualityMode == std::numeric_limits<uint32_t>::max() ||
                    !outputWidth || !outputHeight || !Support(feature, Off, false).supported)
                    return false;
                auto version = Descriptor<ffxOverrideVersion>(FFX_API_DESC_TYPE_OVERRIDE_VERSION);
                version.versionId = srOverride_;
                BackendDesc backend(dxDevice_.Get(), vkContext_, srOverride_ ? &version.header : nullptr);
                auto query = Descriptor<ffxQueryDescUpscaleGetRenderResolutionFromQualityMode>(
                    FFX_API_QUERY_DESC_TYPE_UPSCALE_GETRENDERRESOLUTIONFROMQUALITYMODE, backend.header);
                query.displayWidth = outputWidth;
                query.displayHeight = outputHeight;
                query.qualityMode = qualityMode;
                query.pOutRenderWidth = &renderWidth;
                query.pOutRenderHeight = &renderHeight;
                return upscaler_.query(nullptr, &query.header) == FFX_API_RETURN_OK && renderWidth && renderHeight &&
                    renderWidth <= outputWidth && renderHeight <= outputHeight;
            }

            bool Evaluate(uintptr_t command, const EtFrame& frame) override
            {
                const auto& p = frame.parameters;
                if (!command || frame.feature != FsrSr || !Support(FsrSr, Off, false).supported || !ValidFrame(p) ||
                    !MatchesSize(frame.color, p.renderWidth, p.renderHeight) || !MatchesSize(frame.depth, p.renderWidth, p.renderHeight) ||
                    !MatchesSize(frame.motion, p.renderWidth, p.renderHeight) || !MatchesSize(frame.output, p.outputWidth, p.outputHeight) ||
                    frame.color.resource == frame.output.resource)
                    return false;
                auto dispatch = Descriptor<ffxDispatchDescUpscale>(FFX_API_DISPATCH_DESC_TYPE_UPSCALE);
                dispatch.commandList = reinterpret_cast<void*>(command);
                dispatch.color = Resource(frame.color);
                const auto shaderDepth = ShaderDepth(backend_, frame.depth);
                dispatch.depth = Resource(shaderDepth);
                dispatch.motionVectors = Resource(frame.motion);
                dispatch.output = Resource(frame.output);
                if (!dispatch.color.resource || !ValidDepthAndMotion(dispatch.depth, dispatch.motionVectors) ||
                    !dispatch.output.resource || !(dispatch.output.description.usage & FFX_API_RESOURCE_USAGE_UAV))
                    return false;
                if (MatchesSize(frame.reactiveMask, p.renderWidth, p.renderHeight))
                    dispatch.reactive = Resource(frame.reactiveMask);
                if (MatchesSize(frame.compositionMask, p.renderWidth, p.renderHeight))
                    dispatch.transparencyAndComposition = Resource(frame.compositionMask);

                uint32_t flags = FFX_UPSCALE_ENABLE_AUTO_EXPOSURE;
                const auto colorFormat = dispatch.color.description.format;
                if (colorFormat == FFX_API_SURFACE_FORMAT_R16G16B16A16_FLOAT ||
                    colorFormat == FFX_API_SURFACE_FORMAT_R32G32B32A32_FLOAT || colorFormat == FFX_API_SURFACE_FORMAT_R11G11B10_FLOAT)
                    flags |= FFX_UPSCALE_ENABLE_HIGH_DYNAMIC_RANGE;
                if (InvertedDepth(p))
                    flags |= FFX_UPSCALE_ENABLE_DEPTH_INVERTED;
                if (!std::isfinite(p.farPlane))
                    flags |= FFX_UPSCALE_ENABLE_DEPTH_INFINITE;
                auto& view = upscaleViews_[p.viewId];
                if (!EnsureUpscaleContext(view, p, flags))
                    return false;
                dispatch.renderSize = { p.renderWidth, p.renderHeight };
                dispatch.upscaleSize = { p.outputWidth, p.outputHeight };
                dispatch.jitterOffset = { p.jitterX, p.jitterY };
                dispatch.motionVectorScale = { 1.f, 1.f };
                dispatch.frameTimeDelta = p.deltaTime * 1000.f;
                dispatch.preExposure = 1.f;
                dispatch.reset = p.reset != 0 || view.reset || p.frameId != view.frameId + 1;
                dispatch.cameraNear = p.nearPlane;
                dispatch.cameraFar = p.farPlane;
                dispatch.cameraFovAngleVertical = p.verticalFov;
                dispatch.viewSpaceToMetersFactor = 1.f;
                const ScopedDepthRead depth(backend_, command, frame.depth, shaderDepth.state);
                const bool ok = upscaler_.dispatch(&view.context, &dispatch.header) == FFX_API_RETURN_OK;
                view.reset = !ok;
                view.frameId = p.frameId;
                return ok;
            }

            bool Prepare(uintptr_t command, const EtPresentation& frame) override
            {
                const auto& p = frame.parameters;
                if (!command || frame.mode != Fsr2X || mode_ != Fsr2X || !swapchainContext_ || !ValidFrame(p) ||
                    !MatchesSize(frame.hudlessColor, p.outputWidth, p.outputHeight) || !MatchesSize(frame.depth, p.renderWidth, p.renderHeight) ||
                    !MatchesSize(frame.motion, p.renderWidth, p.renderHeight) ||
                    (frame.uiColor.resource && !MatchesSize(frame.uiColor, p.outputWidth, p.outputHeight)))
                    return RejectPreparation();
                if (backend_ == Vulkan && !(frame.hudlessColor.usage & VK_IMAGE_USAGE_TRANSFER_SRC_BIT))
                    return RejectPreparation();
                const auto hudless = Resource(frame.hudlessColor);
                const auto ui = Resource(frame.uiColor);
                auto prepare = Descriptor<ffxDispatchDescFrameGenerationPrepareV2>(FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE_V2);
                const auto shaderDepth = ShaderDepth(backend_, frame.depth);
                prepare.depth = Resource(shaderDepth);
                prepare.motionVectors = Resource(frame.motion);
                if (!hudless.resource || (frame.uiColor.resource && !ui.resource) || !ValidDepthAndMotion(prepare.depth, prepare.motionVectors) ||
                    !EnsureGenerationContext(p, hudless.description.format) || !RegisterUi(ui))
                    return RejectPreparation();

                const bool reset = p.reset != 0 || !generationEnabled_ || resetGeneration_ ||
                    p.frameId != preparedFrame_ + 1 || p.viewId != preparedView_;
                auto config = Descriptor<ffxConfigureDescFrameGeneration>(FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION);
                config.swapChain = Swapchain();
                config.frameGenerationEnabled = true;
                config.frameGenerationCallback = GenerateFrame;
                config.frameGenerationCallbackUserContext = &generation_;
                config.HUDLessColor = hudless;
                config.generationRect = { 0, 0, static_cast<int32_t>(p.outputWidth), static_cast<int32_t>(p.outputHeight) };
                config.frameID = p.frameId;
                generation_.reset.store(reset);
                generationEnabled_ = true;
                if (frameGeneration_.configure(&generation_.context, &config.header) != FFX_API_RETURN_OK)
                    return RejectPreparation();

                prepare.commandList = reinterpret_cast<void*>(command);
                prepare.frameID = p.frameId;
                prepare.renderSize = { p.renderWidth, p.renderHeight };
                prepare.jitterOffset = { p.jitterX, p.jitterY };
                prepare.motionVectorScale = { 1.f, 1.f };
                prepare.frameTimeDelta = p.deltaTime * 1000.f;
                prepare.reset = reset;
                prepare.cameraNear = p.nearPlane;
                prepare.cameraFar = p.farPlane;
                prepare.cameraFovAngleVertical = p.verticalFov;
                prepare.viewSpaceToMetersFactor = 1.f;
                SetCamera(prepare, p.view);
                const ScopedDepthRead depth(backend_, command, frame.depth, shaderDepth.state);
                if (frameGeneration_.dispatch(&generation_.context, &prepare.header) != FFX_API_RETURN_OK)
                    return RejectPreparation();
                preparedFrame_ = p.frameId;
                preparedView_ = p.viewId;
                resetGeneration_ = false;
                return true;
            }

            void SetMode(int32_t mode, bool) override
            {
                mode_ = mode == Fsr2X && swapchainContext_ && !fgDisabled_ ? Fsr2X : Off;
                if (mode_ == Off)
                    DisableGeneration();
            }

            void DisableFeature(int32_t feature) override
            {
                if (feature == FsrSr)
                    srDisabled_ = true;
                else if (feature == FsrFg)
                {
                    fgDisabled_ = true;
                    SetMode(Off, false);
                }
            }

            void Invalidate(uint32_t viewId) override
            {
                if (auto it = upscaleViews_.find(viewId); it != upscaleViews_.end())
                    it->second.reset = true;
                if (viewId == preparedView_)
                    resetGeneration_ = true;
            }

            void Drain() override
            {
                if (swapchainContext_)
                {
                    ffxDispatchDescHeader wait{ backend_ == Dx12 ? FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_WAIT_FOR_PRESENTS_DX12 :
                        FFX_API_DISPATCH_DESC_TYPE_FGSWAPCHAIN_WAIT_FOR_PRESENTS_VK, nullptr };
                    frameGeneration_.dispatch(&swapchainContext_, &wait);
                }
                if (backend_ == Dx12 && (generation_.context || !upscaleViews_.empty()))
                    WaitGameQueue();
            }

            int32_t Presented() override
            {
                uint64_t count = 0;
                uint64_t difference = 0;
                if (dxSwapchain_)
                {
                    UINT dxCount = 0;
                    if (FAILED(dxSwapchain_->GetLastPresentCount(&dxCount)))
                        return 1;
                    count = dxCount;
                    difference = dxCount - static_cast<UINT>(lastPresentCount_);
                }
                else if (vkSwapchain_)
                {
                    const auto getCount = LookupSwapchain(vkSwapchain_).functions.pOutGetLastPresentCountFFXAPI;
                    if (!getCount)
                        return 1;
                    count = getCount(vkSwapchain_);
                    difference = count >= lastPresentCount_ ? count - lastPresentCount_ : count;
                }
                else
                    return 1;
                lastPresentCount_ = count;
                return static_cast<int32_t>(std::min(difference, static_cast<uint64_t>(std::numeric_limits<int32_t>::max())));
            }

        private:
            bool DeviceReady() const { return backend_ == Dx12 ? dxFence_.Get() != nullptr : vk_.device != 0; }

            bool VulkanQueuesReady() const
            {
                return vk_.graphicsQueue && vk_.ffxPresentQueue && vk_.ffxImageAcquireQueue &&
                    vk_.graphicsQueue != vk_.ffxPresentQueue && vk_.graphicsQueue != vk_.ffxImageAcquireQueue &&
                    vk_.ffxPresentQueue != vk_.ffxImageAcquireQueue;
            }

            bool CanAttach()
            {
                return !swapchainContext_ && startupMode_ == Fsr2X && Support(FsrFg, Fsr2X, false).supported;
            }

            void DestroyRetiredSwapchain()
            {
                if (retiredSwapchain_)
                    DestroyVulkanSwapchain(vkContext_.vkDevice, retiredSwapchain_, nullptr);
                retiredSwapchain_ = VK_NULL_HANDLE;
            }

            bool WaitGameQueue()
            {
                if (backend_ == Vulkan)
                    return vk_.graphicsQueue && vkQueueWaitIdle(reinterpret_cast<VkQueue>(vk_.graphicsQueue)) == VK_SUCCESS;
                if (!dxFence_ || !dxQueue_)
                    return false;
                const uint64_t fence = ++dxFenceValue_;
                return SUCCEEDED(dxQueue_->Signal(dxFence_.Get(), fence)) &&
                    SUCCEEDED(dxFence_->SetEventOnCompletion(fence, nullptr));
            }

            void* Swapchain() const
            {
                return backend_ == Dx12 ? static_cast<void*>(dxSwapchain_) : reinterpret_cast<void*>(vkSwapchain_);
            }

            uint32_t BackbufferFormat() const
            {
                if (backend_ == Vulkan)
                    return ffxApiGetSurfaceFormatVK(LookupSwapchain(vkSwapchain_).format);
                DXGI_SWAP_CHAIN_DESC1 desc{};
                return dxSwapchain_ && SUCCEEDED(dxSwapchain_->GetDesc1(&desc)) ? ffxApiGetSurfaceFormatDX12(desc.Format) :
                    static_cast<uint32_t>(FFX_API_SURFACE_FORMAT_UNKNOWN);
            }

            const char* KeepVersionName(const char* name)
            {
                return name && *name ? versionNames_.emplace(name).first->c_str() : nullptr;
            }

            std::vector<Version> QueryVersions(const Api& api, ffxStructType_t createType, void* device)
            {
                if (!api)
                    return {};
                uint64_t count = 0;
                auto query = Descriptor<ffxQueryDescGetVersions>(FFX_API_QUERY_DESC_TYPE_GET_VERSIONS);
                query.createDescType = createType;
                query.device = device;
                query.outputCount = &count;
                if (api.query(nullptr, &query.header) != FFX_API_RETURN_OK || !count || count > 64)
                    return {};
                std::vector<uint64_t> ids(static_cast<size_t>(count));
                std::vector<const char*> names(static_cast<size_t>(count));
                query.versionIds = ids.data();
                query.versionNames = names.data();
                if (api.query(nullptr, &query.header) != FFX_API_RETURN_OK || count > ids.size())
                    return {};
                std::vector<Version> versions;
                for (size_t i = 0; i < count; ++i)
                {
                    if (ids[i] && names[i])
                        versions.push_back({ ids[i], KeepVersionName(names[i]) });
                }
                std::stable_sort(versions.begin(), versions.end(), [](const Version& a, const Version& b)
                {
                    const auto av = EffectVersion(a.id);
                    const auto bv = EffectVersion(b.id);
                    return av != bv ? av > bv : (a.id & DriverVersionBit) < (b.id & DriverVersionBit);
                });
                return versions;
            }

            Version GetVersion(const Api& api, ffxContext& context, Version fallback)
            {
                auto query = Descriptor<ffxQueryGetProviderVersion>(FFX_API_QUERY_DESC_TYPE_GET_PROVIDER_VERSION);
                if (api.query(&context, &query.header) == FFX_API_RETURN_OK && query.versionId && query.versionName)
                    return { query.versionId, KeepVersionName(query.versionName) };
                return fallback;
            }

            void ReadDeviceSupport(void* device)
            {
                if (!srDisabled_)
                {
                    srVersions_ = QueryVersions(upscaler_, FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE, device);
                    std::erase_if(srVersions_, [](const Version& v) { return EffectVersion(v.id) < FFX_UPSCALER_MAKE_VERSION(3, 1, 6); });
                }
                if (!fgDisabled_)
                {
                    fgVersions_ = QueryVersions(frameGeneration_, FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION, device);
                    std::erase_if(fgVersions_, [](const Version& v) { return EffectVersion(v.id) < FFX_FRAMEGENERATION_MAKE_VERSION(3, 1, 6); });
                    const auto swapchainType = backend_ == Dx12 ?
                        FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12 :
                        FFX_API_CREATE_CONTEXT_DESC_TYPE_FGSWAPCHAIN_VK;
                    swapchainVersions_ = QueryVersions(frameGeneration_, swapchainType, device);
                }
                if (!srVersions_.empty())
                    srVersion_ = srVersions_.front();
                if (!fgVersions_.empty())
                    fgVersion_ = fgVersions_.front();
                if (backend_ == Dx12)
                {
                    D3D12_FEATURE_DATA_FORMAT_SUPPORT format{ DXGI_FORMAT_R16G16B16A16_UNORM };
                    constexpr auto required = D3D12_FORMAT_SUPPORT2_UAV_TYPED_LOAD | D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE;
                    typedStorage_ = SUCCEEDED(dxDevice_->CheckFeatureSupport(D3D12_FEATURE_FORMAT_SUPPORT, &format, sizeof(format))) &&
                        (format.Support2 & required) == required;
                }
                else
                {
                    VkFormatProperties format{};
                    vkGetPhysicalDeviceFormatProperties(vkContext_.vkPhysicalDevice, VK_FORMAT_R16G16B16A16_UNORM, &format);
                    typedStorage_ = (format.optimalTilingFeatures & VK_FORMAT_FEATURE_STORAGE_IMAGE_BIT) != 0;
                }
            }

            FfxApiResource Resource(const EtTexture& texture) const
            {
                if (!texture.resource || !texture.width || !texture.height)
                    return {};
                if (backend_ == Dx12)
                {
                    const auto state = DxState(texture.state);
                    if (!state)
                        return {};
                    auto resource = ffxApiGetResourceDX12(reinterpret_cast<ID3D12Resource*>(texture.resource), state, 0);
                    if (resource.description.format == FFX_API_SURFACE_FORMAT_UNKNOWN)
                        return {};
                    return resource;
                }
                uint32_t state = 0;
                switch (static_cast<VkImageLayout>(texture.state))
                {
                case VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL: state = FFX_API_RESOURCE_STATE_PIXEL_COMPUTE_READ; break;
                case VK_IMAGE_LAYOUT_GENERAL: state = FFX_API_RESOURCE_STATE_UNORDERED_ACCESS; break;
                case VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL: state = FFX_API_RESOURCE_STATE_COPY_SRC; break;
                case VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL: state = FFX_API_RESOURCE_STATE_COPY_DEST; break;
                case VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL: state = FFX_API_RESOURCE_STATE_RENDER_TARGET; break;
                case VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL: state = FFX_API_RESOURCE_STATE_DEPTH_ATTACHMENT; break;
                case VK_IMAGE_LAYOUT_PRESENT_SRC_KHR: state = FFX_API_RESOURCE_STATE_PRESENT; break;
                default: return {};
                }
                const auto format = ffxApiGetSurfaceFormatVK(static_cast<VkFormat>(texture.format));
                if (format == FFX_API_SURFACE_FORMAT_UNKNOWN)
                    return {};
                VkImageCreateInfo image{};
                image.imageType = VK_IMAGE_TYPE_2D;
                image.format = static_cast<VkFormat>(texture.format);
                image.extent = { texture.width, texture.height, 1 };
                image.mipLevels = 1;
                image.arrayLayers = 1;
                image.usage = texture.usage;
                const auto resource = reinterpret_cast<VkImage>(texture.resource);
                uint32_t usage = image.usage & VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT ? FFX_API_RESOURCE_USAGE_RENDERTARGET : 0;
                return ffxApiGetResourceVK(reinterpret_cast<void*>(resource), ffxApiGetImageResourceDescriptionVK(resource, image, usage), state);
            }

            static bool ValidDepthAndMotion(const FfxApiResource& depth, const FfxApiResource& motion)
            {
                return depth.resource && motion.resource && motion.description.format == FFX_API_SURFACE_FORMAT_R16G16_FLOAT;
            }

            bool CreateEffect(const Api& api, ffxContext& context, ffxApiHeader& desc, ffxApiHeader& versionDesc,
                const std::vector<Version>& versions, uint64_t& preferredOverride, Version& selected, ffxApiHeader* extra = nullptr)
            {
                if (versions.empty())
                    return false;
                auto overrideVersion = Descriptor<ffxOverrideVersion>(FFX_API_DESC_TYPE_OVERRIDE_VERSION);
                BackendDesc backend(dxDevice_.Get(), vkContext_, &versionDesc);
                desc.pNext = backend.header;
                const auto create = [&](Version candidate, bool pin)
                {
                    overrideVersion.versionId = candidate.id;
                    auto* next = pin ? &overrideVersion.header : nullptr;
                    versionDesc.pNext = extra ? extra : next;
                    if (extra)
                        extra->pNext = next;
                    if (api.create(&context, &desc, nullptr) != FFX_API_RETURN_OK || !context)
                    {
                        api.Destroy(context);
                        return false;
                    }
                    preferredOverride = pin ? candidate.id : 0;
                    selected = GetVersion(api, context, candidate);
                    return true;
                };
                if (!preferredOverride && create(versions.front(), false))
                    return true;
                for (const auto& candidate : versions)
                {
                    if ((!preferredOverride || candidate.id == preferredOverride) && create(candidate, true))
                        return true;
                }
                return false;
            }

            bool EnsureUpscaleContext(UpscaleView& view, const EtFrameParameters& p, uint32_t flags)
            {
                if (view.context && view.renderWidth == p.renderWidth && view.renderHeight == p.renderHeight &&
                    view.outputWidth == p.outputWidth && view.outputHeight == p.outputHeight && view.flags == flags &&
                    (!srOverride_ || view.version == srOverride_))
                    return true;
                if (view.context && !WaitGameQueue())
                    return false;
                upscaler_.Destroy(view.context);
                auto version = Descriptor<ffxCreateContextDescUpscaleVersion>(FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE_VERSION);
                version.version = FFX_UPSCALER_VERSION;
                auto create = Descriptor<ffxCreateContextDescUpscale>(FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE);
                create.flags = flags;
                create.maxRenderSize = { p.renderWidth, p.renderHeight };
                create.maxUpscaleSize = { p.outputWidth, p.outputHeight };
                if (!CreateEffect(upscaler_, view.context, create.header, version.header, srVersions_, srOverride_, srVersion_))
                    return false;
                view = { view.context, p.renderWidth, p.renderHeight, p.outputWidth, p.outputHeight, flags, 0, srVersion_.id, true };
                return true;
            }

            bool EnsureGenerationContext(const EtFrameParameters& p, uint32_t hudlessFormat)
            {
                const auto backbufferFormat = BackbufferFormat();
                if (backbufferFormat == FFX_API_SURFACE_FORMAT_UNKNOWN)
                    return false;
                uint32_t flags = 0;
                if (InvertedDepth(p))
                    flags |= FFX_FRAMEGENERATION_ENABLE_DEPTH_INVERTED;
                if (!std::isfinite(p.farPlane))
                    flags |= FFX_FRAMEGENERATION_ENABLE_DEPTH_INFINITE;
                if (backbufferFormat == FFX_API_SURFACE_FORMAT_R16G16B16A16_FLOAT || backbufferFormat == FFX_API_SURFACE_FORMAT_R10G10B10A2_UNORM)
                    flags |= FFX_FRAMEGENERATION_ENABLE_HIGH_DYNAMIC_RANGE;
                if (generation_.context && fgWidth_ == p.outputWidth && fgHeight_ == p.outputHeight && fgFlags_ == flags &&
                    fgBackbufferFormat_ == backbufferFormat && fgHudlessFormat_ == hudlessFormat)
                    return true;
                if (generation_.context)
                {
                    DisableGeneration();
                    Drain();
                    frameGeneration_.Destroy(generation_.context);
                }
                auto version = Descriptor<ffxCreateContextDescFrameGenerationVersion>(FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_VERSION);
                version.version = FFX_FRAMEGENERATION_VERSION;
                auto hudless = Descriptor<ffxCreateContextDescFrameGenerationHudless>(FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_HUDLESS);
                hudless.hudlessBackBufferFormat = hudlessFormat;
                auto create = Descriptor<ffxCreateContextDescFrameGeneration>(FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION);
                create.flags = flags;
                create.displaySize = { p.outputWidth, p.outputHeight };
                create.maxRenderSize = create.displaySize;
                create.backBufferFormat = backbufferFormat;
                if (!CreateEffect(frameGeneration_, generation_.context, create.header, version.header, fgVersions_, fgOverride_, fgVersion_, &hudless.header))
                    return false;
                generation_.dispatch = frameGeneration_.dispatch;
                fgWidth_ = p.outputWidth;
                fgHeight_ = p.outputHeight;
                fgFlags_ = flags;
                fgBackbufferFormat_ = backbufferFormat;
                fgHudlessFormat_ = hudlessFormat;
                resetGeneration_ = true;
                return true;
            }

            bool RegisterUi(FfxApiResource resource)
            {
                if (!swapchainContext_)
                    return false;
                uint32_t flags = resource.resource ? FFX_FRAMEGENERATION_UI_COMPOSITION_FLAG_USE_PREMUL_ALPHA : 0;
                if (resource.resource && backend_ == Dx12)
                    flags |= FFX_FRAMEGENERATION_UI_COMPOSITION_FLAG_ENABLE_INTERNAL_UI_DOUBLE_BUFFERING;
                ffxReturnCode_t result;
                if (backend_ == Dx12)
                {
                    auto desc = Descriptor<ffxConfigureDescFrameGenerationSwapChainRegisterUiResourceDX12>(
                        FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_REGISTERUIRESOURCE_DX12);
                    desc.uiResource = resource;
                    desc.flags = flags;
                    result = frameGeneration_.configure(&swapchainContext_, &desc.header);
                }
                else
                {
                    auto desc = Descriptor<ffxConfigureDescFrameGenerationSwapChainRegisterUiResourceVK>(
                        FFX_API_CONFIGURE_DESC_TYPE_FGSWAPCHAIN_REGISTERUIRESOURCE_VK);
                    desc.uiResource = resource;
                    desc.flags = flags;
                    result = frameGeneration_.configure(&swapchainContext_, &desc.header);
                }
                if (result != FFX_API_RETURN_OK)
                    return false;
                uiRegistered_ = resource.resource != nullptr;
                return true;
            }

            void DisableGeneration()
            {
                if (generationEnabled_ && generation_.context && swapchainContext_)
                {
                    auto config = Descriptor<ffxConfigureDescFrameGeneration>(FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION);
                    config.swapChain = Swapchain();
                    config.frameID = preparedFrame_;
                    frameGeneration_.configure(&generation_.context, &config.header);
                }
                if (uiRegistered_)
                    RegisterUi({});
                generationEnabled_ = false;
                resetGeneration_ = true;
            }

            bool RejectPreparation()
            {
                DisableGeneration();
                return false;
            }

            uint32_t backend_;
            int32_t startupMode_;
            int32_t mode_ = Off;
            Api upscaler_, frameGeneration_;
            std::set<std::string> versionNames_;
            std::vector<Version> srVersions_, fgVersions_, swapchainVersions_;
            Version srVersion_, fgVersion_;
            uint64_t srOverride_ = 0, fgOverride_ = 0;
            bool srDisabled_ = false, fgDisabled_ = false, typedStorage_ = false;
            ComPtr<ID3D12Device> dxDevice_;
            ComPtr<ID3D12CommandQueue> dxQueue_;
            ComPtr<ID3D12Fence> dxFence_;
            uint64_t dxFenceValue_ = 0;
            IDXGISwapChain4* dxSwapchain_ = nullptr;
            EtVulkanDevice vk_{};
            VkDeviceContext vkContext_{};
            VkSwapchainKHR vkSwapchain_ = VK_NULL_HANDLE, retiredSwapchain_ = VK_NULL_HANDLE;
            ffxContext swapchainContext_ = nullptr;
            std::map<uint32_t, UpscaleView> upscaleViews_;
            GenerationState generation_;
            uint32_t fgWidth_ = 0, fgHeight_ = 0, fgFlags_ = 0, fgBackbufferFormat_ = 0, fgHudlessFormat_ = 0;
            uint64_t preparedFrame_ = 0, lastPresentCount_ = 0;
            uint32_t preparedView_ = 0;
            bool generationEnabled_ = false, resetGeneration_ = true, uiRegistered_ = false;
        };
    }

    std::unique_ptr<Provider> CreateFidelityFx(const std::filesystem::path& directory, uint32_t backend, int32_t startupMode)
    {
        if (backend != Dx12 && backend != Vulkan)
            return {};
        auto provider = std::make_unique<FidelityFxProvider>(directory, backend, startupMode);
        if (!provider->Available())
            return {};
        return provider;
    }
}

#endif
