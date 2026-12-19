using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private SsaoData BuildSsaoData(Camera camera, Matrix4x4 viewProjection, Size2D extent, uint frame) => new()
    {
        ViewProjection = viewProjection,
        InverseViewProjection = viewProjection.Invert(),
        CameraPositionAndRadius = new Vector4(camera.Position, ScreenSpaceAoRadius),
        ExtentSamplesFrame = new Vector4(extent.Width, extent.Height, ScreenSpaceAoSamples, frame & 1023u),
    };

    private RtAoData BuildRtAoData(uint frame) => new()
    {
        RadiusSamplesIntensityFrame = new Vector4(RayTracedAoRadius, RayTracedAoSamples, RayTracedAoIntensity, frame),
    };

    private RenderGraphPass AddRtaoTrace(bool gameView, RenderGraphPass before)
    {
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphPass trace = graph.AddRayTracingPassBefore(before, $"{prefix}RTAO",
            (commandBuffer, renderGraph) => ExecuteRtaoTrace(commandBuffer, renderGraph, gameView));
        RenderGraphResource depth = (gameView ? _gameRtDepth : _rtDepth)!;
        RenderGraphResource normal = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource output = (gameView ? _gameAoTarget : _sceneAoTarget)!;
        graph.ReadsSampled(trace, depth);
        graph.ReadsSampled(trace, normal);
        graph.ReadsShaderBindingTable(trace, _rtAoSbtResource!);
        graph.WritesStorage(trace, output);
        trace.ShouldExecute = () => _ambientOcclusionActive && AmbientOcclusionMode == AmbientOcclusionMode.RayTraced
            && (gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame)
            && ((gameView ? _gameForwardPass : _forwardPass)?.ShouldExecute?.Invoke() ?? true);
        if (gameView)
            _rtGameAoPass = trace;
        else
            _rtSceneAoPass = trace;
        return trace;
    }

    private void ExecuteRtaoTrace(ICommandBuffer commandBuffer, RenderGraph graph, bool gameView)
    {
        RayTracingScene? scene = gameView ? _gameRayTracingScene : _sceneRayTracingScene;
        if (scene is null || _rtaoPipeline is null || _rtaoSbt is null)
            throw new InvalidOperationException("RTAO resources are not initialized.");
        RayTracingScene.FrameResources frame = scene.GetFrame(_activeFrameSlot);
        if (frame.TopLevel is null)
            throw new InvalidOperationException("RTAO has no prepared TLAS.");
        RenderGraphResource depth = (gameView ? _gameRtDepth : _rtDepth)!;
        RenderGraphResource normal = (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!;
        RenderGraphResource output = (gameView ? _gameAoTarget : _sceneAoTarget)!;
        FrameAllocation viewAllocation = gameView ? _rtGameViewAllocation : _rtSceneViewAllocation;
        FrameAllocation aoAllocation = gameView ? _rtaoGameAllocation : _rtaoSceneAllocation;
        IDescriptorSet set = _rtaoProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, viewAllocation.Offset, (ulong)RtViewData.SizeInBytes);
        set.WriteAccelerationStructure(1, frame.TopLevel);
        set.WriteTexture(2, graph.GetTexture(depth));
        set.WriteTexture(3, graph.GetTexture(normal));
        set.WriteStorageImage(4, graph.GetTexture(output));
        set.WriteUniformBuffer(5, _uniformRing.Buffer, aoAllocation.Offset, (ulong)RtAoData.SizeInBytes);
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindRayTracingPipeline(_rtaoPipeline);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = output.Description.Extent;
        commandBuffer.TraceRays(_rtaoSbt, (uint)extent.Width, (uint)extent.Height, 1);
    }

    private RenderGraphResource AddAmbientOcclusion(bool gameView, RenderGraphResource source, RenderGraphPass before, bool addTrace = true)
    {
        if (!_ambientOcclusionActive)
            return source;
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : "Scene";
        RenderGraphResource rawAo = (gameView ? _gameAoTarget : _sceneAoTarget)!;
        RenderGraphResource output = (gameView ? _gameAoCompositeTarget : _sceneAoCompositeTarget)!;
        RenderGraphResource depth = AmbientOcclusionMode == AmbientOcclusionMode.RayTraced
            ? (gameView ? _gameRtDepth : _rtDepth)!
            : (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphResource normal = AmbientOcclusionMode == AmbientOcclusionMode.RayTraced
            ? (gameView ? _gameRtNormalRoughness : _rtNormalRoughness)!
            : (gameView ? _gameSsrNormalRoughness : _ssrNormalRoughness)!;
        RenderGraphResource motion = AmbientOcclusionMode == AmbientOcclusionMode.RayTraced
            ? (gameView ? _gameRtMotion : _rtMotion)!
            : (gameView ? _gameMotionTarget : _motionTarget)!;

        if (AmbientOcclusionMode == AmbientOcclusionMode.ScreenSpace)
        {
            RenderGraphPass ssao = graph.AddComputePassBefore(before, $"{prefix}SSAO",
                (commandBuffer, renderGraph) => ExecuteSsao(commandBuffer, renderGraph, depth, normal, rawAo,
                    gameView ? _ssaoGameAllocation : _ssaoSceneAllocation));
            graph.ReadsSampled(ssao, depth);
            graph.ReadsSampled(ssao, normal);
            graph.WritesStorage(ssao, rawAo);
            ssao.ShouldExecute = () => (gameView ? _gameForwardPass : _forwardPass)?.ShouldExecute?.Invoke() ?? true;
        }
        else if (AmbientOcclusionMode == AmbientOcclusionMode.RayTraced)
        {
            RenderGraphPass? trace = gameView ? _rtGameAoPass : _rtSceneAoPass;
            if (trace is null)
            {
                if (!addTrace)
                    return source;
                trace = AddRtaoTrace(gameView, before);
            }
        }

        RenderGraphResource denoisedAo = AddAoDenoiseChain(gameView, rawAo, depth, normal, motion, before);

        RenderGraphPass composite = graph.AddComputePassBefore(before, $"{prefix}AOComposite",
            (commandBuffer, renderGraph) => ExecuteAoComposite(commandBuffer, renderGraph, source, denoisedAo, output, gameView));
        graph.ReadsSampled(composite, source);
        graph.ReadsSampled(composite, denoisedAo);
        graph.WritesStorage(composite, output);
        composite.ShouldExecute = () => (gameView ? _gameForwardPass : _forwardPass)?.ShouldExecute?.Invoke() ?? true;
        return output;
    }

    private RenderGraphResource AddAoDenoiseChain(bool gameView, RenderGraphResource rawAo, RenderGraphResource depth,
        RenderGraphResource normal, RenderGraphResource motion, RenderGraphPass before)
    {
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : "Scene";
        TemporalHistory aoHistory = gameView ? _gameAoHistory : _sceneAoHistory;
        TemporalHistory geometryHistory = gameView ? _gameAoGeometryHistory : _sceneAoGeometryHistory;
        RenderGraphResource aoRead = (gameView ? _gameAoHistoryRead : _sceneAoHistoryRead)!;
        RenderGraphResource aoWrite = (gameView ? _gameAoHistoryWrite : _sceneAoHistoryWrite)!;
        RenderGraphResource geometryRead = (gameView ? _gameAoGeometryRead : _sceneAoGeometryRead)!;
        RenderGraphResource geometryWrite = (gameView ? _gameAoGeometryWrite : _sceneAoGeometryWrite)!;
        Size2D extent = aoWrite.Description.Extent;
        TextureDescription scratchDescription = new()
        {
            Extent = extent,
            Format = TextureFormat.R16G16B16A16Float,
            Usage = TextureUsage.Sampled | TextureUsage.Storage,
        };
        RenderGraphResource[] scratch =
        [
            graph.DeclareTransientTexture($"{prefix}AoSpatial0", scratchDescription),
            graph.DeclareTransientTexture($"{prefix}AoSpatial1", scratchDescription),
        ];

        RenderGraphPass temporal = graph.AddComputePassBefore(before, $"{prefix}AoTemporal", (commandBuffer, renderGraph) =>
        {
            IDescriptorSet set = _aoTemporalProgram!.CreateDescriptorSet(0);
            set.WriteTexture(0, renderGraph.GetTexture(rawAo));
            set.WriteTexture(1, renderGraph.GetTexture(motion));
            set.WriteTexture(2, renderGraph.GetTexture(depth));
            set.WriteTexture(3, renderGraph.GetTexture(normal));
            set.WriteTexture(4, renderGraph.GetTexture(aoRead));
            set.WriteTexture(5, renderGraph.GetTexture(geometryRead));
            set.WriteStorageImage(6, renderGraph.GetTexture(aoWrite));
            set.WriteStorageImage(7, renderGraph.GetTexture(geometryWrite));
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindComputePipeline(_aoTemporalPipeline!);
            commandBuffer.BindDescriptorSet(set, 0);
            uint flags = aoHistory.IsValid && geometryHistory.IsValid ? 1u : 0u;
            if (AmbientOcclusionMode == AmbientOcclusionMode.RayTraced)
                flags |= 2u;
            AoTemporalConstants constants = new()
            {
                Width = (uint)extent.Width,
                Height = (uint)extent.Height,
                Flags = flags,
                HistoryWeight = AmbientOcclusionMode == AmbientOcclusionMode.RayTraced ? 0.94f : 0.90f,
            };
            commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
            commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
        });
        foreach (RenderGraphResource resource in new[] { rawAo, motion, depth, normal, aoRead, geometryRead })
            graph.ReadsSampled(temporal, resource);
        graph.WritesStorage(temporal, aoWrite);
        graph.WritesStorage(temporal, geometryWrite);
        temporal.ShouldExecute = () => _ambientOcclusionActive
            && ((gameView ? _gameForwardPass : _forwardPass)?.ShouldExecute?.Invoke() ?? true)
            && (AmbientOcclusionMode != AmbientOcclusionMode.RayTraced || (gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame));

        RenderGraphResource current = aoWrite;
        int iterations = AmbientOcclusionMode == AmbientOcclusionMode.RayTraced ? 3 : 2;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            RenderGraphResource input = current;
            RenderGraphResource destination = scratch[iteration & 1];
            uint stepWidth = 1u << iteration;
            RenderGraphPass spatial = graph.AddComputePassBefore(before, $"{prefix}AoSpatial.{iteration}", (commandBuffer, renderGraph) =>
            {
                IDescriptorSet set = _aoSpatialProgram!.CreateDescriptorSet(0);
                set.WriteTexture(0, renderGraph.GetTexture(input));
                set.WriteTexture(1, renderGraph.GetTexture(depth));
                set.WriteTexture(2, renderGraph.GetTexture(normal));
                set.WriteStorageImage(3, renderGraph.GetTexture(destination));
                _frameSets[_activeFrameSlot].Add(set);
                commandBuffer.BindComputePipeline(_aoSpatialPipeline!);
                commandBuffer.BindDescriptorSet(set, 0);
                AoSpatialConstants constants = new()
                {
                    Width = (uint)extent.Width,
                    Height = (uint)extent.Height,
                    StepWidth = stepWidth,
                    NormalPower = 24f,
                };
                commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
                commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
            });
            graph.ReadsSampled(spatial, input);
            graph.ReadsSampled(spatial, depth);
            graph.ReadsSampled(spatial, normal);
            graph.WritesStorage(spatial, destination);
            spatial.ShouldExecute = temporal.ShouldExecute;
            current = destination;
        }
        return current;
    }

    private void RebindAoHistory(bool gameView)
    {
        TemporalHistory aoHistory = gameView ? _gameAoHistory : _sceneAoHistory;
        TemporalHistory geometryHistory = gameView ? _gameAoGeometryHistory : _sceneAoGeometryHistory;
        RenderGraphResource? aoRead = gameView ? _gameAoHistoryRead : _sceneAoHistoryRead;
        RenderGraphResource? aoWrite = gameView ? _gameAoHistoryWrite : _sceneAoHistoryWrite;
        RenderGraphResource? geometryRead = gameView ? _gameAoGeometryRead : _sceneAoGeometryRead;
        RenderGraphResource? geometryWrite = gameView ? _gameAoGeometryWrite : _sceneAoGeometryWrite;
        if (aoRead is not null && aoWrite is not null)
        {
            _graph!.RebindImportedTexture(aoRead, aoHistory.ReadTexture,
                aoHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(aoWrite, aoHistory.WriteTexture,
                aoHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
        }
        if (geometryRead is not null && geometryWrite is not null)
        {
            _graph!.RebindImportedTexture(geometryRead, geometryHistory.ReadTexture,
                geometryHistory.ReadInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined);
            _graph.RebindImportedTexture(geometryWrite, geometryHistory.WriteTexture,
                geometryHistory.WriteInitialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
        }
    }

    private void ExecuteSsao(ICommandBuffer commandBuffer, RenderGraph graph, RenderGraphResource depth,
        RenderGraphResource normal, RenderGraphResource output, FrameAllocation allocation)
    {
        IDescriptorSet set = _ssaoProgram!.CreateDescriptorSet(0);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, allocation.Offset, (ulong)SsaoData.SizeInBytes);
        set.WriteTexture(1, graph.GetTexture(depth));
        set.WriteTexture(2, graph.GetTexture(normal));
        set.WriteStorageImage(3, graph.GetTexture(output));
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_ssaoPipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        Size2D extent = output.Description.Extent;
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }

    private void ExecuteAoComposite(ICommandBuffer commandBuffer, RenderGraph graph, RenderGraphResource source,
        RenderGraphResource ao, RenderGraphResource output, bool gameView)
    {
        IDescriptorSet set = _aoCompositeProgram!.CreateDescriptorSet(0);
        set.WriteTexture(0, graph.GetTexture(source));
        set.WriteTexture(1, graph.GetTexture(ao));
        set.WriteStorageImage(2, graph.GetTexture(output));
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindComputePipeline(_aoCompositePipeline!);
        commandBuffer.BindDescriptorSet(set, 0);
        bool canTrace = gameView ? _gameRtCanTraceThisFrame : _sceneRtCanTraceThisFrame;
        AoCompositeConstants constants = new()
        {
            Width = (uint)output.Description.Extent.Width,
            Height = (uint)output.Description.Extent.Height,
            Intensity = AmbientOcclusionMode == AmbientOcclusionMode.ScreenSpace ? ScreenSpaceAoIntensity : RayTracedAoIntensity,
            Enabled = _ambientOcclusionActive && (AmbientOcclusionMode != AmbientOcclusionMode.RayTraced || canTrace) ? 1u : 0u,
        };
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
        Size2D extent = output.Description.Extent;
        commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
    }
}
