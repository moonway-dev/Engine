using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private void AddSmaaTemporalPass(RenderGraphPass tone, RenderGraphResource source, RenderGraphResource output, bool gameView, string prefix)
    {
        RenderGraphResource historyRead = (gameView ? _gameHistoryRead : _historyRead)!;
        RenderGraphResource historyWrite = (gameView ? _gameHistoryWrite : _historyWrite)!;
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphResource motion = (gameView ? _gameMotionTarget : _motionTarget)!;
        TemporalHistory history = gameView ? _gameHistory : _sceneHistory;
        Size2D extent = output.Description.Extent;
        RenderGraphPass pass = _graph!.AddGraphicsPass(prefix + "SmaaTemporal", (commandBuffer, graph) =>
        {
            var (program, pipeline) = _aaPipelines[("smaaResolveMain", null)];
            IDescriptorSet set = program.CreateDescriptorSet(0);
            set.WriteTexture(0, graph.GetTexture(source));
            set.WriteTexture(3, graph.GetTexture(historyRead));
            set.WriteTexture(6, graph.GetTexture(motion));
            set.WriteTexture(7, graph.GetTexture(depth));
            Vector2 projectedJitter = gameView ? _gamePreviousJitter - _gameJitter : _scenePreviousJitter - _sceneJitter;
            bool hasCamera = !gameView || _gameCameraPresent;
            DrawAaPass(commandBuffer, pipeline, set, extent, new Vector4(hasCamera && history.IsValid ? 1f : 0f,
                hasCamera ? 1f : 0f, projectedJitter.X / extent.Width, projectedJitter.Y / extent.Height));
        });
        pass.ShouldExecute = () => tone.ShouldExecute?.Invoke() ?? true;
        _graph.ReadsSampled(pass, source);
        _graph.ReadsSampled(pass, historyRead);
        _graph.ReadsSampled(pass, depth);
        _graph.ReadsSampled(pass, motion);
        _graph.WritesColor(pass, output);
        _graph.WritesColor(pass, historyWrite);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct AaConstants(Vector4 Metrics, Vector4 Temporal);

    private void DrawAaPass(ICommandBuffer commandBuffer, IGraphicsPipeline pipeline, IDescriptorSet set, Size2D extent, Vector4 temporal)
    {
        _frameSets[_activeFrameSlot].Add(set);
        commandBuffer.BindGraphicsPipeline(pipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        commandBuffer.BindDescriptorSet(set, 0);
        AaConstants constants = new(new Vector4(1f / extent.Width, 1f / extent.Height, extent.Width, extent.Height), temporal);
        commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Fragment);
        commandBuffer.Draw(3);
    }
}
