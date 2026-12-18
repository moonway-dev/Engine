using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct MeshClusterConstants
{
    public uint IndexStride;
    public uint VisibleBase;
    public uint ClusterCount;
    public uint Tessellation;
    public float DisplacementScale;
    public float MaxDisplacement;
    public float Padding0;
    public float Padding1;

    public const int SizeInBytes = 32;
}

public sealed partial class RendererModule
{
    internal static bool CanUseBaseMeshForRootCluster(
        MeshClusterData clusterData,
        uint meshIndexCount,
        int forcedClusterLevel,
        float boundsExpansion)
    {
        if (forcedClusterLevel >= 0 || boundsExpansion != 0f || clusterData.Groups.Length == 0)
            return false;
        ClusterGroup root = clusterData.Groups[clusterData.RootGroupIndex];
        if (root.ClusterCount != 1 || root.FirstCluster >= clusterData.Clusters.Length)
            return false;
        ClusterData cluster = clusterData.Clusters[root.FirstCluster];
        return !cluster.HasChildren && cluster.IndexCount >= meshIndexCount;
    }

    private readonly record struct VirtualGeometryDraw(
        RenderItem Item,
        uint VertexCount,
        uint InstanceCount,
        uint SelectedTriangles,
        IDescriptorSet Set,
        IDescriptorSet? RtPrepassSet, int Indirect = -1);

    private IShaderProgram? _clusterSkinningProgram;
    private IComputePipeline? _clusterSkinningPipeline;
    private ShaderStages _clusterSkinningPushStages = ShaderStages.Compute;
    private readonly List<(MeshClusters Clusters, SkinPalette Palette)> _clusterSkinDispatches = [];
    private readonly HashSet<MeshClusters> _clusterSkinSeen = [];

    public int ClusterSkinningDispatchCount => _clusterSkinDispatches.Count;

