using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    internal ITexture? ResolvedScreenSpaceGI => _ssgiActive
        ? (_editorMode ? _gameGiHistory : _sceneGiHistory).ReadTexture
        : null;

    private bool _ssgiInterleaved;
    private IComputePipeline? _ssgiResolvePipeline;
    private IShaderProgram? _ssgiResolveProgram;
    private readonly List<(TemporalHistory History, RenderGraphResource Read, RenderGraphResource Write, bool GameView)> _ssgiGeometry = [];

    [StructLayout(LayoutKind.Sequential)]
    private struct SsgiResolveConstants
    {
        public uint Width;
        public uint Height;
        public uint Flags;
        public float HistoryWeight;
    }

    private Size2D SsgiTraceExtent(Size2D extent) => _ssgiInterleaved
        ? new Size2D((extent.Width + 1) / 2, extent.Height)
        : extent;

    private RenderGraphPass AddSsgiResolve(bool gameView, RenderGraphPass before)
    {
        RenderGraph graph = _graph!;
        string prefix = gameView ? "Game" : string.Empty;
        RenderGraphResource source = (gameView ? _gameGiTarget : _giTarget)!;
        RenderGraphResource motion = (gameView ? _gameMotionTarget : _motionTarget)!;
        RenderGraphResource depth = (gameView ? _gameDepth : _mainDepth)!;
        RenderGraphResource normal = (gameView ? _gameSsgiNormal : _ssgiNormal)!;
        RenderGraphResource read = (gameView ? _gameGiHistoryRead : _sceneGiHistoryRead)!;
        RenderGraphResource write = (gameView ? _gameGiHistoryWrite : _sceneGiHistoryWrite)!;
        TemporalHistory history = gameView ? _gameGiHistory : _sceneGiHistory;
        Size2D extent = write.Description.Extent;
        bool interleaved = source.Description.Extent.Width < extent.Width;
        TemporalHistory geometry = new();
        geometry.Recreate(_device!, extent);
        RenderGraphResource geometryRead = graph.ImportTexture($"{prefix}SsgiGeometryRead", geometry.ReadTexture, ImageLayout.Undefined);
        RenderGraphResource geometryWrite = graph.ImportTexture($"{prefix}SsgiGeometryWrite", geometry.WriteTexture, ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal);
        _ssgiGeometry.Add((geometry, geometryRead, geometryWrite, gameView));
        RenderGraphPass pass = graph.AddComputePassBefore(before, $"{prefix}GiTemporalResolve", (commandBuffer, renderGraph) =>
        {
            IDescriptorSet set = _ssgiResolveProgram!.CreateDescriptorSet(0);
            set.WriteTexture(0, renderGraph.GetTexture(source));
            set.WriteTexture(1, renderGraph.GetTexture(motion));
            set.WriteTexture(2, renderGraph.GetTexture(depth));
            set.WriteTexture(3, renderGraph.GetTexture(normal));
            set.WriteTexture(4, renderGraph.GetTexture(read));
            set.WriteTexture(5, renderGraph.GetTexture(geometryRead));
            set.WriteStorageImage(6, renderGraph.GetTexture(write));
            set.WriteStorageImage(7, renderGraph.GetTexture(geometryWrite));
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindComputePipeline(_ssgiResolvePipeline!);
            commandBuffer.BindDescriptorSet(set, 0);
            uint flags = history.IsValid && geometry.IsValid ? 1u : 0u;
            if (interleaved)
                flags |= 2u | (((gameView ? _gameJitterIndex : _sceneJitterIndex) & 1u) << 2);
            SsgiResolveConstants constants = new()
            {
                Width = (uint)extent.Width,
                Height = (uint)extent.Height,
                Flags = flags,
                HistoryWeight = ScreenSpaceGIHistoryWeight,
            };
            commandBuffer.PushConstants(StructuredSpan(in constants), ShaderStages.Compute);
            commandBuffer.Dispatch((uint)(extent.Width + 7) / 8, (uint)(extent.Height + 7) / 8);
        });
        foreach (RenderGraphResource input in new[] { source, motion, depth, normal, read, geometryRead })
            graph.ReadsSampled(pass, input);
        graph.WritesStorage(pass, write);
        graph.WritesStorage(pass, geometryWrite);
        return pass;
    }

    private void DisposeSsgiGeometry()
    {
        foreach (var state in _ssgiGeometry)
            state.History.Dispose();
        _ssgiGeometry.Clear();
    }
}
