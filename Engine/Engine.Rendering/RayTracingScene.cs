using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct RayTracingVertexData
{
    public Vector4 Position;
    public Vector4 Normal;
    public Vector4 Tangent;
    public Vector4 Uv;
}

[StructLayout(LayoutKind.Sequential)]
public struct RayTracingSurfaceData
{
    public Matrix4x4 Model;
    public Matrix4x4 InverseModel;
    public uint VertexOffset;
    public uint IndexOffset;
    public uint TextureOffset;
    public uint Padding;
    public MaterialData Material;
    public Vector4 Padding1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RayTracingTerrainData
{
    public TerrainLayerConstants Parameters;
    public uint LayerOffset;
    public uint WeightTexture;
    public uint Padding0;
    public uint Padding1;
}

public readonly record struct RayTracingDrawItem(RenderItem Item, Mesh Mesh)
{
    internal IBuffer? TerrainMorphOffsets { get; init; }
    internal float TerrainMorph { get; init; }
}

public sealed class RayTracingScene : IDisposable
{
    internal sealed class Geometry : IDisposable
    {
        public required Mesh Mesh;
        public required IDisposable Lease;
        public required IAccelerationStructure Structure;
        public required AccelerationStructureBuildDescription Description;
        public required ulong UpdateScratchSize;
        public int References;

        public void Dispose()
        {
            Structure.Dispose();
            Lease.Dispose();
        }
    }

    internal sealed class DynamicGeometry : IDisposable
    {
        public required Mesh Mesh;
        public required IDisposable Lease;
        public required IAccelerationStructure Structure;
        public required AccelerationStructureBuildDescription Description;
        public required ulong UpdateScratchSize;
        public int RefitGeneration = -1;

        public void Dispose()
        {
            Structure.Dispose();
            Lease.Dispose();
        }
    }

    public sealed class FrameResources : IDisposable
    {
        private readonly List<Geometry> _geometries = [];
        public IAccelerationStructure? TopLevel { get; internal set; }
        public IBuffer? Instances { get; internal set; }
        public IBuffer? Scratch { get; internal set; }
        public IBuffer? Vertices { get; internal set; }
        public IBuffer? Indices { get; internal set; }
        public IBuffer? Surfaces { get; internal set; }
        public IBuffer? GeometryScratch { get; internal set; }
        public AccelerationStructureBuildDescription? BuildDescription { get; internal set; }
        public ulong ScratchOffset { get; internal set; }
        public ulong GeometryScratchOffset { get; internal set; }
        public uint InstanceCount { get; internal set; }
        public uint InstanceCapacity { get; internal set; }
        public IReadOnlyList<ITexture> Textures { get; internal set; } = [];
        internal IReadOnlyList<ITexture> TerrainTextures = [];
        internal IBuffer? TerrainLayers;
        internal IBuffer? Terrains;
        internal byte[] TerrainLayerBytes = [];
        internal byte[] TerrainBytes = [];
        internal ShadingInput[] ShadingInputs = [];
        internal ShadingInput[] ShadingScratch = [];
        internal int ShadingInputCount = -1;
        internal long SamplingRevision = -1;
        internal void ClearShadingSets()
        {
            foreach (ShadingSet set in _shadingSets.Values)
                set.Set.Dispose();
            _shadingSets.Clear();
        }
        private readonly Dictionary<IShaderProgram, ShadingSet> _shadingSets = [];

        private sealed record ShadingSet(IBuffer Surfaces, IBuffer Vertices, IBuffer Indices,
            IReadOnlyList<ITexture> Textures, ISampler Sampler, IDescriptorSet Set);

        internal IDescriptorSet GetShadingSet(IShaderProgram program, ISampler sampler, ITexture fallback)
        {
            if (_shadingSets.TryGetValue(program, out ShadingSet? cached))
            {
                if (cached.Surfaces == Surfaces && cached.Vertices == Vertices && cached.Indices == Indices
                    && cached.Textures == Textures && cached.Sampler == sampler)
                    return cached.Set;
                _shadingSets.Remove(program);
                cached.Set.Dispose();
            }
            IDescriptorSet set = program.CreateDescriptorSet(1);
            try
            {
                set.WriteStorageBuffer(0, Surfaces!);
                set.WriteStorageBuffer(1, Vertices!);
                set.WriteStorageBuffer(2, Indices!);
                set.WriteTextureArray(3, Textures.Count > 0 ? Textures : [fallback]);
                set.WriteSampler(4, sampler);
                set.WriteStorageBuffer(5, TerrainLayers!);
                set.WriteStorageBuffer(6, Terrains!);
                set.WriteTextureArray(7, TerrainTextures);
                _shadingSets.Add(program, new ShadingSet(Surfaces!, Vertices!, Indices!, Textures, sampler, set));
                return set;
            }
            catch
            {
                set.Dispose();
                throw;
            }
        }

        internal bool CanUpdate;
        internal Mesh[] MeshOrder = [];
        internal RenderItem[] ItemOrder = [];
        internal Mesh[] ShadingMeshOrder = [];
        internal Mesh[] DynamicMeshes = [];
        internal Dictionary<Mesh, DynamicGeometry> DynamicGeometry = [];
        internal Dictionary<Mesh, (uint Vertex, uint Index)> ShadingOffsets = [];
        internal int UploadedShadingVertices;
        internal int UploadedShadingIndices;
        internal RayTracingInstance[] InstanceData = [];
        internal RayTracingSurfaceData[] SurfaceData = [];
        internal bool InstancesHostWritten;
        internal bool SurfacesHostWritten;
        internal bool TerrainHostWritten;

        internal void ReleaseGeometry()
        {
            foreach (Geometry geometry in _geometries)
                geometry.References--;
            _geometries.Clear();
        }

        internal void AddGeometry(Geometry geometry)
        {
            geometry.References++;
            _geometries.Add(geometry);
        }

