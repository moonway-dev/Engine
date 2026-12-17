using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainWeightMapTests
{
    [Fact]
    public void InitialUploadPacksAllLayersIntoArrayGroups()
    {
        TerrainData data = new(3, 3);
        data.ResizeLayers(6);
        data.SetAlphamaps(1, 1, new float[,,] { { { 0f, 0.1f, 0.2f, 0.15f, 0.25f, 0.3f } } });
        RecordingDevice device = new();
        using TerrainWeightMap map = new(device, data, 3);

        map.Update();

        Assert.Equal(2, device.Uploads.Count);
        Assert.Equal((0u, 0u, 0u, 0u, 3u, 3u), device.Uploads[0].Region);
        Assert.Equal((0u, 1u, 0u, 0u, 3u, 3u), device.Uploads[1].Region);
        Assert.Equal((byte)255, device.Uploads[0].Data[0]);
        Assert.Equal(new byte[] { 0, 26, 51, 38 }, device.Uploads[0].Data[16..20]);
        Assert.Equal(new byte[] { 64, 76, 0, 0 }, device.Uploads[1].Data[16..20]);
        Assert.Equal(2u, map.Texture.ArrayLayers);
    }

    [Fact]
    public void LocalEditsUploadExpandedRegionAndUnchangedDataDoesNotUpload()
    {
        TerrainData data = new(9, 9);
        RecordingDevice device = new();
        using TerrainWeightMap map = new(device, data, 9);
        map.Update();
        device.Uploads.Clear();

        data.SetPaint(4, 4, 1f);
        map.Update();
        Assert.Single(device.Uploads);
        Assert.Equal((0u, 0u, 3u, 3u, 3u, 3u), device.Uploads[0].Region);
        Assert.Equal((byte)255, device.Uploads[0].Data[((1 * 3 + 1) * 4) + 1]);
        map.Update();
        Assert.Single(device.Uploads);

        data.SetPaint(4, 4, 1f);
        map.Update();
        Assert.Single(device.Uploads);
    }

    [Fact]
    public void UpdatesDownsampleAndClampAtTextureEdges()
    {
        TerrainData data = new(17, 9);
        RecordingDevice device = new();
        using TerrainWeightMap map = new(device, data, 5);
        map.Update();
        device.Uploads.Clear();

        data.SetPaint(16, 8, 1f);
        map.Update();

        Assert.Single(device.Uploads);
        Assert.Equal((0u, 0u, 3u, 3u, 2u, 2u), device.Uploads[0].Region);
        Assert.Equal((byte)255, device.Uploads[0].Data[((1 * 2 + 1) * 4) + 1]);
    }

    [Fact]
    public void LocalizedDownsampleInterpolatesFractionalSourcePositions()
    {
        TerrainData data = new(6, 6);
        RecordingDevice device = new();
        using TerrainWeightMap map = new(device, data, 4);
        map.Update();
        device.Uploads.Clear();

        data.SetPaint(2, 2, 1f);
        map.Update();

        Assert.Single(device.Uploads);
        Assert.Equal((0u, 0u, 0u, 0u, 3u, 3u), device.Uploads[0].Region);
        Assert.Equal((byte)113, device.Uploads[0].Data[((1 * 3 + 1) * 4) + 1]);
    }

    [Fact]
    public void LoadReplacementWithSameLayoutUploadsFullWeightMap()
    {
        TerrainData data = new(4, 3);
        RecordingDevice device = new();
        using TerrainWeightMap map = new(device, data, 4);
        map.Update();
        device.Uploads.Clear();
        TerrainData replacement = new(4, 3);
        replacement.SetPaint(2, 1, 1f);
        using MemoryStream stream = new();
        replacement.Save(stream);
        stream.Position = 0;

        data.Load(stream);
        map.Update();

        Assert.Single(device.Uploads);
        Assert.Equal((0u, 0u, 0u, 0u, 4u, 4u), device.Uploads[0].Region);
        Assert.Equal((byte)170, device.Uploads[0].Data[((1 * 4 + 2) * 4) + 1]);
    }

    private sealed class RecordingDevice : IDevice
    {
        private readonly NullDevice _inner = new();
        public readonly List<((uint Mip, uint Layer, uint X, uint Y, uint Width, uint Height) Region, byte[] Data)> Uploads = [];
        public string Name => _inner.Name;
        public FeatureInfo Features => _inner.Features;
        public IMemoryAllocator MemoryAllocator => _inner.MemoryAllocator;
        public IBuffer CreateBuffer(in BufferDescription description) => _inner.CreateBuffer(description);
        public ITexture CreateTexture(in TextureDescription description) => _inner.CreateTexture(description);
        public ITextureView CreateTextureView(ITexture texture, TextureViewType type) => _inner.CreateTextureView(texture, type);
        public ITextureView CreateTextureView(ITexture texture, in TextureViewDescription description) => _inner.CreateTextureView(texture, description);
        public ISampler CreateSampler(in SamplerDescription description) => _inner.CreateSampler(description);
        public IShaderProgram CreateShaderProgram(in ShaderProgramDescription description) => _inner.CreateShaderProgram(description);
        public IGraphicsPipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description) => _inner.CreateGraphicsPipeline(description);
        public IComputePipeline CreateComputePipeline(in ComputePipelineDescription description) => _inner.CreateComputePipeline(description);
        public ICommandBuffer CreateCommandBuffer() => _inner.CreateCommandBuffer();
        public void UploadBufferData(IBuffer buffer, ReadOnlySpan<byte> data, ulong bufferOffset = 0) => _inner.UploadBufferData(buffer, data, bufferOffset);
        public void UploadTextureData(ITexture texture, ReadOnlySpan<byte> data) => _inner.UploadTextureData(texture, data);
        public void UploadTextureSubresources(ITexture texture, ReadOnlySpan<TextureSubresourceData> subresources) => _inner.UploadTextureSubresources(texture, subresources);
        public void UploadTextureRegion(ITexture texture, uint mipLevel, uint arrayLayer, uint x, uint y, uint width, uint height, ReadOnlySpan<byte> data)
        {
            _inner.UploadTextureRegion(texture, mipLevel, arrayLayer, x, y, width, height, data);
            Uploads.Add(((mipLevel, arrayLayer, x, y, width, height), data.ToArray()));
        }
        public void FlushUploads() => _inner.FlushUploads();
        public void Submit(ICommandBuffer commandBuffer) => _inner.Submit(commandBuffer);
        public void WaitIdle() => _inner.WaitIdle();
        public void Dispose() => _inner.Dispose();
    }
}
