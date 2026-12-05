using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct SkinningConstants
{
    public uint VertexCount;
    public uint Padding0;
    public uint Padding1;
    public uint Padding2;
}

public sealed partial class RendererModule
{
    private const int SkinningThreadGroupSize = 64;

    private IShaderProgram? _skinningProgram;
    private IComputePipeline? _skinningPipeline;
    private ShaderStages _skinningPushStages = ShaderStages.Compute;
    private readonly List<(Mesh Mesh, SkinPalette Palette)> _skinDispatches = [];
    private readonly HashSet<Mesh> _skinDispatchSeen = [];

    public Func<string, Mesh?>? SkinnedMeshRequestResolver { get; set; }

    public Func<string, string, Mesh?>? SkinnedModelPartRequestResolver { get; set; }

    public int SkinnedDrawCount => _skinDispatches.Count;

    private void InitializeSkinning()
    {
        if (_device is null || _compiler is null)
            return;
        ShaderProgramDescription program = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "Skinning.slang"),
            [(ShaderStage.Compute, "csMain")]);
        int size = Marshal.SizeOf<SkinningConstants>();
        if (program.Reflection.PushConstants.Count != 1 || program.Reflection.PushConstants[0].Size != (uint)size)
            throw new InvalidOperationException($"Skinning push constant ABI mismatch: host uses {size} bytes.");
        _skinningPushStages = program.Reflection.PushConstants[0].Stages;
        _skinningProgram = _device.CreateShaderProgram(program);
        _skinningPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "Skinning",
            ShaderProgram = _skinningProgram,
        });
    }

    private bool _skinningDisabled;



    private void CollectSkinningDispatches()
    {
        _skinDispatches.Clear();
        _skinDispatchSeen.Clear();
        if (_device is null || _skinningPipeline is null)
            return;
        _skinningDisabled = Environment.GetEnvironmentVariable("ENGINE_NOSKIN") == "1";
        foreach ((MeshRenderer component, List<RenderItem?> items) in _sceneItems)
        {
            if (component is not SkinnedMeshRenderer { Enabled: true } skinned)
                continue;
            SkinPalette? palette = skinned.EnsurePalette(_device);
            if (palette is null)
                continue;
            if (!palette.Dirty)
                continue;
            foreach (RenderItem? item in items)
            {
                if (item?.Mesh is not { IsSkinned: true } mesh)
                    continue;
                AddSkinDispatch(mesh, palette);
            }
        }
    }

    private void CollectSkinnedLodDispatches()
    {
        if (_device is null || _skinningPipeline is null || _skinDispatches.Count == 0)
            return;
        AddPrepared(_scenePreparedDrawItems);
        AddPrepared(_gamePreparedDrawItems);

        void AddPrepared(List<RayTracingDrawItem> draws)
        {
            foreach (RayTracingDrawItem draw in draws)
            {
                if (!draw.Mesh.IsSkinned || ReferenceEquals(draw.Mesh, draw.Item.Mesh))
                    continue;
                if (draw.Item.SourceRenderer is not SkinnedMeshRenderer { Enabled: true } skinned)
                    continue;
                SkinPalette? palette = skinned.EnsurePalette(_device);
                if (palette is null)
                    continue;
                AddSkinDispatch(draw.Mesh, palette);
            }
        }
    }

    private void AddSkinDispatch(Mesh mesh, SkinPalette palette)
    {
        if (_skinDispatchSeen.Add(mesh))
            _skinDispatches.Add((mesh, palette));
    }

    private void ExecuteSkinningPass(ICommandBuffer commandBuffer, RenderGraph graph)
    {
        if (_skinningPipeline is null || _skinningProgram is null || _device is null || _skinDispatches.Count == 0 || _skinningDisabled)
            return;
        bool dispatched = false;
        commandBuffer.BindComputePipeline(_skinningPipeline);
        foreach ((Mesh mesh, SkinPalette palette) in _skinDispatches)
        {
            if (mesh.SkinningSourceBuffer is null || mesh.VertexCount == 0)
                continue;
            palette.Upload();
            IDescriptorSet set = _skinningProgram.CreateDescriptorSet(0);
            set.WriteStorageBuffer(0, mesh.SkinningSourceBuffer);
            set.WriteStorageBuffer(1, mesh.VertexBuffer);
            set.WriteStorageBuffer(2, palette.Buffer);
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindDescriptorSet(set, 0);
            SkinningConstants constants = new()
            {
                VertexCount = (uint)mesh.VertexCount,
            };
            commandBuffer.PushConstants(StructuredSpan(in constants), _skinningPushStages);
            commandBuffer.Dispatch((uint)((mesh.VertexCount + SkinningThreadGroupSize - 1) / SkinningThreadGroupSize), 1, 1);
            mesh.MarkVertexBufferWritten();
            dispatched = true;
        }
        if (!dispatched)
            return;
        commandBuffer.MemoryBarrier(
            PipelineStages.ComputeShader,
            ResourceAccess.ShaderWrite,
            PipelineStages.VertexInput | PipelineStages.VertexShader | PipelineStages.FragmentShader
                | PipelineStages.ComputeShader | PipelineStages.AccelerationStructureBuild,
            ResourceAccess.VertexRead | ResourceAccess.ShaderRead);
    }

    private void DisposeSkinningResources()
    {
        _skinDispatches.Clear();
        _skinDispatchSeen.Clear();
        _skinningPipeline?.Dispose();
        _skinningProgram?.Dispose();
        _skinningPipeline = null;
        _skinningProgram = null;
    }

    private static void ReleaseSkinPalettes(Engine.Scene.Scene? scene)
    {
        if (scene is null)
            return;
        foreach (Engine.Scene.GameObject gameObject in scene.EnumerateHierarchy())
        foreach (Engine.Scene.Component component in gameObject.Components)
        {
            if (component is SkinnedMeshRenderer skinned)
                skinned.DisposePaletteResources();
        }
    }
}
