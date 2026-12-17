using Engine.Mathematics;

namespace Engine.RHI;

public interface ICommandBuffer : IDisposable
{
    void Begin();

    void End();

    void BeginRendering(in RenderPassInfo info);

    void EndRendering();

    void BeginTimestamp(string name);

    void EndTimestamp();

    void SetViewport(in Viewport viewport);

    void SetScissor(in Rect scissor);

    void BindGraphicsPipeline(IGraphicsPipeline pipeline);

    void BindComputePipeline(IComputePipeline pipeline);

    void BindRayTracingPipeline(IRayTracingPipeline pipeline) =>
        throw new NotSupportedException("Ray tracing pipelines are unavailable.");

    void BuildAccelerationStructure(IAccelerationStructure destination, AccelerationStructureBuildDescription description,
        IBuffer scratch, ulong scratchOffset = 0, bool update = false) =>
        throw new NotSupportedException("Acceleration structure builds are unavailable.");

    void TraceRays(ShaderBindingTable table, uint width, uint height = 1, uint depth = 1) =>
        throw new NotSupportedException("Ray tracing dispatch is unavailable.");

    void MemoryBarrier(PipelineStages sourceStages, ResourceAccess sourceAccess,
        PipelineStages destinationStages, ResourceAccess destinationAccess) =>
        throw new NotSupportedException("Global memory barriers are unavailable.");

    void BindDescriptorSet(IDescriptorSet set, uint setIndex, ReadOnlySpan<uint> dynamicOffsets = default);

    void BindVertexBuffer(uint slot, IBuffer buffer, ulong offset = 0);

    void BindIndexBuffer(IBuffer buffer, IndexType indexType);

    void PushConstants(ReadOnlySpan<byte> data, ShaderStages stages, uint offset = 0);

    void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0);

    void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0);

    void Dispatch(uint groupCountX, uint groupCountY = 1, uint groupCountZ = 1);

    void DrawIndirect(IBuffer arguments, ulong offset = 0, uint drawCount = 1) =>
        throw new NotSupportedException("Indirect draws are unavailable.");

    void DrawIndexedIndirect(
        IBuffer arguments,
        ulong offset = 0,
        uint drawCount = 1,
        IBuffer? countBuffer = null,
        ulong countOffset = 0) =>
        throw new NotSupportedException("Indirect draws are unavailable.");

    void DispatchIndirect(IBuffer arguments, ulong offset = 0) =>
        throw new NotSupportedException("Indirect dispatches are unavailable.");

    void CopyBufferToBuffer(IBuffer source, IBuffer destination, ulong size, ulong sourceOffset = 0, ulong destinationOffset = 0);

    void CopyBufferToImage(IBuffer source, ITexture destination, ulong sourceOffset = 0);

    void CopyBufferToImage(IBuffer source, ITexture destination, ulong sourceOffset, int x, int y, uint width, uint height) =>
        throw new NotSupportedException("Partial buffer-to-image copies are unavailable.");

    void SetStencilReference(uint reference) =>
        throw new NotSupportedException("Dynamic stencil references are unavailable.");

    void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout);

    void ImageBarrier(
        ITexture texture,
        ImageLayout oldLayout,
        ImageLayout newLayout,
        PipelineStages sourceStages,
        ResourceAccess sourceAccess,
        PipelineStages destinationStages,
        ResourceAccess destinationAccess,
        TextureSubresourceRange subresources = default);

    void CopyImage(ITexture source, ImageLayout sourceLayout, ITexture destination, ImageLayout destinationLayout);

    void CopyImageSubresource(ITexture source, uint sourceMip, uint sourceLayer, ITexture destination, uint destinationMip, uint destinationLayer) =>
        throw new NotSupportedException("Texture subresource copies are unavailable.");

    void BufferBarrier(IBuffer buffer, ulong size, ulong offset = 0);

    void BufferBarrier(
        IBuffer buffer,
        ulong size,
        PipelineStages sourceStages,
        ResourceAccess sourceAccess,
        PipelineStages destinationStages,
        ResourceAccess destinationAccess,
        ulong offset = 0);
}

public readonly record struct ColorAttachmentInfo
{
    public required ITexture Texture { get; init; }
    public AttachmentLoadOp LoadOp { get; init; }
    public AttachmentStoreOp StoreOp { get; init; }
    public Vector4 ClearColor { get; init; }
    public ITexture? ResolveTexture { get; init; }
}

public readonly record struct DepthAttachmentInfo
{
    public required ITexture Texture { get; init; }
    public AttachmentLoadOp LoadOp { get; init; }
    public AttachmentStoreOp StoreOp { get; init; }
    public float ClearDepth { get; init; }
    public uint ClearStencil { get; init; }
    public ITexture? ResolveTexture { get; init; }
    public ImageLayout Layout { get; init; }
}

public readonly record struct RenderPassInfo
{
    public required ColorAttachmentInfo[] ColorAttachments { get; init; }
    public DepthAttachmentInfo? DepthAttachment { get; init; }
    public required Rect RenderArea { get; init; }
}
