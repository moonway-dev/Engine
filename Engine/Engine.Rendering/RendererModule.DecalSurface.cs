using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private IShaderProgram? _decalSurfaceProgram;
    private IGraphicsPipeline? _decalSurfacePipeline;
    private RenderGraphResource? _sceneDecalNormal, _sceneDecalMaterial, _gameDecalNormal, _gameDecalMaterial;

    private void AddDecalSurfacePass(RenderGraphPass before, RenderGraphResource depth, bool gameView)
    {
        Size2D extent = depth.Description.Extent;
        string name = gameView ? "Game" : "Scene";
        RenderGraphResource normal = _graph!.DeclareTransientTexture(name + "DecalNormal", new TextureDescription { Extent = extent, Format = TextureFormat.R16G16B16A16Float });
        RenderGraphResource material = _graph.DeclareTransientTexture(name + "DecalMaterial", new TextureDescription { Extent = extent, Format = TextureFormat.R16G16B16A16Float });
        if (gameView) { _gameDecalNormal = normal; _gameDecalMaterial = material; }
        else { _sceneDecalNormal = normal; _sceneDecalMaterial = material; }
        RenderGraphPass pass = _graph.AddGraphicsPassBefore(before, name + "DecalSurface", (commands, _) => DrawDecalSurface(commands, extent, gameView));
        pass.ShouldExecute = () => _decals.Count != 0 && (before.ShouldExecute?.Invoke() ?? true);
        _graph.WritesColor(pass, normal, clear: true, Vector4.Zero);
        _graph.WritesColor(pass, material, clear: true, Vector4.Zero);
        _graph.ReadsDepth(pass, depth);
        _graph.ReadsShader(before, normal, PipelineStages.FragmentShader);
        _graph.ReadsShader(before, material, PipelineStages.FragmentShader);
    }

    private void DrawDecalSurface(ICommandBuffer commands, Size2D extent, bool gameView)
    {
        if (_decalSurfacePipeline is null)
        {
            var description = _compiler!.CompileProgram(Path.Combine(_shaderDirectory, "DecalSurface.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]);
            _decalSurfaceProgram = _device!.CreateShaderProgram(description);
            _decalSurfacePipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription { Name = "DecalSurface", ShaderProgram = _decalSurfaceProgram, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None, DepthTest = true, DepthWrite = false, DepthCompare = CompareOp.Equal, DepthAttachmentFormat = TextureFormat.D32Float, ColorAttachmentFormats = [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float] });
        }
        commands.BindGraphicsPipeline(_decalSurfacePipeline);
        commands.SetViewport(new Viewport(0, 0, extent.Width, extent.Height, 0, 1));
        commands.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        FrameAllocation camera = gameView ? _gameCameraAllocation : _cameraAllocation;
        IDescriptorSet frame = _decalSurfaceProgram!.CreateDescriptorSet(0);
        frame.WriteUniformBuffer(0, _uniformRing!.Buffer, camera.Offset, (ulong)CameraData.SizeInBytes);
        _frameSets[_activeFrameSlot].Add(frame);
        commands.BindDescriptorSet(frame, 0);
        foreach (RayTracingDrawItem draw in gameView ? _gamePreparedDrawItems : _scenePreparedDrawItems)
        {
            RenderItem item = draw.Item;
            if (IsTransparentMaterial(item.Material)) continue;
            Material mat = item.Material;
            MaterialTextureSet textures = mat.ResolveTextures(_defaultMaterialTextures!);
            IDescriptorSet set = _decalSurfaceProgram.CreateDescriptorSet(1);
            set.WriteUniformBuffer(0, mat.ParamsBuffer);
            set.WriteTexture(1, textures.Albedo);
            set.WriteTexture(2, textures.Metallic);
            set.WriteTexture(3, textures.Roughness);
            set.WriteTexture(4, textures.Normal);
            set.WriteSampler(6, _linearSampler!);
            _frameSets[_activeFrameSlot].Add(set);
            commands.BindDescriptorSet(set, 1);
            ModelConstants model = ModelConstants.FromModel(item.ModelMatrix, item.ModelMatrix);
            commands.PushConstants(StructuredSpan(in model), _decalSurfaceProgram.Reflection.PushConstants[0].Stages);
            draw.Mesh.Draw(commands);
        }
    }

    private void DisposeDecalSurface()
    {
        _decalSurfacePipeline?.Dispose();
        _decalSurfaceProgram?.Dispose();
        _decalSurfacePipeline = null;
        _decalSurfaceProgram = null;
    }
}
