using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public readonly record struct WorldUiPanel(IGameUiLayer Layer, Matrix4x4 Transform, Vector2 Size, int SortOrder);

public sealed partial class RendererModule
{
    private readonly Dictionary<(TextureFormat Color, TextureFormat Depth, uint Samples), IGraphicsPipeline> _worldUiPipelines = [];
    private readonly List<WorldUiPanel> _worldUiDraws = [];
    private IShaderProgram? _worldUiProgram;

    public IReadOnlyList<WorldUiPanel>? WorldUiPanels { get; set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WorldUiConstants
    {
        public Matrix4x4 Transform;
        public Vector2 Size;
        public Vector2 Padding;
    }

    private void AddWorldUiPass(bool gameView, RenderGraphResource color, RenderGraphPass before, Func<bool> visible)
    {
        if (WorldUiPanels is not { } panels)
            return;
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        string prefix = color.Name;
        RenderGraphPass upload = _graph!.AddTransferPassBefore(before, $"{prefix}WorldUiUpload", (commandBuffer, _) =>
        {
            foreach (WorldUiPanel panel in panels)
                panel.Layer.Render(commandBuffer);
        });
        upload.ShouldExecute = () => visible() && panels.Count != 0;
        RenderGraphPass draw = _graph.AddGraphicsPassBefore(before, $"{prefix}WorldUi", (commandBuffer, _) =>
            DrawWorldUi(commandBuffer, color.Description, depth.Description.Format, gameView));
        draw.ShouldExecute = upload.ShouldExecute;
        _graph.DependsOn(draw, upload);
        _graph.WritesColor(draw, color, clear: false);
        _graph.ReadsDepth(draw, depth);
    }

    private void DrawWorldUi(ICommandBuffer commandBuffer, TextureDescription color, TextureFormat depth, bool gameView)
    {
        if (WorldUiPanels is not { } panels)
            return;
        _worldUiDraws.Clear();
        foreach (WorldUiPanel panel in panels)
            if (panel.Layer.Visible && panel.Layer.HasContent)
                _worldUiDraws.Add(panel);
        if (_worldUiDraws.Count == 0)
            return;
        Camera camera = gameView || !_editorMode ? Camera : EditorCamera;
        Vector3 position = camera.Position;
        _worldUiDraws.Sort((left, right) =>
        {
            float leftDistance = (Vector3.TransformPoint(Vector3.Zero, left.Transform) - position).LengthSquared;
            float rightDistance = (Vector3.TransformPoint(Vector3.Zero, right.Transform) - position).LengthSquared;
            int distanceOrder = rightDistance.CompareTo(leftDistance);
            return distanceOrder != 0 ? distanceOrder : left.SortOrder.CompareTo(right.SortOrder);
        });
        IGraphicsPipeline pipeline = GetWorldUiPipeline(color.Format, depth, color.SampleCount);
        commandBuffer.BindGraphicsPipeline(pipeline);
        commandBuffer.SetViewport(new Viewport(0f, 0f, color.Extent.Width, color.Extent.Height, 0f, 1f));
        commandBuffer.SetScissor(new Rect(0, 0, (uint)color.Extent.Width, (uint)color.Extent.Height));
        Matrix4x4 viewProjection = gameView ? _gameCurrentViewProjection : _sceneCurrentViewProjection;
        foreach (WorldUiPanel panel in _worldUiDraws)
        {
            IDescriptorSet set = _worldUiProgram!.CreateDescriptorSet(0);
            set.WriteTexture(0, panel.Layer.Color, _linearSampler);
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindDescriptorSet(set, 0);
            WorldUiConstants constants = new() { Transform = viewProjection * panel.Transform, Size = panel.Size };
            commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Vertex);
            commandBuffer.Draw(4);
        }
    }

    private IGraphicsPipeline GetWorldUiPipeline(TextureFormat color, TextureFormat depth, uint samples)
    {
        if (_worldUiPipelines.TryGetValue((color, depth, samples), out IGraphicsPipeline? pipeline))
            return pipeline;
        _worldUiProgram ??= _device!.CreateShaderProgram(_compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "WorldUi.slang"), [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")]));
        pipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = "World UI",
            ShaderProgram = _worldUiProgram,
            VertexLayouts = [],
            Topology = PrimitiveTopology.TriangleStrip,
            CullMode = CullMode.None,
            DepthTest = true,
            DepthWrite = false,
            DepthCompare = CompareOp.LessOrEqual,
            SampleCount = samples,
            BlendMode = BlendMode.Premultiplied,
            ColorAttachmentFormats = [color],
            DepthAttachmentFormat = depth,
        });
        _worldUiPipelines.Add((color, depth, samples), pipeline);
        return pipeline;
    }

    private void DisposeWorldUi()
    {
        WorldUiPanels = null;
        _worldUiDraws.Clear();
        foreach (IGraphicsPipeline pipeline in _worldUiPipelines.Values)
            pipeline.Dispose();
        _worldUiPipelines.Clear();
        _worldUiProgram?.Dispose();
        _worldUiProgram = null;
    }
}
