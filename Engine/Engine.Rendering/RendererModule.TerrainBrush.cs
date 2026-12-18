using System.Runtime.InteropServices;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private IShaderProgram? _terrainSmoothProgram;
    private IComputePipeline? _terrainSmoothPipeline;

    public float[]? AverageTerrainBrush(Terrain terrain, int x, int z, int width, int height)
    {
        if (_device is not { } device || _compiler is null || !device.Features.SupportsCompute
            || _rhi?.Backend is not (GraphicsBackend.DirectX12 or GraphicsBackend.Vulkan)
            || (long)width * height is < 16384 or > 262144)
            return null;
        if (_terrainSmoothPipeline is null)
        {
            _terrainSmoothProgram ??= device.CreateShaderProgram(_compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "TerrainSmooth.slang"), [(ShaderStage.Compute, "csMain")]));
            _terrainSmoothPipeline = device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "TerrainSmooth", ShaderProgram = _terrainSmoothProgram,
            });
        }

        var data = terrain.Data!;
        int stride = width + 2;
        float[] samples = new float[stride * (height + 2)];
        for (int row = 0; row < height + 2; row++)
        for (int column = 0; column < stride; column++)
        {
            int sx = x + column - 1, sz = z + row - 1;
            samples[row * stride + column] = (uint)sx < (uint)data.Width && (uint)sz < (uint)data.Depth
                ? data.GetHeight(sx, sz) : terrain.SampleHeightWithNeighbors(sx, sz);
        }
        float[] result = new float[width * height];
        ulong bytes = (ulong)result.Length * sizeof(float);
        using IBuffer input = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)samples.Length * sizeof(float), Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            ElementStride = sizeof(float), Memory = MemoryUsage.GpuOnly,
        });
        using IBuffer output = device.CreateBuffer(new BufferDescription
        {
            Size = bytes, Usage = BufferUsage.Storage | BufferUsage.TransferSource,
            ElementStride = sizeof(float), Memory = MemoryUsage.GpuOnly,
        });
        using IBuffer readback = device.CreateBuffer(new BufferDescription
        {
            Size = bytes, Usage = BufferUsage.TransferDestination, Memory = MemoryUsage.GpuToCpu,
        });
        using IBuffer uniform = device.CreateBuffer(new BufferDescription
        {
            Size = 16, Usage = BufferUsage.Uniform | BufferUsage.TransferDestination, Memory = MemoryUsage.CpuToGpu,
        });
        ReadOnlySpan<uint> extent = [(uint)width, (uint)height, 0, 0];
        device.UploadBufferData(uniform, MemoryMarshal.AsBytes(extent));
        device.UploadBufferData(input, MemoryMarshal.AsBytes(samples.AsSpan()));
        device.FlushUploads();
        using IDescriptorSet set = _terrainSmoothProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, uniform);
        set.WriteStorageBuffer(1, input);
        set.WriteStorageBuffer(2, output);
        using ICommandBuffer commands = device.CreateCommandBuffer();
        commands.Begin();
        commands.BufferBarrier(input, input.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite,
            PipelineStages.ComputeShader, ResourceAccess.ShaderRead);
        commands.BufferBarrier(output, bytes, PipelineStages.Top, ResourceAccess.None,
            PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
        commands.BindComputePipeline(_terrainSmoothPipeline);
        commands.BindDescriptorSet(set, 0);
        commands.Dispatch((uint)(width + 7) / 8, (uint)(height + 7) / 8);
        commands.BufferBarrier(output, bytes, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite,
            PipelineStages.Transfer, ResourceAccess.TransferRead);
        commands.CopyBufferToBuffer(output, readback, bytes);
        commands.BufferBarrier(readback, bytes, PipelineStages.Transfer, ResourceAccess.TransferWrite,
            PipelineStages.Host, ResourceAccess.HostRead);
        commands.End();
        device.Submit(commands);
        device.WaitIdle();
        IntPtr mapped = readback.Map();
        if (mapped == IntPtr.Zero)
            return null;
        try { Marshal.Copy(mapped, result, 0, result.Length); }
        finally { readback.Unmap(); }
        return result;
    }
}
