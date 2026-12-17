using System.Runtime.InteropServices;
using Engine.Animation;
using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Tests.Rendering;

internal sealed class SceneFixture : IDisposable
{
    private readonly List<Mesh> _meshes = [];
    public TestDevice Device { get; }
    public MaterialDefaultTextures Defaults { get; }
    public RayTracingScene Scene { get; }

    public SceneFixture(bool mapped = false, bool dynamicGeometry = true)
    {
        Device = new TestDevice(mapped);
        Defaults = MaterialDefaultTextures.Create(Device);
        Scene = new RayTracingScene(Device, 2, Defaults, 24) { DynamicGeometryEnabled = dynamicGeometry };
    }

    public RenderItem CreateItem(int vertexCount = 3)
    {
        Vertex[] vertices = Enumerable.Range(0, vertexCount).Select(index => new Vertex
        {
            Position = new Vector3(index % 2, index / 2, 0f), Normal = new Vector3(0f, 0f, 1f),
            Tangent = new Vector4(1f, 0f, 0f, 1f), UV = new Vector2(index % 2, index / 2),
        }).ToArray();
        Mesh mesh = new(Device, vertices, [0u, 1u, 2u], "CacheTest");
        _meshes.Add(mesh);
        return new RenderItem { Mesh = mesh, Material = new Material() };
    }

    public (RenderItem Item, Mesh Source, Mesh Proxy) CreateProxyItem()
    {
        Vertex[] vertices = Enumerable.Range(0, 6).Select(index => new Vertex
        {
            Position = new Vector3(index % 2, index / 2, 0f), Normal = new Vector3(0f, 0f, 1f),
            Tangent = new Vector4(1f, 0f, 0f, 1f), UV = new Vector2(index % 2, index / 2),
        }).ToArray();
        Mesh source = new(Device, vertices, [0u, 1u, 2u, 3u, 4u, 5u], "ProxySource");
        Mesh proxy = new(Device, vertices, [0u, 1u, 2u], "Proxy");
        _meshes.Add(source);
        _meshes.Add(proxy);
        return (new RenderItem { Mesh = source, Material = new Material() }, source, proxy);
    }

    public RenderItem CreateSkinnedItem(int vertexCount = 3)
    {
        Vertex[] vertices = Enumerable.Range(0, vertexCount).Select(index => new Vertex
        {
            Position = new Vector3(index % 2, index / 2, 0f), Normal = new Vector3(0f, 0f, 1f),
            Tangent = new Vector4(1f, 0f, 0f, 1f), UV = new Vector2(index % 2, index / 2),
        }).ToArray();
        SkinnedVertexSource[] source = Mesh.PackSkinningSource(vertices, SkinWeights.BindSingle(vertexCount, 1));
        Mesh mesh = new(Device, vertices, [0u, 1u, 2u], source, "SkinnedCacheTest");
        _meshes.Add(mesh);
        return new RenderItem { Mesh = mesh, Material = new Material() };
    }

    public RayTracingSurfaceData Surface(int slot, int index = 0) =>
        MemoryMarshal.Read<RayTracingSurfaceData>(Device.Data(Scene.GetFrame(slot).Surfaces!).AsSpan(index * Marshal.SizeOf<RayTracingSurfaceData>()));

    public void Dispose()
    {
        Scene.Dispose();
        foreach (Mesh mesh in _meshes)
            mesh.Dispose();
        Defaults.Dispose();
        Device.Dispose();
    }
}