    private void InitializeClusterSkinning()
    {
        if (_device is null || _compiler is null)
            return;
        ShaderProgramDescription program = _compiler.CompileProgram(
            Path.Combine(_shaderDirectory, "ClusterSkinning.slang"),
            [(ShaderStage.Compute, "csMain")]);
        int size = Marshal.SizeOf<SkinningConstants>();
        if (program.Reflection.PushConstants.Count != 1 || program.Reflection.PushConstants[0].Size != (uint)size)
            throw new InvalidOperationException($"Cluster skinning push constant ABI mismatch: host uses {size} bytes.");
        _clusterSkinningPushStages = program.Reflection.PushConstants[0].Stages;
        _clusterSkinningProgram = _device.CreateShaderProgram(program);
        _clusterSkinningPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "ClusterSkinning",
            ShaderProgram = _clusterSkinningProgram,
        });
    }

    private void CollectClusterSkinningDispatches(List<VirtualGeometryDraw> draws)
    {
        if (_device is null || _clusterSkinningPipeline is null)
            return;
        foreach (VirtualGeometryDraw draw in draws)
        {
            RenderItem item = draw.Item;
            if (item.Mesh.Clusters is not { Data.IsSkinned: true } clusters)
                continue;
            if (item.SourceRenderer is not SkinnedMeshRenderer { Enabled: true } skinned)
                continue;
            if (!_clusterSkinSeen.Add(clusters))
                continue;
            SkinPalette? palette = skinned.EnsurePalette(_device);
            if (palette is null)
                continue;
            _clusterSkinDispatches.Add((clusters, palette));
        }
    }

    private void ExecuteClusterSkinningPass(ICommandBuffer commandBuffer)
    {
        if (_clusterSkinningPipeline is null || _clusterSkinningProgram is null || _device is null
            || _clusterSkinDispatches.Count == 0)
            return;
        commandBuffer.BindComputePipeline(_clusterSkinningPipeline);
        foreach ((MeshClusters clusters, SkinPalette palette) in _clusterSkinDispatches)
        {
            if (clusters.SkinBuffer is null || clusters.Data.VertexCount == 0)
                continue;
            palette.Upload();
            IDescriptorSet set = _clusterSkinningProgram.CreateDescriptorSet(0);
            set.WriteStorageBuffer(0, clusters.VertexBuffer);
            set.WriteStorageBuffer(1, clusters.DeformedVertexBuffer);
            set.WriteStorageBuffer(2, clusters.SkinBuffer);
            set.WriteStorageBuffer(3, palette.Buffer);
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindDescriptorSet(set, 0);
            SkinningConstants constants = new() { VertexCount = (uint)clusters.Data.VertexCount };
            commandBuffer.PushConstants(StructuredSpan(in constants), _clusterSkinningPushStages);
            commandBuffer.Dispatch((uint)((clusters.Data.VertexCount + ClusterSkinningThreadGroupSize - 1)
                / ClusterSkinningThreadGroupSize), 1, 1);
        }
        commandBuffer.MemoryBarrier(
            PipelineStages.ComputeShader, ResourceAccess.ShaderWrite,
            PipelineStages.VertexShader, ResourceAccess.ShaderRead);
    }

    private const int ClusterSkinningThreadGroupSize = 64;

    private IShaderProgram? _pbrVgProgram;
    private IShaderProgram? _pbrRtVgProgram;
    private IShaderProgram? _pbrSsgiVgProgram;
    private IShaderProgram? _pbrRtSsgiVgProgram;
    private IShaderProgram? _rtVgPrepassProgram;
    private IShaderProgram? _rtVgGiPrepassProgram;
    private IGraphicsPipeline? _rtVgPrepassPipeline;
    private IGraphicsPipeline? _rtVgGiPrepassPipeline;
    private IGraphicsPipeline? _pbrVgPipeline;
    private IGraphicsPipeline? _pbrRtVgPipeline;
    private IGraphicsPipeline? _pbrSsgiVgPipeline;
    private IGraphicsPipeline? _pbrRtSsgiVgPipeline;
    private IGraphicsPipeline? _msaaVgForwardPipeline;
    private IGraphicsPipeline? _msaaRtVgForwardPipeline;
    private IGraphicsPipeline? _msaaSsgiVgForwardPipeline;
    private IGraphicsPipeline? _msaaRtSsgiVgForwardPipeline;
    private ShaderStages _vgPushStages = ShaderStages.Vertex | ShaderStages.Fragment;
    private const int VgVisibleSlotCapacity = 1 << 18;
    private IBuffer? _vgVisibleBuffer;
    private int _vgSlots = 1;
    private int _vgFrameSlot;
    private long _virtualGeometryResidencyClock;
    private readonly List<uint> _vgVisibleScratch = [];
    private readonly List<uint> _vgSelectedScratch = [];
    private readonly List<VirtualGeometryDraw> _sceneVgDraws = [];
    private readonly List<VirtualGeometryDraw> _gameVgDraws = [];
    private readonly Dictionary<RenderItem, int> _sceneVgLookup = [];
    private readonly Dictionary<RenderItem, int> _gameVgLookup = [];

    public int VirtualGeometryDrawnItems { get; private set; }

    public int VirtualGeometryVisibleClusters { get; private set; }

    public long VirtualGeometryDrawnTriangles { get; private set; }

    public int VirtualGeometryMaximumCut { get; private set; }

    public bool VirtualGeometryActive { get; private set; }

    private void InitializeVirtualizedGeometry(ShaderProgramDescription description, bool rayTracing, bool ssgi = false)
    {
        if (_device is null)
            return;
        IShaderProgram program = _device.CreateShaderProgram(description);
        if (rayTracing)
        {
            if (ssgi)
                _pbrRtSsgiVgProgram = program;
            else
                _pbrRtVgProgram = program;
        }
        else
        {
            if (ssgi)
                _pbrSsgiVgProgram = program;
            else
                _pbrVgProgram = program;
        }
        _vgPushStages = description.Reflection.PushConstants.Count > 0
            ? description.Reflection.PushConstants[0].Stages
            : ShaderStages.Vertex | ShaderStages.Fragment;
    }

    private IGraphicsPipeline? VirtualGeometryPipeline => MsaaActive
        ? _lastRtMasterEnabled
            ? _ssgiActive ? _msaaRtSsgiVgForwardPipeline : _msaaRtVgForwardPipeline
            : _ssgiActive ? _msaaSsgiVgForwardPipeline : _msaaVgForwardPipeline
        : _lastRtMasterEnabled
            ? _ssgiActive ? _pbrRtSsgiVgPipeline : _pbrRtVgPipeline
            : _ssgiActive ? _pbrSsgiVgPipeline : _pbrVgPipeline;

    private bool VirtualizedGeometrySupported => VirtualizedGeometry.Enabled && VirtualGeometryPipeline is not null;

    private IShaderProgram? VirtualGeometryProgram => _lastRtMasterEnabled
        ? _ssgiActive ? _pbrRtSsgiVgProgram : _pbrRtVgProgram
        : _ssgiActive ? _pbrSsgiVgProgram : _pbrVgProgram;

    private static Dictionary<string, string?> VirtualizedGeometryDefines(Dictionary<string, string?> defines)
    {
        Dictionary<string, string?> copy = new(defines) { ["VIRTUALIZED_GEOMETRY"] = "1" };
        return copy;
    }

    private bool VirtualGeometryDrawsFor(bool gameView, RenderItem item, out VirtualGeometryDraw draw)
    {
        Dictionary<RenderItem, int> lookup = gameView ? _gameVgLookup : _sceneVgLookup;
        if (lookup.TryGetValue(item, out int index))
        {
            draw = (gameView ? _gameVgDraws : _sceneVgDraws)[index];
            return true;
        }
        draw = default;
        return false;
    }

    private void BeginVirtualizedGeometryFrame(int frameSlot, int framesInFlight)
    {
        _vgFrameSlot = Math.Max(0, frameSlot) % Math.Max(1, framesInFlight);
        _vgSlots = Math.Max(1, framesInFlight);
        VirtualGeometryActive = false;
        VirtualGeometryMaximumCut = 0;
        VirtualGeometryDrawnItems = 0;
        VirtualGeometryVisibleClusters = 0;
        VirtualGeometryDrawnTriangles = 0;
        _clusterSkinDispatches.Clear();
        _clusterSelections.Clear();
        ResetHiZFrame();
        Array.Clear(_clusterVisibleUsed);
        Array.Clear(_clusterDrawsUsed);
        _clusterSkinSeen.Clear();
        _sceneVgDraws.Clear();
        _gameVgDraws.Clear();
        _sceneVgLookup.Clear();
        _gameVgLookup.Clear();
    }

    private unsafe void PrepareVirtualizedGeometry(
        List<RayTracingDrawItem> preparedDrawItems,
        bool gameView,
        Camera camera,
        Size2D extent)
    {
        List<VirtualGeometryDraw> draws = gameView ? _gameVgDraws : _sceneVgDraws;
        Dictionary<RenderItem, int> lookup = gameView ? _gameVgLookup : _sceneVgLookup;
        draws.Clear();
        lookup.Clear();
        if (!VirtualizedGeometrySupported || preparedDrawItems.Count == 0 || _device is null || _uniformRing is null)
            return;
        if (!EnsureVirtualGeometryBuffer())
            return;
        ulong viewBase = (ulong)(_vgFrameSlot * 2 + (gameView ? 1 : 0)) * VgVisibleSlotCapacity;
        VirtualizedGeometrySettings settings = VirtualizedGeometry;
        ClusterSelection.View view = new(camera, extent);
        IShaderProgram? program = VirtualGeometryProgram;
        IShaderProgram? prepassProgram = !_lastRtMasterEnabled ? null
            : (gameView ? _gameRtGiSurface : _rtGiSurface) is not null ? _rtVgGiPrepassProgram : _rtVgPrepassProgram;
        _vgVisibleScratch.Clear();
        foreach (RayTracingDrawItem prepared in preparedDrawItems)
        {
            RenderItem item = prepared.Item;
            if (IsTransparentMaterial(item.Material))
                continue;
            Mesh mesh = item.Mesh;
            if (mesh.Clusters is null && ClusterResidencyResolver is not null)
            {
                ClusterResidencyResolver(mesh);
                if (mesh.Clusters is not null)
                    mesh.ClusterStamp = ++_virtualGeometryResidencyClock;
            }
            if (mesh.Clusters is not { } clusters)
                continue;
            float boundsExpansion = VirtualGeometryBoundsExpansion(settings, item.Material);
            MeshClusterData clusterData = clusters.Data;
            if (CanUseBaseMeshForRootCluster(clusterData, mesh.IndexCount, settings.ForcedClusterLevel, boundsExpansion))
                continue;
            if (TryQueueClusterSelection(gameView, view, item, clusters, boundsExpansion, program, prepassProgram, draws, lookup))
                continue;
            ClusterSelection.Result selection = ClusterSelection.Select(
                clusters.Data, view, item.ModelMatrix, settings.MaxPixelsPerEdge, _vgSelectedScratch,
                settings.ForcedClusterLevel, settings.FullDetailDistance, boundsExpansion);
            if (selection.VisibleClusters == 0 || selection.VisibleClusters > VgVisibleSlotCapacity - _vgVisibleScratch.Count)
                continue;
            VirtualGeometryMaximumCut = Math.Max(VirtualGeometryMaximumCut, clusters.Data.Levels - 1);
            if (settings.ForcedClusterLevel < 0 && boundsExpansion == 0f
                && (ulong)selection.MaximumIndexCount * (uint)selection.VisibleClusters >= mesh.IndexCount)
                continue;
            uint visibleBase = (uint)(viewBase + (ulong)_vgVisibleScratch.Count);
            FrameAllocation allocation = _uniformRing.Allocate(MeshClusterConstants.SizeInBytes);
            MeshClusterConstants constants = new()
            {
                IndexStride = selection.MaximumIndexCount,
                VisibleBase = visibleBase,
                ClusterCount = (uint)selection.VisibleClusters,
                Tessellation = boundsExpansion > 0f ? 1u : 0u,
                DisplacementScale = settings.DisplacementScale,
                MaxDisplacement = settings.MaxDisplacement,
            };
            _uniformRing.Write(allocation, StructuredSpan(in constants));
            IDescriptorSet? set = CreateVirtualGeometrySet(program, clusters, allocation);
            if (set is null)
                continue;
            IDescriptorSet? prepassSet = CreateVirtualGeometrySet(prepassProgram, clusters, allocation);
            _vgVisibleScratch.AddRange(_vgSelectedScratch);
            draws.Add(new VirtualGeometryDraw(item, selection.MaximumIndexCount, (uint)selection.VisibleClusters,
                (uint)selection.SelectedTriangles, set, prepassSet));
            lookup[item] = draws.Count - 1;
            VirtualGeometryVisibleClusters += selection.VisibleClusters;
            VirtualGeometryDrawnTriangles += selection.SelectedTriangles;
        }
        if (draws.Count == 0)
            return;
        Span<uint> visible = CollectionsMarshal.AsSpan(_vgVisibleScratch);
        IBuffer visibleBuffer = _vgVisibleBuffer!;
        IntPtr mapped = visible.Length > 0 && _rhi!.Backend == GraphicsBackend.Vulkan ? visibleBuffer.Map() : IntPtr.Zero;
        if (mapped != IntPtr.Zero)
            visible.CopyTo(new Span<uint>((uint*)mapped + (nint)viewBase, visible.Length));
        else if (visible.Length > 0)
            _device.UploadBufferData(visibleBuffer, MemoryMarshal.AsBytes(visible), viewBase * sizeof(uint));
        CollectClusterSkinningDispatches(draws);
        VirtualGeometryActive = true;
        VirtualGeometryDrawnItems += draws.Count;
    }

    private static float VirtualGeometryBoundsExpansion(VirtualizedGeometrySettings settings, Material? material) =>
        settings.Enabled && settings.Tessellation && material?.HeightTexture is not null
            ? MathF.Min(settings.MaxDisplacement, settings.DisplacementScale)
            : 0f;

    private IDescriptorSet? CreateVirtualGeometrySet(IShaderProgram? program, MeshClusters clusters, FrameAllocation allocation, IBuffer? visibility = null)
    {
        if (program is null)
            return null;
        IDescriptorSet set = program.CreateDescriptorSet(2);
        set.WriteUniformBuffer(0, _uniformRing!.Buffer, allocation.Offset, MeshClusterConstants.SizeInBytes);
        set.WriteStorageBuffer(1, clusters.ClusterBuffer);
        set.WriteStorageBuffer(2, clusters.DeformedVertexBuffer);
        set.WriteStorageBuffer(3, clusters.IndexBuffer);
        set.WriteStorageBuffer(4, visibility ?? _vgVisibleBuffer!);
        _frameSets[_activeFrameSlot].Add(set);
        return set;
    }

    private bool EnsureVirtualGeometryBuffer()
    {
        if (_vgVisibleBuffer is not null)
            return true;
        try
        {
            _vgVisibleBuffer = _device!.CreateBuffer(new BufferDescription
            {
                Size = (ulong)VgVisibleSlotCapacity * (ulong)_vgSlots * 2UL * sizeof(uint),
                Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
                ElementStride = sizeof(uint),
                Memory = MemoryUsage.CpuToGpu,
            });
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException
            or InvalidOperationException)
        {
            return false;
        }
    }

    private void AddVirtualGeometryTriangles(bool gameView, uint triangles)
    {
        if (_editorMode && !gameView)
            SceneDrawnTriangleCount += triangles;
        else
            GameDrawnTriangleCount += triangles;
    }

    private IDescriptorSet? CreateVirtualGeometryFrameSet(
        bool gameView,
        FrameAllocation cameraAllocation,
        FrameAllocation shadowAllocation,
        RenderGraphResource shadowDepth)
    {
        if ((gameView ? _gameVgDraws : _sceneVgDraws).Count == 0 || _device is null || _uniformRing is null || _graph is null || _iblResources is null)
            return null;
        IShaderProgram? program = VirtualGeometryProgram;
        if (program is null)
            return null;
        IDescriptorSet frameSet = program.CreateDescriptorSet(0);
        frameSet.WriteUniformBuffer(0, _uniformRing.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
        frameSet.WriteUniformBuffer(1, _uniformRing.Buffer, shadowAllocation.Offset, (ulong)Marshal.SizeOf<ShadowData>());
        frameSet.WriteTexture(2, _graph.GetTexture(shadowDepth));
        frameSet.WriteSampler(3, _shadowCompareSampler!);
        BindClusteredLighting(frameSet, gameView, 4, 11, 12);
        frameSet.WriteTexture(5, _iblResources.Irradiance);
        frameSet.WriteTexture(6, _iblResources.PrefilteredSpecular);
        frameSet.WriteTexture(7, _iblResources.BrdfLut);
        frameSet.WriteSampler(8, _iblResources.Sampler);
        if (_lastRtMasterEnabled)
        {
            frameSet.WriteTexture(9, _graph.GetTexture(gameView ? _gameRtResolvedVisibility! : _rtResolvedVisibility!));
            FrameAllocation control = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
            frameSet.WriteUniformBuffer(10, _uniformRing.Buffer, control.Offset, (ulong)RtShadowControl.SizeInBytes);
        }
        _frameSets[_activeFrameSlot].Add(frameSet);
        return frameSet;
    }

    private void DrawVirtualizedGeometry(
        ICommandBuffer commandBuffer,
        VirtualGeometryDraw draw,
        IDescriptorSet frameSet)
    {
        commandBuffer.BindDescriptorSet(frameSet, 0);
        IShaderProgram? program = VirtualGeometryProgram;
        if (program is null)
            return;
        Material material = draw.Item.Material;
        commandBuffer.BindDescriptorSet(GetMaterialSet(material, program, virtualGeometry: true), 1);
        commandBuffer.BindDescriptorSet(draw.Set, 2);
        IssueClusterDraw(commandBuffer, draw);
    }

    private IDescriptorSet CreateVirtualGeometryMaterialSet(IShaderProgram program, Material material)
    {
        IDescriptorSet set = program.CreateDescriptorSet(1);
        set.WriteUniformBuffer(0, material.ParamsBuffer);
        set.WriteSampler(6, _linearSampler!);
        WriteVirtualGeometryMaterialTextures(set, material.ResolveTextures(_defaultMaterialTextures!));
        return set;
    }

    private void DisposeVirtualizedGeometry()
    {
        DisposeClusterSelection();
        _clusterSkinningPipeline?.Dispose();
        _clusterSkinningProgram?.Dispose();
        _clusterSkinningPipeline = null;
        _clusterSkinningProgram = null;
        _clusterSkinDispatches.Clear();
        _rtVgPrepassPipeline?.Dispose();
        _rtVgGiPrepassPipeline?.Dispose();
        _rtVgPrepassProgram?.Dispose();
        _rtVgGiPrepassProgram?.Dispose();
        _pbrVgPipeline?.Dispose();
        _pbrRtVgPipeline?.Dispose();
        _pbrSsgiVgPipeline?.Dispose();
        _pbrRtSsgiVgPipeline?.Dispose();
        _pbrVgPipeline = null;
        _pbrRtVgPipeline = null;
        _pbrSsgiVgPipeline = null;
        _pbrRtSsgiVgPipeline = null;
        _msaaVgForwardPipeline = null;
        _msaaRtVgForwardPipeline = null;
        _msaaSsgiVgForwardPipeline = null;
        _msaaRtSsgiVgForwardPipeline = null;
        _pbrVgProgram?.Dispose();
        _pbrVgProgram = null;
        _pbrRtVgProgram?.Dispose();
        _pbrRtVgProgram = null;
        _pbrSsgiVgProgram?.Dispose();
        _pbrSsgiVgProgram = null;
        _pbrRtSsgiVgProgram?.Dispose();
        _pbrRtSsgiVgProgram = null;
        _vgVisibleBuffer?.Dispose();
        _vgVisibleBuffer = null;
        _sceneVgDraws.Clear();
        _gameVgDraws.Clear();
        _sceneVgLookup.Clear();
        _gameVgLookup.Clear();
    }
}