        public void Dispose()
        {
            foreach (ShadingSet shading in _shadingSets.Values)
                shading.Set.Dispose();
            _shadingSets.Clear();
            ReleaseGeometry();
            foreach (DynamicGeometry geometry in DynamicGeometry.Values)
                geometry.Dispose();
            DynamicGeometry.Clear();
            TopLevel?.Dispose();
            Instances?.Dispose();
            Scratch?.Dispose();
            Vertices?.Dispose();
            Indices?.Dispose();
            Surfaces?.Dispose();
            GeometryScratch?.Dispose();
            TerrainLayers?.Dispose();
            Terrains?.Dispose();
            TopLevel = null;
            Instances = null;
            Scratch = null;
            Vertices = null;
            Indices = null;
            Surfaces = null;
            GeometryScratch = null;
            TerrainLayers = null;
            Terrains = null;
            BuildDescription = null;
            CanUpdate = false;
            MeshOrder = [];
            ItemOrder = [];
            ShadingMeshOrder = [];
            DynamicMeshes = [];
            DynamicGeometry.Clear();
            ShadingOffsets.Clear();
            InstanceData = [];
            InstanceCapacity = 0;
            SurfaceData = [];
            Textures = [];
            TerrainTextures = [];
            TerrainLayerBytes = [];
            TerrainBytes = [];
            ShadingInputs = [];
            ShadingScratch = [];
            ShadingInputCount = -1;
            SamplingRevision = -1;
            InstancesHostWritten = false;
            SurfacesHostWritten = false;
            GeometryScratchOffset = 0;
        }
    }

    private const uint TopLevelCapacityMinimum = 256;
    private readonly IDevice _device;
    private readonly Action<IDisposable>? _retireResource;
    private readonly int _materialTextureCapacity;
    private readonly Dictionary<Mesh, Geometry> _geometry = [];
    private readonly FrameResources[] _frames;
    private readonly MaterialDefaultTextures _defaults;
    private readonly ITexture _terrainFallback;
    private Mesh[] _activeMeshes = [];
    private RenderItem[] _activeItems = [];
    private readonly Queue<Mesh> _pendingGeometry = new();
    private readonly HashSet<Mesh> _pendingGeometrySet = [];
    private readonly Dictionary<Mesh, (uint Vertex, uint Index)> _shadingOffsets = [];
    private readonly List<RayTracingVertexData> _shadingVertices = [];
    private readonly List<uint> _shadingIndices = [];
    private bool _disposed;

    public float GeometryBuildBudgetMs { get; set; }

    public int PendingGeometryBuilds => _pendingGeometry.Count;

    public double LastGeometryBuildMilliseconds { get; private set; }

    public bool HasGeometry(Mesh mesh)
    {
        if (_geometry.ContainsKey(mesh))
            return true;
        foreach (FrameResources frame in _frames)
        {
            if (frame.DynamicGeometry.ContainsKey(mesh))
                return true;
        }
        return false;
    }