internal sealed class TestDevice(bool mapped) : IDevice
{
    private readonly NullDevice _inner = new();
    private readonly List<TestBuffer> _buffers = [];
    private ulong _address = 4096;
    public IReadOnlyList<NullBufferUpload> Uploads => _inner.BufferUploads;
    public readonly List<(ITexture Texture, uint X, uint Y, uint Width, uint Height, byte[] Data)> TextureRegions = [];
    public int CopiedSubresources;
    public int MapCalls => _buffers.Sum(buffer => buffer.MapCalls);
    public int UnmapCalls => _buffers.Sum(buffer => buffer.UnmapCalls);
    public List<(IAccelerationStructure Structure, bool Update, AccelerationStructureBuildDescription Description)> SubmittedBuilds { get; } = [];
    public string Name => _inner.Name;
    public FeatureInfo Features { get; } = new()
    {
        DeviceName = "Null RT", VendorName = "Engine", ApiVersion = "Null 1.0",
        DedicatedVideoMemory = 0, SupportsCompute = false, SupportsMeshShaders = false,
        SupportsAccelerationStructures = true, SupportsRayTracing = true,
        RayTracing = new RayTracingLimits { MinScratchAlignment = 256 },
    };
    public IMemoryAllocator MemoryAllocator => _inner.MemoryAllocator;
    public int Writes(IBuffer buffer) => Uploads.Count(upload => ReferenceEquals(upload.Buffer, buffer)) + ((TestBuffer)buffer).UnmapCalls;
    public byte[] Data(IBuffer buffer) => ((TestBuffer)buffer).Mapped != IntPtr.Zero
        ? ((TestBuffer)buffer).Read()
        : Uploads.Last(upload => ReferenceEquals(upload.Buffer, buffer)).Data;
    public IBuffer CreateBuffer(in BufferDescription description)
    {
        TestBuffer buffer = new(description, _address += 4096, mapped);
        _buffers.Add(buffer);
        return buffer;
    }
    public AccelerationStructureBuildSizes GetAccelerationStructureBuildSizes(AccelerationStructureBuildDescription description) => new(256, 256, 256);
    public IAccelerationStructure CreateAccelerationStructure(AccelerationStructureType type, ulong size) => new TestStructure(type, size, _address += 4096);
    public ITexture CreateTexture(in TextureDescription description) => _inner.CreateTexture(description);
    public ITextureView CreateTextureView(ITexture texture, TextureViewType type) => _inner.CreateTextureView(texture, type);
    public ITextureView CreateTextureView(ITexture texture, in TextureViewDescription description) => _inner.CreateTextureView(texture, description);
    public ISampler CreateSampler(in SamplerDescription description) => _inner.CreateSampler(description);
    public IShaderProgram CreateShaderProgram(in ShaderProgramDescription description) => _inner.CreateShaderProgram(description);
    public IGraphicsPipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description) => _inner.CreateGraphicsPipeline(description);
    public IComputePipeline CreateComputePipeline(in ComputePipelineDescription description) => _inner.CreateComputePipeline(description);
    public ICommandBuffer CreateCommandBuffer() => new RecordingCommandBuffer();
    public void UploadBufferData(IBuffer buffer, ReadOnlySpan<byte> data, ulong bufferOffset = 0) => _inner.UploadBufferData(buffer, data, bufferOffset);
    public void UploadTextureData(ITexture texture, ReadOnlySpan<byte> data) => _inner.UploadTextureData(texture, data);
    public void UploadTextureSubresources(ITexture texture, ReadOnlySpan<TextureSubresourceData> subresources) => _inner.UploadTextureSubresources(texture, subresources);
    public void UploadTextureRegion(ITexture texture, uint mip, uint layer, uint x, uint y, uint width, uint height, ReadOnlySpan<byte> data)
    {
        _inner.UploadTextureRegion(texture, mip, layer, x, y, width, height, data);
        TextureRegions.Add((texture, x, y, width, height, data.ToArray()));
    }
    public void FlushUploads() => _inner.FlushUploads();
    public void Submit(ICommandBuffer commandBuffer)
    {
        CopiedSubresources += ((RecordingCommandBuffer)commandBuffer).CopiedSubresources;
        foreach (var build in ((RecordingCommandBuffer)commandBuffer).Builds)
        {
            build.Structure.IsBuilt = true;
            SubmittedBuilds.Add((build.Structure, build.Update, build.Description));
        }
    }
    public void WaitIdle() => _inner.WaitIdle();
    public void Dispose()
    {
        foreach (TestBuffer buffer in _buffers)
            buffer.Dispose();
        _inner.Dispose();
    }
}

internal sealed class TestBuffer : IBuffer
{
    public ulong Size { get; }
    public BufferUsage Usage { get; }
    public MemoryUsage Memory { get; }
    public ulong DeviceAddress { get; }
    public IntPtr Mapped { get; private set; }
    public int MapCalls { get; private set; }
    public int UnmapCalls { get; private set; }
    public TestBuffer(in BufferDescription description, ulong address, bool mapped)
    {
        Size = description.Size;
        Usage = description.Usage;
        Memory = description.Memory;
        DeviceAddress = address;
        if (mapped && Memory == MemoryUsage.CpuToGpu)
            Mapped = Marshal.AllocHGlobal(checked((int)Size));
    }
    public IntPtr Map()
    {
        MapCalls++;
        return Mapped;
    }
    public void Unmap() => UnmapCalls++;
    public byte[] Read()
    {
        byte[] data = new byte[checked((int)Size)];
        Marshal.Copy(Mapped, data, 0, data.Length);
        return data;
    }
    public void Dispose()
    {
        if (Mapped == IntPtr.Zero)
            return;
        Marshal.FreeHGlobal(Mapped);
        Mapped = IntPtr.Zero;
    }
}

internal sealed class TestStructure(AccelerationStructureType type, ulong size, ulong address) : IAccelerationStructure
{
    public AccelerationStructureType Type => type;
    public ulong Size => size;
    public ulong DeviceAddress => address;
    public bool IsBuilt { get; set; }
    public void Dispose() { }
}

