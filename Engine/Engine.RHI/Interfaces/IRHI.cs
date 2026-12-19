using Engine.Mathematics;
using Engine.Platform;

namespace Engine.RHI;

public enum FrameStatus
{
    Ready,
    Skipped,
}

public interface IRHI : IDisposable
{
    string Name { get; }

    GraphicsBackend Backend { get; }

    IDevice Device { get; }

    ISwapchain Swapchain { get; }

    ITemporalGraphics? Temporal => null;

    uint CurrentImageIndex { get; }

    uint CurrentFrameSlot { get; }

    uint FramesInFlight { get; }

    bool SupportsGpuTimestamps { get; }

    GpuFrameTiming? LatestGpuFrameTiming { get; }

    void Initialize(RHIConfiguration configuration, NativeWindowDescription? window);

    bool NonBlockingFrames { get => false; set { } }

    FrameStatus BeginFrame();

    void ClearFramebuffer(ICommandBuffer commandBuffer, in Vector4 color);

    void EndFrame(ICommandBuffer? commandBuffer);

    bool? LastFramePresented => null;

    bool VSync { get; set; }

    byte[]? ReadSwapchainPixels();

    ICommandBuffer GetFrameCommandBuffer();

    byte[]? ReadAllSwapchainPixels();

    uint SwapchainImageCount { get; }

    byte[]? ReadTexturePixels(ITexture texture, ImageLayout currentLayout);

    void WaitIdle();

    void Retire(IDisposable resource) => GpuResourceRetirementScheduler.Retire(this, resource);

    int DrainRetired() => GpuResourceRetirementScheduler.Drain(this);

    int DrainAllRetired() => GpuResourceRetirementScheduler.DrainAll(this);
}
