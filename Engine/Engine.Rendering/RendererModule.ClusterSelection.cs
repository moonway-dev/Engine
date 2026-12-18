using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GpuClusterConstants
    {
        public Matrix4x4 Model, Clip;
        public Vector4 PositionNear, ForwardProjection, Settings;
        public uint Count, VisibleBase, ArgumentBase, Budget;
    }

    private sealed class GpuClusterFrame(IBuffer visible, IBuffer arguments) : IDisposable
    {
        public IBuffer Visible => visible;
        public IBuffer Arguments => arguments;
        public void Dispose()
        {
            arguments.Dispose();
            visible.Dispose();
        }
    }

    private const int SelectionDrawLimit = 2048;
    private readonly List<(GpuClusterFrame Frame, IDescriptorSet Set, uint Count)> _clusterSelections = [];
    private GpuClusterFrame?[] _clusterFrames = [];
    private IShaderProgram? _clusterSelectProgram;
    private IComputePipeline? _clusterSelectPipeline;
    private readonly int[] _clusterVisibleUsed = new int[2];
    private readonly int[] _clusterDrawsUsed = new int[2];
    public bool GpuClusterSelectionEnabled { get; set; } = Environment.GetEnvironmentVariable("ENGINE_GPU_CLUSTER_SELECTION") == "1";

    private GpuClusterFrame? GetGpuClusterFrame()
    {
        if (!GpuClusterSelectionEnabled || _device is null || _compiler is null || !_device.Features.SupportsCompute
            || !_device.Features.SupportsIndirectDraw || _rhi?.Backend is not (GraphicsBackend.DirectX12 or GraphicsBackend.Vulkan))
            return null;
        if (_clusterSelectPipeline is null)
        {
            _clusterSelectProgram ??= _device.CreateShaderProgram(_compiler.CompileProgram(
                Path.Combine(_shaderDirectory, "ClusterSelection.slang"), [(ShaderStage.Compute, "csMain")]));
            _clusterSelectPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
            {
                Name = "ClusterSelection", ShaderProgram = _clusterSelectProgram,
            });
            _clusterFrames = new GpuClusterFrame?[_frameSets.Length];
        }
        if (_clusterFrames[_activeFrameSlot] is { } frame)
            return frame;
        IBuffer visible = _device.CreateBuffer(new BufferDescription
        {
            Size = 2UL * VgVisibleSlotCapacity * sizeof(uint), Usage = BufferUsage.Storage,
            ElementStride = sizeof(uint), Memory = MemoryUsage.GpuOnly,
        });
        try
        {
            return _clusterFrames[_activeFrameSlot] = new GpuClusterFrame(visible, _device.CreateBuffer(new BufferDescription
            {
                Size = 2UL * SelectionDrawLimit * DrawIndirectArguments.SizeInBytes,
                Usage = BufferUsage.Storage | BufferUsage.Indirect | BufferUsage.TransferDestination,
                ElementStride = sizeof(uint), Memory = MemoryUsage.GpuOnly,
            }));
        }
        catch
        {
            visible.Dispose();
            throw;
        }
    }

    private bool TryQueueClusterSelection(bool gameView, in ClusterSelection.View view, RenderItem item,
        MeshClusters clusters, float expansion, IShaderProgram? program, IShaderProgram? prepass,
        List<VirtualGeometryDraw> draws, Dictionary<RenderItem, int> lookup)
    {
        int viewIndex = gameView ? 1 : 0;
        int count = clusters.Data.ClusterCount;
        if (program is null || count == 0 || clusters.Data.IsSkinned || clusters.Data.Levels > 32
            || count > VgVisibleSlotCapacity - _clusterVisibleUsed[viewIndex]
            || _clusterDrawsUsed[viewIndex] >= SelectionDrawLimit || GetGpuClusterFrame() is not { } frame)
            return false;
        int drawIndex = viewIndex * SelectionDrawLimit + _clusterDrawsUsed[viewIndex]++;
        uint visibleBase = (uint)(viewIndex * VgVisibleSlotCapacity + _clusterVisibleUsed[viewIndex]);
        _clusterVisibleUsed[viewIndex] += count;
        Matrix4x4 model = item.ModelMatrix;
        float scale = AdaptiveDetail.MaximumScale(model);
        var settings = VirtualizedGeometry;
        ClusterGroup root = clusters.Data.Groups[0];
        float reach = (root.BoundsRadius + expansion) * scale + settings.FullDetailDistance;
        bool full = settings.FullDetailDistance > 0 && Vector3.DistanceSquared(view.Position,
            Vector3.TransformPoint(root.BoundsCenter, model)) <= reach * reach;
        GpuClusterConstants constants = new()
        {
            Model = model, Clip = view.ViewProjection * model,
            PositionNear = new Vector4(view.Position, Math.Max(view.NearPlane, 1e-4f)),
            ForwardProjection = new Vector4(view.Forward, view.PixelsPerUnit * scale),
            Settings = new Vector4(settings.ForcedClusterLevel, full ? 1f : 0f, expansion, scale),
            Count = (uint)count, VisibleBase = visibleBase, ArgumentBase = (uint)drawIndex * 4,
            Budget = BitConverter.SingleToUInt32Bits(settings.MaxPixelsPerEdge),
        };
        FrameAllocation allocation = _uniformRing!.Allocate(Marshal.SizeOf<GpuClusterConstants>());
        _uniformRing.Write(allocation, StructuredSpan(in constants));
        IDescriptorSet compute = _clusterSelectProgram!.CreateDescriptorSet(0);
        compute.WriteUniformBuffer(0, _uniformRing.Buffer, allocation.Offset, (ulong)Marshal.SizeOf<GpuClusterConstants>());
        compute.WriteStorageBuffer(1, clusters.ClusterBuffer);
        compute.WriteStorageBuffer(2, clusters.GroupBuffer);
        compute.WriteStorageBuffer(3, frame.Visible);
        compute.WriteStorageBuffer(4, frame.Arguments);
        _frameSets[_activeFrameSlot].Add(compute);
        DrawIndirectArguments empty = default;
        _device!.UploadBufferData(frame.Arguments, StructuredSpan(in empty), (ulong)drawIndex * DrawIndirectArguments.SizeInBytes);
        _clusterSelections.Add((frame, compute, (uint)count));
        MeshClusterConstants mesh = new()
        {
            VisibleBase = visibleBase, Tessellation = expansion > 0f ? 1u : 0u,
            DisplacementScale = settings.DisplacementScale, MaxDisplacement = settings.MaxDisplacement,
        };
        FrameAllocation drawAllocation = _uniformRing.Allocate(MeshClusterConstants.SizeInBytes);
        _uniformRing.Write(drawAllocation, StructuredSpan(in mesh));
        lookup[item] = draws.Count;
        draws.Add(new VirtualGeometryDraw(item, 0, 0, 0,
            CreateVirtualGeometrySet(program, clusters, drawAllocation, frame.Visible)!,
            CreateVirtualGeometrySet(prepass, clusters, drawAllocation, frame.Visible), drawIndex));
        VirtualGeometryMaximumCut = Math.Max(VirtualGeometryMaximumCut, clusters.Data.Levels - 1);
        return true;
    }

    private void ExecuteClusterSelection(ICommandBuffer commands)
    {
        if (_clusterSelections.Count == 0)
            return;
        var frame = _clusterSelections[0].Frame;
        commands.BufferBarrier(frame.Arguments, frame.Arguments.Size, PipelineStages.Transfer, ResourceAccess.TransferWrite,
            PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
        commands.BufferBarrier(frame.Visible, frame.Visible.Size, PipelineStages.VertexShader, ResourceAccess.ShaderRead,
            PipelineStages.ComputeShader, ResourceAccess.ShaderWrite);
        commands.BindComputePipeline(_clusterSelectPipeline!);
        foreach (var dispatch in _clusterSelections)
        {
            commands.BindDescriptorSet(dispatch.Set, 0);
            commands.Dispatch((dispatch.Count + 63) / 64);
        }
        commands.BufferBarrier(frame.Visible, frame.Visible.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite,
            PipelineStages.VertexShader, ResourceAccess.ShaderRead);
        commands.BufferBarrier(frame.Arguments, frame.Arguments.Size, PipelineStages.ComputeShader, ResourceAccess.ShaderWrite,
            PipelineStages.DrawIndirect, ResourceAccess.IndirectRead);
    }

    private void IssueClusterDraw(ICommandBuffer commands, VirtualGeometryDraw draw)
    {
        if (draw.Indirect >= 0)
            commands.DrawIndirect(_clusterFrames[_activeFrameSlot]!.Arguments, (ulong)draw.Indirect * DrawIndirectArguments.SizeInBytes);
        else
            commands.Draw(draw.VertexCount, draw.InstanceCount);
    }

    private void DisposeClusterSelection()
    {
        foreach (GpuClusterFrame? frame in _clusterFrames)
            frame?.Dispose();
        _clusterFrames = [];
        _clusterSelections.Clear();
        _clusterSelectPipeline?.Dispose();
        _clusterSelectProgram?.Dispose();
        _clusterSelectPipeline = null;
        _clusterSelectProgram = null;
    }
}
