using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private const int MaxClusterLights = 1 << 21;
    private const int InitialClusterLightCapacity = 64;
    private const int ClusterTileLimit = 128;
    private const int ClusterGroupWidth = 8;
    private const int ClusterStatsStride = 4 * sizeof(uint);
    private const int ClusterStatsMaxBytes = ClusterTileLimit / ClusterGroupWidth * (ClusterTileLimit / ClusterGroupWidth)
        * ClusteredLightConstants.SliceCount * ClusterStatsStride;

    private sealed class ClusterDiagnostics(IBuffer readback)
    {
        public IBuffer Readback { get; } = readback;
        public int GroupCount;
        public int UploadedLightCount;
    }

    private ClusterDiagnostics[,]? _clusterDiagnostics;
    private RenderGraphBufferResource? _sceneClusterReadback;
    private RenderGraphBufferResource? _gameClusterReadback;
    private readonly List<Light> _clusteredLights = [];
    private GpuLight[] _gpuLights = [];
    private IBuffer?[] _clusterLightBuffers = [];
    private int _clusterLightCapacity = InitialClusterLightCapacity;
    private int _directionalLightCount;
    private int _directionalShadowLightIndex = -1;
    private bool _clusterReferenceLighting;
    private IShaderProgram? _clusterLightProgram;
    private IComputePipeline? _clusterLightPipeline;
    private RenderGraphBufferResource? _clusterLightInput;
    private RenderGraphBufferResource? _sceneClusterLists;
    private RenderGraphBufferResource? _gameClusterLists;
    private FrameAllocation _sceneClusterAllocation;
    private FrameAllocation _gameClusterAllocation;

    private void InitializeClusteredLighting()
    {
        _clusterReferenceLighting = Environment.GetEnvironmentVariable("ENGINE_FORWARD_PLUS_REFERENCE") == "1";
        _clusterLightBuffers = new IBuffer?[_frameSets.Length];
        _clusterLightBuffers[0] = CreateClusterLightBuffer(_clusterLightCapacity);
        if (!_device!.Features.SupportsCompute)
            return;
        if (Environment.GetEnvironmentVariable("ENGINE_FORWARD_PLUS_DEBUG") == "1")
        {
            _clusterDiagnostics = new ClusterDiagnostics[2, _frameSets.Length];
            for (int view = 0; view < 2; view++)
            for (int frame = 0; frame < _frameSets.Length; frame++)
                _clusterDiagnostics[view, frame] = new ClusterDiagnostics(_device.CreateBuffer(new BufferDescription
                {
                    Size = ClusterStatsMaxBytes,
                    Usage = BufferUsage.TransferDestination,
                    Memory = MemoryUsage.GpuToCpu,
                }));
        }
        _clusterLightProgram = _device!.CreateShaderProgram(_compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, "ClusteredLightCull.slang"), [(ShaderStage.Compute, "csMain")]));
        _clusterLightPipeline = _device.CreateComputePipeline(new ComputePipelineDescription
        {
            Name = "ClusteredLightCull",
            ShaderProgram = _clusterLightProgram,
        });
    }

    private IBuffer CreateClusterLightBuffer(int capacity) => _device!.CreateBuffer(new BufferDescription
    {
        Size = (ulong)capacity * (ulong)GpuLight.SizeInBytes,
        Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
        Memory = _rhi!.Backend is GraphicsBackend.Vulkan or GraphicsBackend.DirectX12 && capacity <= InitialClusterLightCapacity
            ? MemoryUsage.CpuToGpu : MemoryUsage.GpuOnly,
        ElementStride = (uint)GpuLight.SizeInBytes,
    });

    private static int ClusterTileSizeFor(Size2D extent) =>
        Math.Max(ClusteredLightConstants.TileSize, (Math.Max(extent.Width, extent.Height) + ClusterTileLimit - 1) / ClusterTileLimit);

    private static int ClusterTileCount(int length, int tileSize) =>
        (Math.Max(1, length) + tileSize - 1) / tileSize;

    private void DeclareClusterLightInput()
    {
        _clusterLightInput = _graph!.ImportBuffer("SceneLights", _clusterLightBuffers[0]!);
    }

    private RenderGraphBufferResource AddClusterLightCullPass(RenderGraphPass forward, Size2D extent, bool gameView)
    {
        int tileSize = ClusterTileSizeFor(extent);
        int tilesX = ClusterTileCount(extent.Width, tileSize);
        int tilesY = ClusterTileCount(extent.Height, tileSize);
        string name = gameView ? "GameClusteredLighting" : "SceneClusteredLighting";
        RenderGraphBufferResource lists = _graph!.DeclareTransientBuffer(name + "Lists", new BufferDescription
        {
            Size = (ulong)tilesX * (ulong)tilesY * ClusteredLightConstants.SliceCount
                * (ClusteredLightConstants.ListCapacity + 1) * sizeof(uint),
            Usage = BufferUsage.Storage,
            Memory = MemoryUsage.GpuOnly,
            ElementStride = sizeof(uint),
        });
        int groupsX = (tilesX + ClusterGroupWidth - 1) / ClusterGroupWidth;
        int groupsY = (tilesY + ClusterGroupWidth - 1) / ClusterGroupWidth;
        int groupCount = groupsX * groupsY * ClusteredLightConstants.SliceCount;
        ulong statsBytes = (ulong)groupCount * ClusterStatsStride;
        RenderGraphBufferResource statistics = _graph.DeclareTransientBuffer(name + "Stats", new BufferDescription
        {
            Size = _clusterDiagnostics is null ? ClusterStatsStride : statsBytes,
            Usage = BufferUsage.Storage,
            Memory = MemoryUsage.GpuOnly,
            ElementStride = ClusterStatsStride,
        });
        RenderGraphPass cull = _graph.AddComputePassBefore(forward, name, (commandBuffer, graph) =>
        {
            if (_clusterLightPipeline is null)
                return;
            commandBuffer.BindComputePipeline(_clusterLightPipeline);
            IDescriptorSet set = _clusterLightProgram!.CreateDescriptorSet(0);
            WriteClusterConstants(set, gameView, 0);
            set.WriteStorageBuffer(1, graph.GetBuffer(_clusterLightInput!));
            set.WriteStorageBuffer(2, graph.GetBuffer(lists));
            set.WriteStorageBuffer(3, graph.GetBuffer(statistics));
            _frameSets[_activeFrameSlot].Add(set);
            commandBuffer.BindDescriptorSet(set, 0);
            commandBuffer.Dispatch((uint)groupsX, (uint)groupsY, ClusteredLightConstants.SliceCount);
        });
        cull.ShouldExecute = () => !_clusterReferenceLighting && (forward.ShouldExecute?.Invoke() ?? true);
        _graph.ReadsStorage(cull, _clusterLightInput!, PipelineStages.ComputeShader);
        _graph.WritesStorage(cull, lists, PipelineStages.ComputeShader);
        _graph.WritesStorage(cull, statistics, PipelineStages.ComputeShader);
        if (_clusterDiagnostics is not null)
        {
            int view = gameView ? 1 : 0;
            RenderGraphBufferResource readback = _graph.ImportBuffer(name + "Readback", _clusterDiagnostics[view, 0].Readback,
                RenderGraphMemoryState.Undefined, new RenderGraphMemoryState(PipelineStages.Host, ResourceAccess.HostRead));
            if (gameView)
                _gameClusterReadback = readback;
            else
                _sceneClusterReadback = readback;
            RenderGraphPass copy = _graph.AddTransferPassBefore(forward, name + "Readback", (commandBuffer, graph) =>
            {
                ClusterDiagnostics frame = _clusterDiagnostics[view, _activeFrameSlot];
                commandBuffer.CopyBufferToBuffer(graph.GetBuffer(statistics), graph.GetBuffer(readback), statsBytes);
                frame.GroupCount = groupCount;
                frame.UploadedLightCount = _activeLights.Count;
            });
            copy.ShouldExecute = cull.ShouldExecute;
            _graph.ReadsTransfer(copy, statistics);
            _graph.WritesTransfer(copy, readback);
        }
        _graph.ReadsStorage(forward, _clusterLightInput!, PipelineStages.FragmentShader);
        _graph.ReadsStorage(forward, lists, PipelineStages.FragmentShader);
        return lists;
    }

    private void DeclareClusterLightReads(RenderGraphPass pass, bool gameView)
    {
        _graph!.ReadsStorage(pass, _clusterLightInput!, PipelineStages.FragmentShader);
        _graph.ReadsStorage(pass, (gameView ? _gameClusterLists : _sceneClusterLists)!, PipelineStages.FragmentShader);
    }

    private void WriteClusterConstants(IDescriptorSet set, bool gameView, uint binding)
    {
        FrameAllocation allocation = gameView ? _gameClusterAllocation : _sceneClusterAllocation;
        set.WriteUniformBuffer(binding, _uniformRing!.Buffer, allocation.Offset, ClusteredLightConstants.SizeInBytes);
    }

    private void BindClusteredLighting(IDescriptorSet set, bool gameView, uint lightsBinding, uint constantsBinding, uint listBinding)
    {
        set.WriteStorageBuffer(lightsBinding, _graph!.GetBuffer(_clusterLightInput!));
        WriteClusterConstants(set, gameView, constantsBinding);
        set.WriteStorageBuffer(listBinding, _graph.GetBuffer((gameView ? _gameClusterLists : _sceneClusterLists)!));
    }

    private FrameAllocation AllocateClusterConstants(Camera camera, Matrix4x4 viewProjection, Size2D extent)
    {
        int tileSize = ClusterTileSizeFor(extent);
        float nearPlane = Math.Max(camera.NearPlane, 1e-4f);
        ClusteredLightConstants constants = new()
        {
            CameraPositionNear = new Vector4(camera.Position, nearPlane),
            CameraForwardFar = new Vector4(camera.Forward, Math.Max(camera.FarPlane, nearPlane * 1.001f)),
            ExtentAndTileCounts = new Vector4(extent.Width, extent.Height,
                ClusterTileCount(extent.Width, tileSize), ClusterTileCount(extent.Height, tileSize)),
            Counts = new Vector4(_activeLights.Count, _directionalLightCount, tileSize, _clusterLightPipeline is null || _clusterReferenceLighting ? 1f : _clusterDiagnostics is null ? 0f : 2f),
            ViewProjection = viewProjection,
        };
        FrameAllocation allocation = _uniformRing!.Allocate(ClusteredLightConstants.SizeInBytes);
        _uniformRing.Write(allocation, StructuredSpan(in constants));
        return allocation;
    }

    private static bool IsActiveClusterLight(Light light)
    {
        if (!float.IsFinite(light.Intensity) || light.Intensity <= 0f ||
            !IsFiniteLightVector(light.Color) || !IsFiniteLightVector(light.DirectionOrPosition))
            return false;
        return light.Type switch
        {
            LightType.Directional => light.DirectionOrPosition.LengthSquared > 1e-8f,
            LightType.Point => float.IsFinite(light.Range) && light.Range > 0f,
            LightType.Spot => float.IsFinite(light.Range) && light.Range > 0f &&
                IsFiniteLightVector(light.Direction) && light.Direction.LengthSquared > 1e-8f,
            _ => false,
        };
    }

    private static bool IsFiniteLightVector(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private unsafe void UploadClusterLights()
    {
        int count = _activeLights.Count;
        if (count > MaxClusterLights)
            throw new InvalidOperationException($"Forward+ supports at most {MaxClusterLights} active lights in one scene.");
        int requiredCapacity = Math.Max(1, count);
        if (_clusterLightCapacity < requiredCapacity)
            _clusterLightCapacity = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)requiredCapacity);
        IBuffer? buffer = _clusterLightBuffers[_activeFrameSlot];
        if (buffer is null || buffer.Size / (ulong)GpuLight.SizeInBytes < (ulong)_clusterLightCapacity)
        {
            IBuffer replacement = CreateClusterLightBuffer(_clusterLightCapacity);
            buffer?.Dispose();
            _clusterLightBuffers[_activeFrameSlot] = buffer = replacement;
        }
        if (_gpuLights.Length < requiredCapacity)
            Array.Resize(ref _gpuLights, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)requiredCapacity));
        for (int index = 0; index < count; index++)
        {
            int shadowSlot = index == _currentShadowData.LightIndex ? 0 : index == _rtPointLightIndex ? 1 : -1;
            _gpuLights[index] = GpuLight.FromLight(_activeLights[index], shadowSlot);
        }
        RenderGraphMemoryState state = new(PipelineStages.Transfer, ResourceAccess.TransferWrite);
        IntPtr mapped = buffer.Memory == MemoryUsage.CpuToGpu ? buffer.Map() : IntPtr.Zero;
        if (mapped != IntPtr.Zero)
        {
            state = new(PipelineStages.Host, ResourceAccess.HostWrite);
            if (count > 0)
                _gpuLights.AsSpan(0, count).CopyTo(new Span<GpuLight>((void*)mapped, count));
            buffer.Unmap();
        }
        else if (count > 0)
            _device!.UploadBufferData(buffer, MemoryMarshal.AsBytes(_gpuLights.AsSpan(0, count)));
        _graph!.RefreshImportedBufferShape(_clusterLightInput!, buffer, state);
    }

    private void ReportClusterGpuTiming(GpuFrameTiming frame)
    {
        if (_clusterDiagnostics is null)
            return;
        foreach (GpuPassTiming pass in frame.Passes)
        {
            if (pass.Name is "SceneClusteredLighting" or "GameClusteredLighting" or "ForwardPass" or "GameForward"
                or "SceneTransparent" or "GameTransparent")
                _log!.Debug($"Forward+ GPU {pass.Name}: {pass.Milliseconds:F3} ms");
        }
    }

    private unsafe void PrepareClusterDiagnostics()
    {
        if (_clusterDiagnostics is null)
            return;
        for (int view = 0; view < 2; view++)
        {
            ClusterDiagnostics frame = _clusterDiagnostics[view, _activeFrameSlot];
            if (frame.GroupCount > 0)
            {
                ulong lightReferences = 0;
                uint maximum = 0;
                int overflow = 0;
                int clusters = 0;
                uint* statistics = (uint*)frame.Readback.Map();
                try
                {
                    for (int group = 0; group < frame.GroupCount; group++, statistics += 4)
                    {
                        lightReferences += statistics[0];
                        maximum = Math.Max(maximum, statistics[1]);
                        overflow += (int)statistics[2];
                        clusters += (int)statistics[3];
                    }
                }
                finally
                {
                    frame.Readback.Unmap();
                }
                string name = view == 0 ? "Scene" : "Game";
                _log!.Debug($"{name} Forward+ lights {frame.UploadedLightCount}, clusters {clusters}, local average {(double)lightReferences / Math.Max(1, clusters):F2}, max {maximum}, overflow {overflow}");
                frame.GroupCount = 0;
            }
            RenderGraphBufferResource? resource = view == 0 ? _sceneClusterReadback : _gameClusterReadback;
            if (resource is not null)
                _graph!.RebindImportedBuffer(resource, frame.Readback);
        }
    }

    private void DisposeClusteredLighting()
    {
        _clusterLightPipeline?.Dispose();
        _clusterLightProgram?.Dispose();
        if (_clusterDiagnostics is not null)
            foreach (ClusterDiagnostics? frame in _clusterDiagnostics)
                frame?.Readback.Dispose();
        foreach (IBuffer? buffer in _clusterLightBuffers)
            buffer?.Dispose();
    }
}
