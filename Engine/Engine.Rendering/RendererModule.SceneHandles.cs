using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public readonly record struct SceneHandleVertex(Vector3 Position, Vector4 Color);

public sealed partial class RendererModule
{
    public Action<List<SceneHandleVertex>, List<SceneHandleVertex>>? SceneHandleSource { get; set; }

    private SceneHandles? _sceneHandles;

    private sealed class SceneHandles(int frameCount) : IDisposable
    {
        public readonly List<SceneHandleVertex> Overlay = [];
        public readonly List<SceneHandleVertex> DepthTested = [];
        public readonly IBuffer?[] Buffers = new IBuffer?[frameCount];
        public readonly Dictionary<(TextureFormat, uint, bool), IGraphicsPipeline> Pipelines = [];
        public readonly Dictionary<bool, IShaderProgram> Programs = [];
        public uint OverlayCount;
        public uint DepthCount;

        public void Dispose()
        {
            foreach (IBuffer? buffer in Buffers)
                buffer?.Dispose();
            foreach (IGraphicsPipeline pipeline in Pipelines.Values)
                pipeline.Dispose();
            foreach (IShaderProgram program in Programs.Values)
                program.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SceneHandleConstants
    {
        public Matrix4x4 ViewProjection;
        public Vector2 DepthScale;
        public Vector2 Jitter;
    }

    private unsafe void PrepareSceneHandles()
    {
        if (SceneHandleSource is not { } source)
        {
            if (_sceneHandles is { } previous)
                previous.OverlayCount = previous.DepthCount = 0;
            return;
        }

        SceneHandles handles = _sceneHandles ??= new SceneHandles(_frameSets.Length);
        handles.Overlay.Clear();
        handles.DepthTested.Clear();
        source(handles.Overlay, handles.DepthTested);
        handles.OverlayCount = (uint)(handles.Overlay.Count / 3 * 3);
        handles.DepthCount = (uint)(handles.DepthTested.Count / 3 * 3);
        if (handles.OverlayCount == 0 && handles.DepthCount == 0)
            return;

        ReadOnlySpan<byte> depth = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(handles.DepthTested)[..(int)handles.DepthCount]);
        ReadOnlySpan<byte> overlay = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(handles.Overlay)[..(int)handles.OverlayCount]);
        int bytes = checked(depth.Length + overlay.Length);
        ref IBuffer? buffer = ref handles.Buffers[_activeFrameSlot];
        if (buffer is null || buffer.Size < (ulong)bytes)
        {
            IBuffer replacement = _device!.CreateBuffer(new BufferDescription
            {
                Size = System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(bytes, 4096)),
                Usage = BufferUsage.Vertex | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            });
            buffer?.Dispose();
            buffer = replacement;
        }

