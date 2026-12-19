using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private SsrData BuildSsrData(Camera camera, Matrix4x4 viewProjection, Size2D extent, uint frame) => new()
    {
        ViewProjection = viewProjection,
        InverseViewProjection = viewProjection.Invert(),
        CameraPositionAndMaxDistance = new Vector4(camera.Position, ScreenSpaceReflectionMaxDistance),
        ExtentStepsThickness = new Vector4(extent.Width, extent.Height, ScreenSpaceReflectionSteps, ScreenSpaceReflectionThickness),
        IntensityRoughness = new Vector4(ScreenSpaceReflectionsEnabled ? ScreenSpaceReflectionIntensity : 0f,
            ScreenSpaceReflectionRoughnessLimit, frame, SkyDepthThreshold),
    };

    private RenderGraphResource AddScreenSpaceReflections(bool gameView, RenderGraphResource source, RenderGraphPass before)
    {
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphResource normalRoughness = (gameView ? _gameSsrNormalRoughness : _ssrNormalRoughness)!;
        RenderGraphResource output = (gameView ? _gameSsrCompositeTarget : _ssrCompositeTarget)!;
        RenderGraphPass pass = graph.AddComputePassBefore(before, $"{prefix}ScreenSpaceReflections",
            (commandBuffer, renderGraph) => ExecuteScreenSpaceReflections(commandBuffer, renderGraph, source, depth, normalRoughness, output,
                gameView ? _ssrGameAllocation : _ssrSceneAllocation));
        graph.ReadsSampled(pass, source);
        graph.ReadsSampled(pass, depth);
        graph.ReadsSampled(pass, normalRoughness);
        graph.WritesStorage(pass, output);
        pass.ShouldExecute = () => (gameView ? _gameForwardPass : _forwardPass)?.ShouldExecute?.Invoke() ?? true;
        return output;
    }

    private void ExecuteScreenSpaceReflections(ICommandBuffer commandBuffer, RenderGraph graph, RenderGraphResource source,
        RenderGraphResource depth, RenderGraphResource normalRoughness, RenderGraphResource output, FrameAllocation allocation)
    {
        IDescriptorSet set = _ssrProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, allocation.Offset, (ulong)SsrData.SizeInBytes);
        set.WriteTexture(1, graph.GetTexture(source));
        set.WriteTexture(2, graph.GetTexture(depth));
        set.WriteTexture(3, graph.GetTexture(normalRoughness));
        set.WriteStorageImage(4, graph.GetTexture(output));
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_ssrPipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = output.Description.Extent;
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }
}
