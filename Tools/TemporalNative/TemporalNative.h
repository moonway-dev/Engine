#pragma once

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <memory>

namespace temporal
{
    enum Backend : uint32_t { Dx12 = 1, Vulkan = 2 };
    enum Feature : int32_t { DlssSr, FsrSr, DlssFg, FsrFg, DlssRr };
    enum Quality : int32_t { QualityMode, Balanced, Performance, UltraPerformance, NativeAA };
    enum Mode : int32_t { Off, Dlss2X, Fsr2X, Dlss3X, Dlss4X, DlssDynamic, Dlss5X, Dlss6X };

    struct EtTexture
    {
        uintptr_t resource, view;
        uint32_t format, width, height, usage, state;
    };

    struct EtFrameParameters
    {
        uint32_t renderWidth, renderHeight, outputWidth, outputHeight;
        float view[16], projection[16], previousView[16], previousProjection[16];
        float jitterX, jitterY, exposure, nearPlane, farPlane, verticalFov, deltaTime;
        uint32_t reset;
        uint64_t frameId;
        uint32_t viewId;
    };

    struct EtFrame
    {
        EtFrameParameters parameters;
        int32_t feature, quality;
        EtTexture color, depth, motion, output;
        EtTexture reactiveMask, compositionMask;
        EtTexture diffuseAlbedo, specularAlbedo, normalRoughness, specularHitDistance;
    };

    struct EtPresentation
    {
        EtFrameParameters parameters;
        int32_t mode;
        EtTexture hudlessColor, depth, motion, uiColor;
    };

    struct EtVulkanDevice
    {
        uintptr_t instance, physical, device, graphicsQueue, presentQueue, computeQueue, opticalFlowQueue;
        uint32_t graphicsFamily, presentFamily, computeFamily, opticalFlowFamily;
        uint32_t graphicsIndex, presentIndex, computeIndex, opticalFlowIndex;
        uint32_t streamlineGraphicsFamily, streamlineComputeFamily, streamlineGraphicsIndex, streamlineComputeIndex;
        uintptr_t ffxPresentQueue, ffxImageAcquireQueue;
        uint32_t ffxPresentFamily, ffxImageAcquireFamily, ffxPresentIndex, ffxImageAcquireIndex;
    };

    struct EtQueueRequirements { uint32_t graphics, compute, opticalFlow, present, imageAcquire; };
    struct EtSupport { int32_t supported; const char* reason; const char* implementation; };

    static_assert(sizeof(EtTexture) == 40);
    static_assert(sizeof(EtFrameParameters) == 320);
    static_assert(offsetof(EtFrame, color) == 328);
    static_assert(offsetof(EtPresentation, hudlessColor) == 328);
    static_assert(sizeof(EtVulkanDevice) == 136);
    static_assert(sizeof(EtQueueRequirements) == 20);

    class Provider
    {
    public:
        virtual ~Provider() = default;
        virtual uintptr_t DxDeviceInterface(uintptr_t device) { return device; }
        virtual uintptr_t DxQueueInterface(uintptr_t queue) { return queue; }
        virtual void DxDevice(uintptr_t, uintptr_t, uint64_t) {}
        virtual uintptr_t DxFactory(uintptr_t factory) { return factory; }
        virtual bool DxSwapchain(uintptr_t, uintptr_t, uintptr_t&) { return false; }
        virtual const char* VkRequirement(int32_t, int32_t, int32_t) { return nullptr; }
        virtual EtQueueRequirements VkQueues(int32_t) { return {}; }
        virtual void DisableFeature(int32_t) {}
        virtual void VkDevice(const EtVulkanDevice&) {}
        virtual uintptr_t VkFunction(int32_t) { return 0; }
        virtual bool VkSwapchain(const void*, uint64_t&) { return false; }
        virtual void ReleaseSwapchain() {}
        virtual EtSupport Support(int32_t feature, int32_t mode, bool vsync) = 0;
        virtual bool Size(int32_t feature, int32_t quality, uint32_t outputWidth, uint32_t outputHeight,
            uint32_t& renderWidth, uint32_t& renderHeight) = 0;
        virtual bool Evaluate(uintptr_t command, const EtFrame& frame) = 0;
        virtual bool Prepare(uintptr_t command, const EtPresentation& frame) = 0;
        virtual void SetMode(int32_t, bool) {}
        virtual void Invalidate(uint32_t) {}
        virtual void Drain() {}
        virtual void Marker(int32_t, uint64_t) {}
        virtual int32_t Presented() { return 1; }
    };

    std::unique_ptr<Provider> CreateStreamline(const std::filesystem::path& directory, uint32_t backend, int32_t startupMode);
    std::unique_ptr<Provider> CreateFidelityFx(const std::filesystem::path& directory, uint32_t backend, int32_t startupMode);
}