    public void PumpGeometryBuilds(float budgetMilliseconds)
    {
        if (_pendingGeometry.Count == 0)
            return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        int built = 0;
        List<IBuffer> scratchBuffers = [];
        _device.FlushUploads();
        using ICommandBuffer commandBuffer = _device.CreateCommandBuffer();
        commandBuffer.Begin();
        bool submitted = false;
        try
        {
            while (_pendingGeometry.Count > 0)
            {
                if (built > 0 && budgetMilliseconds > 0f && !float.IsPositiveInfinity(budgetMilliseconds)
                    && System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds >= budgetMilliseconds)
                    break;
                Mesh mesh = _pendingGeometry.Dequeue();
                _pendingGeometrySet.Remove(mesh);
                if (mesh.IsDisposed || _geometry.ContainsKey(mesh))
                    continue;
                _geometry[mesh] = BuildGeometry(mesh, dynamic: false, commandBuffer, scratchBuffers);
                built++;
                if (budgetMilliseconds <= 0f)
                    break;
            }
            commandBuffer.End();
            if (built > 0)
            {
                _device.Submit(commandBuffer);
                submitted = true;
            }
        }
        finally
        {
            RetireScratchBuffers(scratchBuffers, submitted);
        }
        if (built > 0)
            LastGeometryBuildMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    private void RetireScratchBuffer(IBuffer buffer, bool submitted)
    {
        if (submitted && _retireResource is { } retireResource)
            retireResource(buffer);
        else
        {
            if (submitted)
                _device.WaitIdle();
            buffer.Dispose();
        }
    }

    private void RetireScratchBuffers(List<IBuffer> buffers, bool submitted)
    {
        if (buffers.Count == 0)
            return;
        if (submitted && _retireResource is { } retireResource)
        {
            foreach (IBuffer buffer in buffers)
                retireResource(buffer);
            return;
        }
        if (submitted)
            _device.WaitIdle();
        foreach (IBuffer buffer in buffers)
            buffer.Dispose();
    }

    private void QueueGeometryBuild(Mesh mesh)
    {
        if (_geometry.ContainsKey(mesh) || !_pendingGeometrySet.Add(mesh))
            return;
        _pendingGeometry.Enqueue(mesh);
    }

    public long GeometryRevision { get; private set; }
    public int BottomLevelBuildCount { get; private set; }
    public int BottomLevelRefitCount { get; private set; }
    public int TopLevelBuildCount { get; private set; }
    public int TopLevelUpdateCount { get; private set; }

    public bool DynamicGeometryEnabled { get; set; } = true;
    public IReadOnlyList<Mesh> GeometryMeshes => _activeMeshes;

    public RayTracingScene(IDevice device, int framesInFlight, MaterialDefaultTextures defaults, int materialTextureCapacity,
        Action<IDisposable>? retireResource = null)
    {
        if (!device.Features.SupportsAccelerationStructures || !device.Features.SupportsRayTracing)
            throw new NotSupportedException("Ray tracing scene requires enabled acceleration structures and pipelines.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesInFlight);
        if (materialTextureCapacity < RayTracingTextureCapacity.TexturesPerMaterial
            || materialTextureCapacity % RayTracingTextureCapacity.TexturesPerMaterial != 0)
            throw new ArgumentOutOfRangeException(nameof(materialTextureCapacity));
        _device = device;
        _retireResource = retireResource;
        _defaults = defaults;
        _terrainFallback = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(1, 1), Format = TextureFormat.R8G8B8A8UNorm,
            Dimension = TextureDimension.Texture2DArray, ArrayLayers = 1,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        device.UploadTextureData(_terrainFallback, new byte[] { 255, 0, 0, 0 });
        _materialTextureCapacity = materialTextureCapacity;
        _frames = Enumerable.Range(0, framesInFlight).Select(_ => new FrameResources()).ToArray();
    }

    internal int MaterialTextureCapacity => _materialTextureCapacity;

    public FrameResources GetFrame(int slot) => _frames[slot];

    public bool Prepare(int slot, IReadOnlyList<RenderItem> items, bool prepareMaterials) =>
        Prepare(slot, items.Select(item => new RayTracingDrawItem(item, item.Mesh)).ToArray(), prepareMaterials);

    public bool Prepare(int slot, IReadOnlyList<RayTracingDrawItem> items, bool prepareMaterials)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_frames.Length);
        if ((uint)slot >= (uint)_frames.Length)
            throw new ArgumentOutOfRangeException(nameof(slot));
        ArgumentNullException.ThrowIfNull(items);
        FrameResources frame = _frames[slot];
        frame.ReleaseGeometry();
        List<RayTracingDrawItem> validDraws = [];
        List<Matrix4x4> models = [];
        List<Matrix4x4> inverseModels = [];
        foreach (RayTracingDrawItem draw in items)
        {
            if (draw.Mesh.IsDisposed || draw.Item.RenderingMode.RayTracingMask() == 0 || draw.Mesh.IndexCount < 3)
                continue;
            Matrix4x4 model = draw.Item.ModelMatrix;
            if (!TryInvert(model, out Matrix4x4 inverseModel))
                continue;
            validDraws.Add(draw);
            models.Add(model);
            inverseModels.Add(inverseModel);
        }
        foreach (RayTracingDrawItem draw in validDraws)
        {
            if (!IsDynamicMesh(draw.Mesh))
                QueueGeometryBuild(draw.Mesh);
        }
        PumpGeometryBuilds(GeometryBuildBudgetMs <= 0f ? float.PositiveInfinity : GeometryBuildBudgetMs);
        if (_pendingGeometry.Count > 0)
            return false;
        List<RayTracingDrawItem> usable = [];
        List<Matrix4x4> usableModels = [];
        List<Matrix4x4> usableInverseModels = [];
        for (int index = 0; index < validDraws.Count; index++)
        {
            RayTracingDrawItem draw = validDraws[index];
            if (!IsDynamicMesh(draw.Mesh) && !HasGeometry(draw.Mesh))
                continue;
            usable.Add(draw);
            usableModels.Add(models[index]);
            usableInverseModels.Add(inverseModels[index]);
        }
        RayTracingDrawItem[] validItems = usable.ToArray();
        models.Clear();
        models.AddRange(usableModels);
        inverseModels.Clear();
        inverseModels.AddRange(usableInverseModels);
        Mesh[] meshes = validItems.Select(draw => draw.Mesh).Distinct().ToArray();
        RenderItem[] itemOrder = validItems.Select(draw => draw.Item).ToArray();
        bool changed = !_activeItems.SequenceEqual(itemOrder);
        List<Mesh> dynamicMeshes = [];
        foreach (Mesh mesh in meshes)
        {
            if (IsDynamicMesh(mesh))
            {
                if (!frame.DynamicGeometry.ContainsKey(mesh))
                    frame.DynamicGeometry[mesh] = BuildDynamicGeometry(mesh);
                dynamicMeshes.Add(mesh);
                continue;
            }
        }
        if (changed)
        {
            _activeItems = itemOrder;
            GeometryRevision++;
        }
        _activeMeshes = meshes;
        foreach (Mesh mesh in meshes)
        {
            if (!frame.DynamicGeometry.ContainsKey(mesh))
                frame.AddGeometry(_geometry[mesh]);
        }
        HashSet<Mesh> active = meshes.ToHashSet();
        foreach (Mesh mesh in _geometry.Keys.Where(mesh => !active.Contains(mesh) && _geometry[mesh].References == 0).ToArray())
        {
            _geometry[mesh].Dispose();
            _geometry.Remove(mesh);
        }
        if ((uint)validItems.Length > frame.InstanceCapacity)
            frame.InstanceCapacity = Math.Max(TopLevelCapacityMinimum, (uint)validItems.Length + (uint)validItems.Length / 2);
        uint capacity = validItems.Length == 0 ? 0 : frame.InstanceCapacity;
        RayTracingInstance[] instances = new RayTracingInstance[capacity];
        for (int index = 0; index < validItems.Length; index++)
        {
            RayTracingDrawItem draw = validItems[index];
            instances[index] = RayTracingInstance.Create(models[index], (uint)index, draw.Item.RenderingMode.RayTracingMask(), 0,
                RayTracingInstanceFlags.TriangleFacingCullDisable, BottomLevelAddress(frame, draw.Mesh));
        }
        if (validItems.Length > 0)
            instances.AsSpan(validItems.Length).Fill(RayTracingInstance.Create(Matrix4x4.Identity, 0, 0, 0,
                RayTracingInstanceFlags.TriangleFacingCullDisable, BottomLevelAddress(frame, validItems[0].Mesh)));
        bool instancesReallocated = EnsureBuffer(frame.Instances, Math.Max(64UL, checked((ulong)capacity * 64)),
            BufferUsage.AccelerationStructureBuildInput | BufferUsage.DeviceAddress | BufferUsage.TransferDestination,
            out IBuffer instanceBuffer, MemoryUsage.CpuToGpu);
        frame.Instances = instanceBuffer;
        ReadOnlySpan<byte> instanceBytes = MemoryMarshal.AsBytes(instances.AsSpan());
        if (instancesReallocated || !instanceBytes.SequenceEqual(MemoryMarshal.AsBytes(frame.InstanceData.AsSpan())))
        {
            frame.InstancesHostWritten = WriteDynamic(instanceBuffer, instanceBytes);
            frame.InstanceData = instances;
        }
        AccelerationStructureBuildDescription description = new()
        {
            Type = AccelerationStructureType.TopLevel,
            Flags = AccelerationStructureBuildFlags.PreferFastTrace | AccelerationStructureBuildFlags.AllowUpdate,
            Geometries = [new InstanceGeometry { Buffer = instanceBuffer, Count = capacity, BottomLevels = BottomLevels(frame, meshes) }],
        };
        AccelerationStructureBuildSizes sizes = _device.GetAccelerationStructureBuildSizes(description);
        bool sameInstanceCount = frame.BuildDescription is not null
            && frame.BuildDescription.Geometries.Count == 1
            && frame.BuildDescription.Geometries[0] is InstanceGeometry previousInstances
            && description.Geometries[0] is InstanceGeometry newInstances
            && previousInstances.Count == newInstances.Count;
        bool canUpdate = sameInstanceCount && !instancesReallocated
            && frame.TopLevel is not null && frame.TopLevel.IsBuilt;
        bool structureReallocated = frame.TopLevel is null || frame.TopLevel.Size < sizes.StorageSize
            || (frame.TopLevel.IsBuilt && !canUpdate);
        if (structureReallocated)
        {
            frame.TopLevel?.Dispose();
            frame.TopLevel = _device.CreateAccelerationStructure(AccelerationStructureType.TopLevel, sizes.StorageSize);
        }
        ulong scratchSize = Math.Max(sizes.BuildScratchSize, sizes.UpdateScratchSize);
        EnsureBuffer(frame.Scratch, Math.Max(1UL, scratchSize) + _device.Features.RayTracing.MinScratchAlignment,
            BufferUsage.Storage | BufferUsage.DeviceAddress, out IBuffer scratch);
        frame.Scratch = scratch;
        frame.ScratchOffset = ShaderBindingTable.AlignUp(scratch.DeviceAddress, _device.Features.RayTracing.MinScratchAlignment) - scratch.DeviceAddress;
        frame.CanUpdate = !structureReallocated && frame.TopLevel!.IsBuilt;
        frame.MeshOrder = validItems.Select(draw => draw.Mesh).ToArray();
        frame.ItemOrder = itemOrder;
        frame.DynamicMeshes = dynamicMeshes.ToArray();
        frame.InstanceCount = (uint)validItems.Length;
        frame.BuildDescription = description;
        if (prepareMaterials)
            PrepareShading(frame, validItems, meshes, CollectionsMarshal.AsSpan(models), CollectionsMarshal.AsSpan(inverseModels));
        return changed;
    }

