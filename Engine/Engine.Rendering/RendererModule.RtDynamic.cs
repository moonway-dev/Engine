using System.Runtime.InteropServices;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct RtShadingPushConstants
{
    public uint VertexOffset;
    public uint VertexCount;
    public uint Padding0;
    public uint Padding1;
}

public sealed partial class RendererModule
{
    private const int RtShadingThreadGroupSize = 64;

    private IShaderProgram? _rtShadingVertexProgram;
    private IComputePipeline? _rtShadingVertexPipeline;
    private ShaderStages _rtShadingPushStages = ShaderStages.Compute;

    private void InitializeRtDynamicGeometry()
    {
        if (_device is null || _compiler is null)
            return;
        ShaderProgramDescription program = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "RtShadingVertices.slang"),
            [(ShaderStage.Compute, "csMain")]);
        int size = Marshal.SizeOf<RtShadingPushConstants>();
        if (program.Reflection.PushConstants.Count != 1 || program.Reflection.PushConstants[0].Size != (uint)size)
            throw new InvalidOperationException($"RT shading push constant ABI mismatch: host uses {size} bytes.");
        _rtShadingPushStages = program.Reflection.PushConstants[0].Stages;
        _rtShadingVertexProgram = _device.CreateShaderProgram(program);
        _rtShadingVertexPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "RtShadingVertices",
            ShaderProgram = _rtShadingVertexProgram,
        });
    }

    private void ExecuteRtDynamicGeometryPass(ICommandBuffer commandBuffer, RayTracingScene scene, int frameSlot)
    {
        CopyDeformedShadingVertices(commandBuffer, scene, frameSlot);
        scene.RefitDynamicGeometry(commandBuffer, frameSlot);
    }

    private void CopyDeformedShadingVertices(ICommandBuffer commandBuffer, RayTracingScene scene, int frameSlot)
    {
        if (_rtShadingVertexPipeline is null || _rtShadingVertexProgram is null)
            return;
        RayTracingScene.FrameResources frame = scene.GetFrame(frameSlot);
        if (frame.Vertices is null)
            return;
        bool barrierPending = true;
        foreach (Mesh mesh in frame.DynamicMeshes)
        {
            if (mesh.VertexCount == 0 || !scene.NeedsDynamicUpdate(frameSlot, mesh))
                continue;
            if (!frame.ShadingOffsets.TryGetValue(mesh, out (uint Vertex, uint Index) offsets))
                continue;
            if (barrierPending)
            {
                commandBuffer.MemoryBarrier(
                    PipelineStages.Transfer | PipelineStages.Host,
                    ResourceAccess.TransferWrite | ResourceAccess.HostWrite,
                    PipelineStages.ComputeShader,
                    ResourceAccess.ShaderRead);
                barrierPending = false;
            }
            IDescriptorSet set = _rtShadingVertexProgram.CreateDescriptorSet(0);
            set.WriteStorageBuffer(0, mesh.VertexBuffer);
            set.WriteStorageBuffer(1, frame.Vertices);
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindComputePipeline(_rtShadingVertexPipeline);
            commandBuffer.BindDescriptorSet(set, 0);
            RtShadingPushConstants constants = new()
            {
                VertexOffset = offsets.Vertex,
                VertexCount = (uint)mesh.VertexCount,
            };
            commandBuffer.PushConstants(StructuredSpan(in constants), _rtShadingPushStages);
            commandBuffer.Dispatch((uint)((mesh.VertexCount + RtShadingThreadGroupSize - 1) / RtShadingThreadGroupSize), 1, 1);
        }
        if (barrierPending)
            return;
        commandBuffer.MemoryBarrier(
            PipelineStages.ComputeShader,
            ResourceAccess.ShaderWrite,
            PipelineStages.RayTracingShader,
            ResourceAccess.ShaderRead);
    }

    private void DisposeRtDynamicGeometry()
    {
        _rtShadingVertexPipeline?.Dispose();
        _rtShadingVertexProgram?.Dispose();
        _rtShadingVertexPipeline = null;
        _rtShadingVertexProgram = null;
    }
}
