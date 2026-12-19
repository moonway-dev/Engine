using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly record struct MaterialBatchKey(
        MaterialData Data,
        ITexture Albedo,
        ITexture Metallic,
        ITexture Roughness,
        ITexture Normal,
        ITexture AmbientOcclusion,
        ITexture? Emission,
        ITexture? Height)
    {
        public static MaterialBatchKey From(Material material, MaterialDefaultTextures defaults)
        {
            MaterialTextureSet textures = material.ResolveTextures(defaults);
            return new(material.ToData(), textures.Albedo, textures.Metallic, textures.Roughness,
                textures.Normal, textures.AmbientOcclusion, textures.Emission, textures.Height);
        }
    }

    private sealed class MeshBatch
    {
        public readonly List<RayTracingDrawItem> Draws = [];
        public IBuffer?[] Buffers = [];
        public ModelConstants[] Models = [];
    }

    private readonly Dictionary<(bool Game, Mesh Mesh, MaterialBatchKey Material), MeshBatch> _meshBatches = [];
    private readonly Dictionary<(bool Rt, bool Ssgi, uint Samples), (IShaderProgram Program, IGraphicsPipeline Pipeline)> _instancePipelines = [];
    private readonly HashSet<MeshBatch> _drawnMeshBatches = [];
    public bool MeshInstancingEnabled { get; set; } = true;
    public int InstancedDrawCalls { get; private set; }

    private void PrepareMeshBatches(bool gameView, IReadOnlyList<RayTracingDrawItem> draws)
    {
        _drawnMeshBatches.Clear();
        foreach (var pair in _meshBatches)
            if (pair.Key.Game == gameView)
                pair.Value.Draws.Clear();
        if (!MeshInstancingEnabled)
            return;
        foreach (RayTracingDrawItem draw in draws)
        {
            RenderItem item = draw.Item;
            if (draw.Mesh.IsSkinned || IsTransparentMaterial(item.Material) || _terrainMaterialItems.ContainsKey(item)
                || VirtualGeometryDrawsFor(gameView, item, out _))
                continue;
            var key = (gameView, draw.Mesh, MaterialBatchKey.From(item.Material, _defaultMaterialTextures!));
            if (!_meshBatches.TryGetValue(key, out MeshBatch? batch))
                _meshBatches.Add(key, batch = new MeshBatch { Buffers = new IBuffer?[_frameSets.Length] });
            batch.Draws.Add(draw);
        }
        foreach (var key in _meshBatches.Where(pair => pair.Key.Game == gameView && pair.Value.Draws.Count == 0).Select(pair => pair.Key).ToArray())
        {
            MeshBatch batch = _meshBatches[key];
            foreach (IBuffer? buffer in batch.Buffers)
                if (buffer is not null) RetireTerrainResource(buffer);
            _meshBatches.Remove(key);
        }
    }

    private unsafe bool TryDrawMeshBatch(ICommandBuffer commands, RenderItem item, Mesh mesh, bool gameView,
        bool rtActive, bool ssgiActive, FrameAllocation cameraAllocation, FrameAllocation shadowAllocation,
        RenderGraphResource shadowDepth, Dictionary<RenderItem, Matrix4x4> previousModels)
    {
        if (!MeshInstancingEnabled || !_meshBatches.TryGetValue((gameView, mesh, MaterialBatchKey.From(item.Material, _defaultMaterialTextures!)), out MeshBatch? batch)
            || batch.Draws.Count < 2)
            return false;
        if (!_drawnMeshBatches.Add(batch))
            return true;
        uint samples = MsaaActive ? ActiveMsaaSamples : 1u;
        var key = (rtActive, ssgiActive, samples);
        if (!_instancePipelines.TryGetValue(key, out var pipeline))
        {
            Dictionary<string, string?> defines = PbrDefines(ssgi: ssgiActive);
            defines["MESH_INSTANCING"] = "1";
            if (rtActive) defines["RT_SHADOWS"] = "1";
            IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(
                Path.Combine(_shaderDirectory, "PBR.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], defines));
            try
            {
                pipeline = (program, _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
                {
                    Name = "PBRInstanced", ShaderProgram = program, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None,
                    DepthTest = true, DepthWrite = true, ColorAttachmentFormats = ssgiActive ? SsgiColorFormats() : PbrColorFormats(),
                    DepthAttachmentFormat = TextureFormat.D32Float, SampleCount = samples,
                }));
                _instancePipelines.Add(key, pipeline);
            }
            catch { program.Dispose(); throw; }
        }
        int count = batch.Draws.Count;
        if (batch.Models.Length < count)
            batch.Models = new ModelConstants[Math.Max(count, batch.Models.Length * 2)];
        for (int i = 0; i < count; i++)
        {
            RenderItem instance = batch.Draws[i].Item;
            Matrix4x4 model = instance.ModelMatrix;
            batch.Models[i] = ModelConstants.FromModel(model, previousModels.GetValueOrDefault(instance, model));
            (gameView ? _gameDrawnItems : _sceneDrawnItems).Add(instance);
        }
        ulong bytes = (ulong)(count * Marshal.SizeOf<ModelConstants>());
        IBuffer? buffer = batch.Buffers[_activeFrameSlot];
        if (buffer is null || buffer.Size < bytes)
        {
            IBuffer replacement = _device!.CreateBuffer(new BufferDescription
            {
                Size = (ulong)batch.Models.Length * (uint)Marshal.SizeOf<ModelConstants>(), Usage = BufferUsage.Storage,
                ElementStride = (uint)Marshal.SizeOf<ModelConstants>(), Memory = MemoryUsage.CpuToGpu,
            });
            if (buffer is not null)
                _rhi!.Retire(buffer);
            batch.Buffers[_activeFrameSlot] = buffer = replacement;
        }
        IntPtr mapped = buffer.Map();
        try { MemoryMarshal.AsBytes(batch.Models.AsSpan(0, count)).CopyTo(new Span<byte>((void*)mapped, (int)bytes)); }
        finally { buffer.Unmap(); }
        IShaderProgram shader = pipeline.Program;
        IDescriptorSet frame = shader.CreateDescriptorSet(0);
        frame.WriteUniformBuffer(0, _uniformRing!.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
        frame.WriteUniformBuffer(1, _uniformRing.Buffer, shadowAllocation.Offset, (ulong)Marshal.SizeOf<ShadowData>());
        frame.WriteTexture(2, _graph!.GetTexture(shadowDepth));
        frame.WriteSampler(3, _shadowCompareSampler!);
        BindClusteredLighting(frame, gameView, 4, 11, 12);
        frame.WriteTexture(5, _iblResources!.Irradiance);
        frame.WriteTexture(6, _iblResources.PrefilteredSpecular);
        frame.WriteTexture(7, _iblResources.BrdfLut);
        frame.WriteSampler(8, _iblResources.Sampler);
        if (rtActive)
        {
            frame.WriteTexture(9, _graph.GetTexture(gameView ? _gameRtResolvedVisibility! : _rtResolvedVisibility!));
            FrameAllocation control = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
            frame.WriteUniformBuffer(10, _uniformRing.Buffer, control.Offset, (ulong)RtShadowControl.SizeInBytes);
        }
        IDescriptorSet material = CreateMaterialSet(shader, item.Material);
        IDescriptorSet models = shader.CreateDescriptorSet(3);
        models.WriteStorageBuffer(0, buffer, 0, bytes);
        _frameSets[_activeFrameSlot].Add(frame);
        _frameSets[_activeFrameSlot].Add(material);
        _frameSets[_activeFrameSlot].Add(models);
        commands.BindGraphicsPipeline(pipeline.Pipeline);
        commands.BindDescriptorSet(frame, 0);
        commands.BindDescriptorSet(material, 1);
        commands.BindDescriptorSet(models, 3);
        commands.BindVertexBuffer(0, mesh.VertexBuffer);
        commands.BindIndexBuffer(mesh.IndexBuffer, IndexType.UInt32);
        if (!DrawWithOcclusion(commands, item, mesh, gameView))
            commands.DrawIndexed(mesh.IndexCount, (uint)count);
        InstancedDrawCalls++;
        return true;
    }

    private void DisposeMeshBatches()
    {
        foreach (MeshBatch batch in _meshBatches.Values)
            foreach (IBuffer? buffer in batch.Buffers) buffer?.Dispose();
        _meshBatches.Clear();
        foreach (var pipeline in _instancePipelines.Values)
        {
            pipeline.Pipeline.Dispose();
            pipeline.Program.Dispose();
        }
        _instancePipelines.Clear();
    }
}