    internal IReadOnlyList<Mesh> DynamicMeshes(int slot) => _frames[slot].DynamicMeshes;

    internal bool NeedsDynamicUpdate(int slot, Mesh mesh) =>
        _frames[slot].DynamicGeometry.TryGetValue(mesh, out DynamicGeometry? geometry)
        && geometry.RefitGeneration != mesh.VertexGeneration;

    private bool IsDynamicMesh(Mesh mesh) => DynamicGeometryEnabled && mesh.IsSkinned;

    private ulong BottomLevelAddress(FrameResources frame, Mesh mesh) =>
        frame.DynamicGeometry.TryGetValue(mesh, out DynamicGeometry? geometry)
            ? geometry.Structure.DeviceAddress
            : _geometry[mesh].Structure.DeviceAddress;

    internal IReadOnlyList<IAccelerationStructure> BottomLevels(FrameResources frame, Mesh[] meshes)
    {
        return meshes
            .Select(mesh => frame.DynamicGeometry.TryGetValue(mesh, out DynamicGeometry? geometry)
                ? geometry.Structure
                : _geometry[mesh].Structure)
            .ToArray();
    }

    public bool RefitDynamicGeometry(ICommandBuffer commandBuffer, int slot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slot >= (uint)_frames.Length)
            throw new ArgumentOutOfRangeException(nameof(slot));
        if (!DynamicGeometryEnabled)
            return false;
        FrameResources frame = _frames[slot];
        if (frame.DynamicMeshes.Length == 0)
            return false;
        ulong alignment = Math.Max(1UL, _device.Features.RayTracing.MinScratchAlignment);
        ulong stride = 0;
        foreach (Mesh mesh in frame.DynamicMeshes)
            stride = Math.Max(stride, frame.DynamicGeometry[mesh].UpdateScratchSize);
        if (stride == 0)
            return false;
        stride = ShaderBindingTable.AlignUp(stride, alignment);
        ulong total = stride * (ulong)frame.DynamicMeshes.Length + alignment;
        EnsureBuffer(frame.GeometryScratch, total, BufferUsage.Storage | BufferUsage.DeviceAddress, out IBuffer scratch);
        frame.GeometryScratch = scratch;
        frame.GeometryScratchOffset = ShaderBindingTable.AlignUp(scratch.DeviceAddress, alignment) - scratch.DeviceAddress;
        bool refit = false;
        int refittedMeshes = 0;
        for (int index = 0; index < frame.DynamicMeshes.Length; index++)
        {
            Mesh mesh = frame.DynamicMeshes[index];
            DynamicGeometry geometry = frame.DynamicGeometry[mesh];
            if (geometry.RefitGeneration == mesh.VertexGeneration)
                continue;
            commandBuffer.BuildAccelerationStructure(geometry.Structure, geometry.Description, scratch,
                frame.GeometryScratchOffset + stride * (ulong)index, update: true);
            geometry.RefitGeneration = mesh.VertexGeneration;
            refit = true;
            refittedMeshes++;
        }
        if (!refit)
            return false;
        BottomLevelRefitCount += refittedMeshes;
        commandBuffer.MemoryBarrier(
            PipelineStages.AccelerationStructureBuild,
            ResourceAccess.AccelerationStructureWrite,
            PipelineStages.AccelerationStructureBuild | PipelineStages.RayTracingShader,
            ResourceAccess.AccelerationStructureRead);
        return true;
    }