internal sealed class RecordingCommandBuffer : ICommandBuffer
{
    private readonly NullCommandBuffer _inner = new();
    public int CopiedSubresources;
    public void CopyImageSubresource(ITexture source, uint sourceMip, uint sourceLayer, ITexture destination, uint destinationMip, uint destinationLayer)
    {
        _inner.CopyImageSubresource(source, sourceMip, sourceLayer, destination, destinationMip, destinationLayer);
        CopiedSubresources++;
    }
    public List<(TestStructure Structure, bool Update, ulong ScratchOffset, AccelerationStructureBuildDescription Description)> Builds { get; } = [];
    public List<(PipelineStages SourceStages, ResourceAccess SourceAccess, PipelineStages DestinationStages, ResourceAccess DestinationAccess)> Barriers { get; } = [];
    public void BuildAccelerationStructure(IAccelerationStructure destination, AccelerationStructureBuildDescription description, IBuffer scratch, ulong scratchOffset = 0, bool update = false) => Builds.Add(((TestStructure)destination, update, scratchOffset, description));
    public void MemoryBarrier(PipelineStages sourceStages, ResourceAccess sourceAccess, PipelineStages destinationStages, ResourceAccess destinationAccess) => Barriers.Add((sourceStages, sourceAccess, destinationStages, destinationAccess));
    public void Begin() => _inner.Begin();
    public void End() => _inner.End();
    public void BeginRendering(in RenderPassInfo info) => _inner.BeginRendering(info);
    public void EndRendering() => _inner.EndRendering();
    public void BeginTimestamp(string name) => _inner.BeginTimestamp(name);
    public void EndTimestamp() => _inner.EndTimestamp();
    public void SetViewport(in Viewport viewport) => _inner.SetViewport(viewport);
    public void SetScissor(in Rect scissor) => _inner.SetScissor(scissor);
    public void BindGraphicsPipeline(IGraphicsPipeline pipeline) => _inner.BindGraphicsPipeline(pipeline);
    public void BindComputePipeline(IComputePipeline pipeline) => _inner.BindComputePipeline(pipeline);
    public void BindDescriptorSet(IDescriptorSet set, uint setIndex, ReadOnlySpan<uint> dynamicOffsets = default) => _inner.BindDescriptorSet(set, setIndex, dynamicOffsets);
    public void BindVertexBuffer(uint slot, IBuffer buffer, ulong offset = 0) => _inner.BindVertexBuffer(slot, buffer, offset);
    public void BindIndexBuffer(IBuffer buffer, IndexType indexType) => _inner.BindIndexBuffer(buffer, indexType);
    public void PushConstants(ReadOnlySpan<byte> data, ShaderStages stages, uint offset = 0) => _inner.PushConstants(data, stages, offset);
    public void Draw(uint vertexCount, uint instanceCount = 1, uint firstVertex = 0, uint firstInstance = 0) => _inner.Draw(vertexCount, instanceCount, firstVertex, firstInstance);
    public void DrawIndexed(uint indexCount, uint instanceCount = 1, uint firstIndex = 0, int vertexOffset = 0, uint firstInstance = 0) => _inner.DrawIndexed(indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
    public void Dispatch(uint groupCountX, uint groupCountY = 1, uint groupCountZ = 1) => _inner.Dispatch(groupCountX, groupCountY, groupCountZ);
    public void CopyBufferToBuffer(IBuffer source, IBuffer destination, ulong size, ulong sourceOffset = 0, ulong destinationOffset = 0) => _inner.CopyBufferToBuffer(source, destination, size, sourceOffset, destinationOffset);
    public void CopyBufferToImage(IBuffer source, ITexture destination, ulong sourceOffset = 0) => _inner.CopyBufferToImage(source, destination, sourceOffset);
    public void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout) => _inner.ImageBarrier(texture, oldLayout, newLayout);
    public void ImageBarrier(ITexture texture, ImageLayout oldLayout, ImageLayout newLayout, PipelineStages sourceStages, ResourceAccess sourceAccess, PipelineStages destinationStages, ResourceAccess destinationAccess, TextureSubresourceRange subresources = default) => _inner.ImageBarrier(texture, oldLayout, newLayout, sourceStages, sourceAccess, destinationStages, destinationAccess, subresources);
    public void CopyImage(ITexture source, ImageLayout sourceLayout, ITexture destination, ImageLayout destinationLayout) => _inner.CopyImage(source, sourceLayout, destination, destinationLayout);
    public void BufferBarrier(IBuffer buffer, ulong size, ulong offset = 0) => _inner.BufferBarrier(buffer, size, offset);
    public void BufferBarrier(IBuffer buffer, ulong size, PipelineStages sourceStages, ResourceAccess sourceAccess, PipelineStages destinationStages, ResourceAccess destinationAccess, ulong offset = 0) => _inner.BufferBarrier(buffer, size, sourceStages, sourceAccess, destinationStages, destinationAccess, offset);
    public void Dispose() => _inner.Dispose();
}