        IntPtr mapped = buffer.Map();
        if (mapped != IntPtr.Zero)
        {
            Span<byte> destination = new((void*)mapped, bytes);
            depth.CopyTo(destination);
            overlay.CopyTo(destination[depth.Length..]);
            buffer.Unmap();
        }
        else
        {
            if (!depth.IsEmpty)
                _device!.UploadBufferData(buffer, depth);
            if (!overlay.IsEmpty)
                _device!.UploadBufferData(buffer, overlay, (ulong)depth.Length);
        }
    }

    private void AddSceneHandlePass()
    {
        SceneHandles resources = _sceneHandles ??= new SceneHandles(_frameSets.Length);
        GetSceneHandlePipeline(resources, _viewTarget!.Description, depthTested: false);
        GetSceneHandlePipeline(resources, _viewTarget.Description, depthTested: true);
        RenderGraphPass pass = _graph!.AddGraphicsPass("SceneHandles", ExecuteSceneHandlePass);
        _graph.WritesColor(pass, _viewTarget!, clear: false);
        _graph.ReadsShader(pass, _mainDepth!, PipelineStages.FragmentShader);
        pass.ShouldExecute = () => SceneViewVisible && _sceneHandles is { } handles
            && (handles.DepthCount != 0 || handles.OverlayCount != 0);
    }

    private void ExecuteSceneHandlePass(ICommandBuffer commands, RenderGraph graph)
    {
        SceneHandles handles = _sceneHandles!;
        TextureDescription target = _viewTarget!.ResolvedDescription;
        Size2D extent = target.Extent;
        IBuffer buffer = handles.Buffers[_activeFrameSlot]!;
        Matrix4x4 viewProjection = EditorCamera.ViewProjection;
        commands.SetViewport(new Viewport(0f, 0f, extent.Width, extent.Height, 0f, 1f));
        commands.SetScissor(new Rect(0, 0, extent.Width, extent.Height));
        if (handles.DepthCount != 0)
        {
            IGraphicsPipeline pipeline = GetSceneHandlePipeline(handles, target, depthTested: true);
            commands.BindGraphicsPipeline(pipeline);
            ITexture depth = graph.GetTexture(_mainDepth!);
            IDescriptorSet set = pipeline.ShaderProgram.CreateDescriptorSet(0);
            _frameSets[_activeFrameSlot].Add(set);
            set.WriteTexture(0, depth);
            commands.BindDescriptorSet(set, 0);
            SceneHandleConstants constants = new()
            {
                ViewProjection = viewProjection,
                DepthScale = new Vector2((float)depth.Width / extent.Width, (float)depth.Height / extent.Height),
                Jitter = _sceneJitter,
            };
            commands.PushConstants(StructuredSpan(in constants), ShaderStages.Vertex | ShaderStages.Fragment);
            commands.BindVertexBuffer(0, buffer);
            commands.Draw(handles.DepthCount);
        }
        if (handles.OverlayCount != 0)
        {
            commands.BindGraphicsPipeline(GetSceneHandlePipeline(handles, target, depthTested: false));
            commands.PushConstants(StructuredSpan(in viewProjection), ShaderStages.Vertex);
            commands.BindVertexBuffer(0, buffer);
            commands.Draw(handles.OverlayCount, firstVertex: handles.DepthCount);
        }
    }

    private IGraphicsPipeline GetSceneHandlePipeline(SceneHandles handles, TextureDescription target, bool depthTested)
    {
        var key = (target.Format, target.SampleCount, depthTested);
        if (handles.Pipelines.TryGetValue(key, out IGraphicsPipeline? pipeline))
            return pipeline;
        if (!handles.Programs.TryGetValue(depthTested, out IShaderProgram? program))
        {
            program = _device!.CreateShaderProgram(_compiler!.CompileProgram(
                Path.Combine(_shaderDirectory, "SceneHandles.slang"),
                [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")],
                new Dictionary<string, string?> { ["HANDLE_DEPTH_TEST"] = depthTested ? "1" : "0" }));
            handles.Programs.Add(depthTested, program);
        }
        pipeline = _device!.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Name = depthTested ? "SceneHandleDepth" : "SceneHandleOverlay",
            ShaderProgram = program,
            VertexLayouts = [VertexLayoutDescription.FromStruct<SceneHandleVertex>(
                new VertexAttributeDescription { Offset = 0, Format = VertexFormat.Float3 },
                new VertexAttributeDescription { Offset = 12, Format = VertexFormat.Float4 })],
            Topology = PrimitiveTopology.TriangleList,
            CullMode = CullMode.None,
            DepthTest = false,
            DepthWrite = false,
            BlendMode = BlendMode.Alpha,
            ColorAttachmentFormats = [target.Format],
            SampleCount = target.SampleCount,
        });
        handles.Pipelines.Add(key, pipeline);
        return pipeline;
    }

    private void DisposeSceneHandles()
    {
        SceneHandleSource = null;
        _sceneHandles?.Dispose();
        _sceneHandles = null;
    }
}