    public void BuildTopLevel(ICommandBuffer commandBuffer, int slot)
    {
        FrameResources frame = _frames[slot];
        if (frame.InstancesHostWritten)
            commandBuffer.MemoryBarrier(PipelineStages.Host, ResourceAccess.HostWrite,
                PipelineStages.AccelerationStructureBuild, ResourceAccess.AccelerationStructureRead);
        if (frame.Vertices is not null && frame.Indices is not null && frame.Surfaces is not null)
            commandBuffer.MemoryBarrier(PipelineStages.Transfer | ((frame.SurfacesHostWritten || frame.TerrainHostWritten) ? PipelineStages.Host : PipelineStages.None),
                ResourceAccess.TransferWrite | ((frame.SurfacesHostWritten || frame.TerrainHostWritten) ? ResourceAccess.HostWrite : ResourceAccess.None),
                PipelineStages.RayTracingShader, ResourceAccess.ShaderRead);
        commandBuffer.BuildAccelerationStructure(frame.TopLevel!, frame.BuildDescription!, frame.Scratch!, frame.ScratchOffset, frame.CanUpdate);
        if (frame.CanUpdate)
            TopLevelUpdateCount++;
        else
            TopLevelBuildCount++;
    }

    private Geometry BuildGeometry(Mesh mesh, bool dynamic, ICommandBuffer commandBuffer, List<IBuffer> scratchBuffers)
    {
        (IAccelerationStructure structure, IDisposable lease, AccelerationStructureBuildDescription description, ulong updateScratchSize) =
            BuildStructure(mesh, dynamic, commandBuffer, scratchBuffers);
        return new Geometry
        {
            Mesh = mesh,
            Lease = lease,
            Structure = structure,
            Description = description,
            UpdateScratchSize = updateScratchSize,
        };
    }

    private DynamicGeometry BuildDynamicGeometry(Mesh mesh)
    {
        (IAccelerationStructure structure, IDisposable lease, AccelerationStructureBuildDescription description, ulong updateScratchSize) =
            BuildStructure(mesh, dynamic: true);
        return new DynamicGeometry
        {
            Mesh = mesh,
            Lease = lease,
            Structure = structure,
            Description = description,
            UpdateScratchSize = updateScratchSize,
        };
    }

    private (IAccelerationStructure Structure, IDisposable Lease, AccelerationStructureBuildDescription Description, ulong UpdateScratchSize)
        BuildStructure(Mesh mesh, bool dynamic, ICommandBuffer? batch = null, List<IBuffer>? scratchBuffers = null)
    {
        IDisposable lease = mesh.RetainForRayTracing();
        IAccelerationStructure? structure = null;
        IBuffer? scratch = null;
        bool submitted = false;
        try
        {
            AccelerationStructureBuildDescription description = new()
            {
                Type = AccelerationStructureType.BottomLevel,
                Flags = dynamic
                    ? AccelerationStructureBuildFlags.PreferFastTrace | AccelerationStructureBuildFlags.AllowUpdate
                    : AccelerationStructureBuildFlags.PreferFastTrace,
                Geometries = [new TriangleGeometry
                {
                    VertexBuffer = mesh.VertexBuffer,
                    VertexCount = (uint)mesh.VertexCount,
                    VertexStride = Vertex.Layout.Stride,
                    IndexBuffer = mesh.IndexBuffer,
                    IndexCount = mesh.IndexCount,
                }],
            };
            AccelerationStructureBuildSizes sizes = _device.GetAccelerationStructureBuildSizes(description);
            structure = _device.CreateAccelerationStructure(AccelerationStructureType.BottomLevel, sizes.StorageSize);
            scratch = _device.CreateBuffer(new BufferDescription
            {
                Size = Math.Max(1UL, sizes.BuildScratchSize) + _device.Features.RayTracing.MinScratchAlignment,
                Usage = BufferUsage.Storage | BufferUsage.DeviceAddress,
                Memory = MemoryUsage.GpuOnly,
            });
            ulong scratchOffset = ShaderBindingTable.AlignUp(scratch.DeviceAddress, _device.Features.RayTracing.MinScratchAlignment) - scratch.DeviceAddress;
            if (batch is not null)
            {
                batch.MemoryBarrier(PipelineStages.Transfer, ResourceAccess.TransferWrite,
                    PipelineStages.AccelerationStructureBuild, ResourceAccess.AccelerationStructureRead);
                batch.BuildAccelerationStructure(structure, description, scratch, scratchOffset);
                batch.MemoryBarrier(PipelineStages.AccelerationStructureBuild, ResourceAccess.AccelerationStructureWrite,
                    PipelineStages.AccelerationStructureBuild | PipelineStages.RayTracingShader, ResourceAccess.AccelerationStructureRead);
                scratchBuffers!.Add(scratch);
                scratch = null;
            }
            else
            {
                _device.FlushUploads();
                using ICommandBuffer commandBuffer = _device.CreateCommandBuffer();
                commandBuffer.Begin();
                commandBuffer.MemoryBarrier(PipelineStages.Transfer, ResourceAccess.TransferWrite,
                    PipelineStages.AccelerationStructureBuild, ResourceAccess.AccelerationStructureRead);
                commandBuffer.BuildAccelerationStructure(structure, description, scratch, scratchOffset);
                commandBuffer.MemoryBarrier(PipelineStages.AccelerationStructureBuild, ResourceAccess.AccelerationStructureWrite,
                    PipelineStages.AccelerationStructureBuild | PipelineStages.RayTracingShader, ResourceAccess.AccelerationStructureRead);
                commandBuffer.End();
                _device.Submit(commandBuffer);
                submitted = true;
            }
            BottomLevelBuildCount++;
            return (structure, lease, description, sizes.UpdateScratchSize);
        }
        catch
        {
            structure?.Dispose();
            lease.Dispose();
            throw;
        }
        finally
        {
            if (scratch is not null)
                RetireScratchBuffer(scratch, submitted);
        }
    }

    internal readonly record struct ShadingInput(Mesh Mesh, Matrix4x4 Model, Material Source, MaterialData Material,
        MaterialTextureSet Textures, TerrainMaterialResources? Terrain);

    private static bool ShadingInputsEqual(FrameResources frame, int count)
    {
        if (frame.ShadingInputCount != count)
            return false;
        for (int i = 0; i < count; i++)
        {
            ref ShadingInput current = ref frame.ShadingScratch[i];
            ref ShadingInput previous = ref frame.ShadingInputs[i];
            if (current.Mesh != previous.Mesh || current.Source != previous.Source || !current.Model.Equals(previous.Model)
                || current.Textures != previous.Textures || current.Terrain != previous.Terrain
                || !StructuredMaterialEquals(in current, in previous))
                return false;
        }
        return true;
    }

