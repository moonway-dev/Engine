using System.Runtime.InteropServices;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.RHI;

public sealed class IndirectDrawTests
{
    private static NullRHI CreateInitialized()
    {
        NullRHI rhi = new(new LoggerFactory(new MemoryLogSink()).CreateLogger("NullRHI"));
        rhi.Initialize(new RHIConfiguration { HeadlessExtent = new Size2D(64, 64) }, null);
        return rhi;
    }

    [Fact]
    public unsafe void ArgumentStructuresMatchTheGraphicsAbi()
    {
        Assert.Equal(16u, DrawIndirectArguments.SizeInBytes);
        Assert.Equal(20u, DrawIndexedIndirectArguments.SizeInBytes);
        Assert.Equal(12u, DispatchIndirectArguments.SizeInBytes);
        Assert.Equal((int)DrawIndirectArguments.SizeInBytes, Marshal.SizeOf<DrawIndirectArguments>());
        Assert.Equal((int)DrawIndexedIndirectArguments.SizeInBytes, Marshal.SizeOf<DrawIndexedIndirectArguments>());
        Assert.Equal((int)DispatchIndirectArguments.SizeInBytes, Marshal.SizeOf<DispatchIndirectArguments>());
        DrawIndexedIndirectArguments value = default;
        byte* origin = (byte*)&value;
        Assert.Equal(0, (int)((byte*)&value.IndexCount - origin));
        Assert.Equal(4, (int)((byte*)&value.InstanceCount - origin));
        Assert.Equal(8, (int)((byte*)&value.FirstIndex - origin));
        Assert.Equal(12, (int)((byte*)&value.VertexOffset - origin));
        Assert.Equal(16, (int)((byte*)&value.FirstInstance - origin));
    }

    [Fact]
    public void EmptyArgumentsDrawNothing()
    {
        DrawIndexedIndirectArguments empty = DrawIndexedIndirectArguments.Empty;
        Assert.Equal(0u, empty.IndexCount);
        Assert.Equal(1u, empty.InstanceCount);
        DispatchIndirectArguments dispatch = DispatchIndirectArguments.Empty;
        Assert.Equal(1u, dispatch.GroupCountX);
        Assert.Equal(1u, dispatch.GroupCountY);
        Assert.Equal(1u, dispatch.GroupCountZ);
    }

    [Fact]
    public void NullDeviceRecordsIndirectDraws()
    {
        using NullRHI rhi = CreateInitialized();
        using IBuffer arguments = rhi.Device.CreateBuffer(new BufferDescription
        {
            Size = 5 * DrawIndexedIndirectArguments.SizeInBytes,
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            Memory = MemoryUsage.GpuOnly,
        });
        using IBuffer counts = rhi.Device.CreateBuffer(new BufferDescription
        {
            Size = 4,
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            Memory = MemoryUsage.GpuOnly,
        });
        NullCommandBuffer commandBuffer = (NullCommandBuffer)rhi.Device.CreateCommandBuffer();
        commandBuffer.Begin();
        commandBuffer.DrawIndexedIndirect(arguments, 0, 5, counts, 16);
        commandBuffer.DrawIndirect(arguments, 20, 2);
        commandBuffer.DispatchIndirect(arguments, 40);
        commandBuffer.End();

        Assert.Equal(2u, commandBuffer.IndirectDrawCalls);
        Assert.Equal(1u, commandBuffer.IndirectDispatchCalls);
        Assert.Equal(40UL, commandBuffer.LastIndirectDispatchOffset);
        Assert.Equal(new NullCommandBuffer.IndirectDrawRecord(20, 2, false, null), commandBuffer.LastIndirectDraw);
        Assert.True(commandBuffer.HasRecorded);
    }

    [Fact]
    public void NullDeviceSkipsEmptyIndirectBatches()
    {
        using NullRHI rhi = CreateInitialized();
        using IBuffer arguments = rhi.Device.CreateBuffer(new BufferDescription
        {
            Size = DrawIndexedIndirectArguments.SizeInBytes,
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            Memory = MemoryUsage.GpuOnly,
        });
        NullCommandBuffer commandBuffer = (NullCommandBuffer)rhi.Device.CreateCommandBuffer();
        commandBuffer.Begin();
        commandBuffer.DrawIndexedIndirect(arguments, 0, 0);
        commandBuffer.DrawIndirect(arguments, 0, 0);
        commandBuffer.End();

        Assert.Equal(0u, commandBuffer.IndirectDrawCalls);
    }

    [Fact]
    public void DevicesAdvertiseIndirectSupport()
    {
        using NullRHI rhi = CreateInitialized();
        Assert.True(rhi.Device.Features.SupportsIndirectDraw);
        Assert.True(rhi.Device.Features.SupportsIndirectDrawCount);
    }

}