    private static bool StructuredMaterialEquals(in ShadingInput current, in ShadingInput previous)
    {
        MaterialData left = current.Material, right = previous.Material;
        return MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref left, 1))
            .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref right, 1)));
    }

    private void PrepareShading(FrameResources frame, RayTracingDrawItem[] items, Mesh[] meshes, ReadOnlySpan<Matrix4x4> models, ReadOnlySpan<Matrix4x4> inverseModels)
    {
        bool geometryChanged = frame.Vertices is null || frame.Indices is null || !frame.ShadingMeshOrder.SequenceEqual(meshes);
        if (geometryChanged)
            PrepareShadingGeometry(frame, meshes);
        if (frame.ShadingScratch.Length < items.Length)
            Array.Resize(ref frame.ShadingScratch, Math.Max(items.Length, frame.ShadingScratch.Length * 2));
        for (int i = 0; i < items.Length; i++)
        {
            RenderItem item = items[i].Item;
            frame.ShadingScratch[i] = new ShadingInput(items[i].Mesh, models[i], item.Material, item.Material.ToData(),
                item.TerrainMaterials is null ? item.Material.ResolveTextures(_defaults) : default, item.TerrainMaterials);
        }
        frame.TerrainHostWritten = false;
        if (!geometryChanged && frame.SamplingRevision == TextureSampling.Revision && ShadingInputsEqual(frame, items.Length))
            return;
        if (frame.SamplingRevision != TextureSampling.Revision) frame.ClearShadingSets();
        frame.SamplingRevision = TextureSampling.Revision;
        Dictionary<TerrainMaterialResources, uint> terrainIndices = PrepareTerrainShading(frame, items);
        List<ITexture> textures = [];
        RayTracingMaterialTexturePool texturePool = new(_materialTextureCapacity);
        RayTracingSurfaceData[] surfaces = new RayTracingSurfaceData[items.Length];
        for (int index = 0; index < items.Length; index++)
        {
            RayTracingDrawItem draw = items[index];
            RenderItem item = draw.Item;
            (uint textureOffset, bool allocateTextures) = item.TerrainMaterials is null
                ? texturePool.Assign(item.Material) : ((uint)texturePool.DefaultTextureOffset, false);
            if (allocateTextures)
            {
                MaterialTextureSet materialTextures = frame.ShadingScratch[index].Textures;
                textures.Add(materialTextures.Albedo);
                textures.Add(materialTextures.Metallic);
                textures.Add(materialTextures.Roughness);
                textures.Add(materialTextures.Normal);
                textures.Add(materialTextures.AmbientOcclusion);
                textures.Add(materialTextures.Emission!);
            }
            (uint vertexOffset, uint indexOffset) = frame.ShadingOffsets[draw.Mesh];
            Matrix4x4 model = models[index];
            MaterialData material = frame.ShadingScratch[index].Material;
            if (textureOffset == texturePool.DefaultTextureOffset)
                material.Padding0 = 0f;
            surfaces[index] = new RayTracingSurfaceData
            {
                Model = model, InverseModel = inverseModels[index], VertexOffset = vertexOffset,
                IndexOffset = indexOffset, TextureOffset = textureOffset, Material = material,
                Padding = item.TerrainMaterials is { } terrain ? terrainIndices[terrain] + 1u : 0u,
            };
        }
        while (textures.Count < texturePool.DefaultTextureOffset)
            textures.Add(_defaults.WhiteLinear);
        MaterialTextureSet defaults = _defaults.TextureSet;
        textures.Add(defaults.Albedo);
        textures.Add(defaults.Metallic);
        textures.Add(defaults.Roughness);
        textures.Add(defaults.Normal);
        textures.Add(defaults.AmbientOcclusion);
        textures.Add(defaults.Emission!);
        if (frame.Textures.Count != textures.Count || frame.Textures.Where((texture, index) => !ReferenceEquals(texture, textures[index])).Any())
            frame.Textures = textures.ToArray();
        ReadOnlySpan<byte> surfaceBytes = MemoryMarshal.AsBytes(surfaces.AsSpan());
        bool surfacesReallocated = EnsureBuffer(frame.Surfaces, Math.Max((ulong)Unsafe.SizeOf<RayTracingSurfaceData>(), (ulong)surfaceBytes.Length),
            BufferUsage.Storage | BufferUsage.TransferDestination, out IBuffer surfaceBuffer, MemoryUsage.CpuToGpu);
        frame.Surfaces = surfaceBuffer;
        if (surfacesReallocated || !surfaceBytes.SequenceEqual(MemoryMarshal.AsBytes(frame.SurfaceData.AsSpan())))
        {
            frame.SurfacesHostWritten = WriteDynamic(surfaceBuffer, surfaceBytes);
            frame.SurfaceData = surfaces;
        }
        (frame.ShadingInputs, frame.ShadingScratch) = (frame.ShadingScratch, frame.ShadingInputs);
        frame.ShadingInputCount = items.Length;
    }

    private Dictionary<TerrainMaterialResources, uint> PrepareTerrainShading(FrameResources frame, RayTracingDrawItem[] items)
    {
        Dictionary<TerrainMaterialResources, uint> terrainIndices = [];
        Dictionary<ITexture, uint> textureIndices = [];
        List<ITexture> textures = [];
        List<TerrainLayerData> layers = [];
        List<RayTracingTerrainData> terrains = [];
        uint AssignTexture(ITexture texture)
        {
            if (textureIndices.TryGetValue(texture, out uint existing))
                return existing;
            uint index = (uint)textures.Count;
            if (index >= TerrainMaterialResources.RayTracingBankCapacity)
                throw new NotSupportedException("The ray tracing scene exceeds the terrain texture bank capacity.");
            textureIndices.Add(texture, index);
            textures.Add(texture);
            return index;
        }
        foreach (RayTracingDrawItem draw in items)
        {
            if (draw.Item.TerrainMaterials is not { } terrain || terrainIndices.ContainsKey(terrain))
                continue;
            terrainIndices.Add(terrain, (uint)terrains.Count);
            terrains.Add(new RayTracingTerrainData
            {
                Parameters = terrain.Parameters,
                LayerOffset = (uint)layers.Count,
                WeightTexture = AssignTexture(terrain.Weights.Texture),
            });
            uint[] banks = terrain.Textures.Select(AssignTexture).ToArray();
            uint Remap(uint reference) => (banks[reference >> 16] << 16) | (reference & 65535u);
            foreach (TerrainLayerData source in terrain.LayerData)
            {
                TerrainLayerData layer = source;
                layer.Albedo = Remap(layer.Albedo);
                layer.Metallic = Remap(layer.Metallic);
                layer.Roughness = Remap(layer.Roughness);
                layer.Normal = Remap(layer.Normal);
                layer.AmbientOcclusion = Remap(layer.AmbientOcclusion);
                layer.Emission = Remap(layer.Emission);
                layer.Height = Remap(layer.Height);
                layers.Add(layer);
            }
        }
        while (textures.Count < TerrainMaterialResources.RayTracingBankCapacity)
            textures.Add(_terrainFallback);
        bool texturesChanged = !frame.TerrainTextures.SequenceEqual(textures);
        if (texturesChanged)
            frame.TerrainTextures = textures.ToArray();
        ReadOnlySpan<byte> layerBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(layers));
        ReadOnlySpan<byte> terrainBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(terrains));
        bool layersGrown = EnsureBuffer(frame.TerrainLayers, Math.Max((ulong)Unsafe.SizeOf<TerrainLayerData>(), (ulong)layerBytes.Length),
            BufferUsage.Storage | BufferUsage.TransferDestination, out IBuffer layerBuffer, MemoryUsage.CpuToGpu);
        bool terrainsGrown = EnsureBuffer(frame.Terrains, Math.Max((ulong)Unsafe.SizeOf<RayTracingTerrainData>(), (ulong)terrainBytes.Length),
            BufferUsage.Storage | BufferUsage.TransferDestination, out IBuffer terrainBuffer, MemoryUsage.CpuToGpu);
        frame.TerrainLayers = layerBuffer;
        frame.Terrains = terrainBuffer;
        frame.TerrainHostWritten = false;
        if (layersGrown || !layerBytes.SequenceEqual(frame.TerrainLayerBytes))
        {
            frame.TerrainHostWritten |= WriteDynamic(layerBuffer, layerBytes);
            frame.TerrainLayerBytes = layerBytes.ToArray();
        }
        if (terrainsGrown || !terrainBytes.SequenceEqual(frame.TerrainBytes))
        {
            frame.TerrainHostWritten |= WriteDynamic(terrainBuffer, terrainBytes);
            frame.TerrainBytes = terrainBytes.ToArray();
        }
        if (layersGrown || terrainsGrown || texturesChanged)
            frame.ClearShadingSets();
        return terrainIndices;
    }

    private void PrepareShadingGeometry(FrameResources frame, Mesh[] meshes)
    {
        if (_shadingOffsets.Count > Math.Max(16, meshes.Length * 2))
            RebuildShadingCache();
        foreach (Mesh mesh in meshes)
        {
            if (_shadingOffsets.ContainsKey(mesh))
                continue;
            Vertex[] sourceVertices = mesh.RayTracingVertices ?? throw new InvalidOperationException("RT geometry source was not retained.");
            uint[] sourceIndices = mesh.RayTracingIndices ?? throw new InvalidOperationException("RT indices were not retained.");
            AppendShadingMesh(mesh, sourceVertices, sourceIndices);
        }
        SyncShadingBuffers(frame);
        frame.ShadingOffsets = _shadingOffsets;
        frame.ShadingMeshOrder = meshes;
    }

    private void AppendShadingMesh(Mesh mesh, Vertex[] sourceVertices, uint[] sourceIndices)
    {
        _shadingOffsets[mesh] = ((uint)_shadingVertices.Count, (uint)_shadingIndices.Count);
        foreach (Vertex vertex in sourceVertices)
        {
            _shadingVertices.Add(new RayTracingVertexData
            {
                Position = new Vector4(vertex.Position, 1f), Normal = new Vector4(vertex.Normal, 0f),
                Tangent = vertex.Tangent, Uv = new Vector4(vertex.UV.X, vertex.UV.Y, 0f, 0f),
            });
        }
        _shadingIndices.AddRange(sourceIndices);
    }

    private void RebuildShadingCache()
    {
        _shadingVertices.Clear();
        _shadingIndices.Clear();
        _shadingOffsets.Clear();
        foreach (FrameResources frame in _frames)
        {
            frame.UploadedShadingVertices = 0;
            frame.UploadedShadingIndices = 0;
        }
    }

    private void SyncShadingBuffers(FrameResources frame)
    {
        ulong vertexSize = (ulong)Unsafe.SizeOf<RayTracingVertexData>();
        ulong vertexBytes = (ulong)_shadingVertices.Count * vertexSize;
        ulong indexBytes = (ulong)_shadingIndices.Count * sizeof(uint);
        bool vertexGrown = EnsureBuffer(frame.Vertices, Math.Max(vertexSize, vertexBytes),
            BufferUsage.Storage | BufferUsage.TransferDestination, out IBuffer vertexBuffer);
        frame.Vertices = vertexBuffer;
        bool indexGrown = EnsureBuffer(frame.Indices, Math.Max(sizeof(uint), indexBytes),
            BufferUsage.Storage | BufferUsage.TransferDestination, out IBuffer indexBuffer);
        frame.Indices = indexBuffer;
        if (vertexGrown || indexGrown)
        {
            frame.UploadedShadingVertices = 0;
            frame.UploadedShadingIndices = 0;
        }
        if (frame.UploadedShadingVertices < _shadingVertices.Count && _shadingVertices.Count > 0)
        {
            ReadOnlySpan<RayTracingVertexData> tail = CollectionsMarshal.AsSpan(_shadingVertices)[frame.UploadedShadingVertices..];
            _device.UploadBufferData(vertexBuffer, MemoryMarshal.AsBytes(tail), (ulong)frame.UploadedShadingVertices * vertexSize);
            frame.UploadedShadingVertices = _shadingVertices.Count;
        }
        if (frame.UploadedShadingIndices < _shadingIndices.Count && _shadingIndices.Count > 0)
        {
            ReadOnlySpan<uint> tail = CollectionsMarshal.AsSpan(_shadingIndices)[frame.UploadedShadingIndices..];
            _device.UploadBufferData(indexBuffer, MemoryMarshal.AsBytes(tail), (ulong)frame.UploadedShadingIndices * sizeof(uint));
            frame.UploadedShadingIndices = _shadingIndices.Count;
        }
    }

    private unsafe bool WriteDynamic(IBuffer buffer, ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return false;
        IntPtr mapped = buffer.Map();
        if (mapped == IntPtr.Zero)
        {
            _device.UploadBufferData(buffer, bytes);
            return false;
        }
        try
        {
            bytes.CopyTo(new Span<byte>((void*)mapped, bytes.Length));
        }
        finally
        {
            buffer.Unmap();
        }
        return true;
    }

    private IBuffer UploadStorage<T>(IBuffer? previous, Span<T> values) where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(values);
        EnsureBuffer(previous, Math.Max(16UL, (ulong)bytes.Length), BufferUsage.Storage | BufferUsage.TransferDestination, out IBuffer buffer);
        if (!bytes.IsEmpty)
            _device.UploadBufferData(buffer, bytes);
        return buffer;
    }

    private bool EnsureBuffer(IBuffer? previous, ulong minimumSize, BufferUsage usage, out IBuffer buffer, MemoryUsage memory = MemoryUsage.GpuOnly)
    {
        if (previous is not null && previous.Size >= minimumSize && previous.Usage == usage && previous.Memory == memory)
        {
            buffer = previous;
            return false;
        }
        previous?.Dispose();
        buffer = _device.CreateBuffer(new BufferDescription { Size = minimumSize, Usage = usage, Memory = memory });
        return true;
    }

    private static bool TryInvert(Matrix4x4 model, out Matrix4x4 inverse)
    {
        inverse = default;
        float determinant = model.M11 * (model.M22 * model.M33 - model.M23 * model.M32)
            - model.M12 * (model.M21 * model.M33 - model.M23 * model.M31)
            + model.M13 * (model.M21 * model.M32 - model.M22 * model.M31);
        if (!float.IsFinite(determinant) || MathF.Abs(determinant) < 1e-12f || !MatrixIsFinite(model))
            return false;
        if (MathF.Abs(determinant) >= MathUtil.Epsilon)
        {
            try
            {
                inverse = model.Invert();
            }
            catch (InvalidOperationException)
            {
                inverse = default;
                return false;
            }
            return MatrixIsFinite(inverse);
        }
        if (model.M41 != 0f || model.M42 != 0f || model.M43 != 0f || model.M44 != 1f)
            return false;
        double a = model.M11;
        double b = model.M12;
        double c = model.M13;
        double d = model.M21;
        double e = model.M22;
        double f = model.M23;
        double g = model.M31;
        double h = model.M32;
        double i = model.M33;
        double inverseDeterminant = 1d / (a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g));
        inverse = Matrix4x4.Identity;
        inverse.M11 = (float)((e * i - f * h) * inverseDeterminant);
        inverse.M12 = (float)((c * h - b * i) * inverseDeterminant);
        inverse.M13 = (float)((b * f - c * e) * inverseDeterminant);
        inverse.M21 = (float)((f * g - d * i) * inverseDeterminant);
        inverse.M22 = (float)((a * i - c * g) * inverseDeterminant);
        inverse.M23 = (float)((c * d - a * f) * inverseDeterminant);
        inverse.M31 = (float)((d * h - e * g) * inverseDeterminant);
        inverse.M32 = (float)((b * g - a * h) * inverseDeterminant);
        inverse.M33 = (float)((a * e - b * d) * inverseDeterminant);
        inverse.M14 = -(inverse.M11 * model.M14 + inverse.M12 * model.M24 + inverse.M13 * model.M34);
        inverse.M24 = -(inverse.M21 * model.M14 + inverse.M22 * model.M24 + inverse.M23 * model.M34);
        inverse.M34 = -(inverse.M31 * model.M14 + inverse.M32 * model.M24 + inverse.M33 * model.M34);
        return MatrixIsFinite(inverse);
    }

    private static bool MatrixIsFinite(Matrix4x4 matrix) =>
        float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12) && float.IsFinite(matrix.M13) && float.IsFinite(matrix.M14)
        && float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22) && float.IsFinite(matrix.M23) && float.IsFinite(matrix.M24)
        && float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32) && float.IsFinite(matrix.M33) && float.IsFinite(matrix.M34)
        && float.IsFinite(matrix.M41) && float.IsFinite(matrix.M42) && float.IsFinite(matrix.M43) && float.IsFinite(matrix.M44);

    public void InvalidateShadingCaches()
    {
        foreach (FrameResources frame in _frames)
        {
            frame.ClearShadingSets();
            frame.Textures = [];
            frame.TerrainTextures = [];
            frame.ShadingInputs = [];
            frame.ShadingScratch = [];
            frame.ShadingInputCount = -1;
            frame.SamplingRevision = -1;
        }
    }

    public void ResetSceneResources()
    {
        foreach (FrameResources frame in _frames)
            frame.Dispose();
        foreach (Geometry geometry in _geometry.Values)
            geometry.Dispose();
        _geometry.Clear();
        _pendingGeometry.Clear();
        _pendingGeometrySet.Clear();
        _activeMeshes = [];
        _activeItems = [];
        _shadingVertices.Clear();
        _shadingIndices.Clear();
        _shadingOffsets.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (FrameResources frame in _frames)
            frame.Dispose();
        foreach (Geometry geometry in _geometry.Values)
            geometry.Dispose();
        _geometry.Clear();
        _pendingGeometry.Clear();
        _pendingGeometrySet.Clear();
        _activeMeshes = [];
        _terrainFallback.Dispose();
    }
}
