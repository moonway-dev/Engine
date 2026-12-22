using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private sealed class FoliageTile
    {
        public TerrainData? Data;
        public int Width, Depth;
        public float SizeX, SizeZ, HeightScale;
        public Matrix4x4 Model, PreviousModel;
        public readonly Dictionary<Guid, FoliagePrototypeBatch> Prototypes = [];
    }

    private sealed class FoliagePrototypeBatch
    {
        public TerrainFoliagePrototype Prototype = null!;
        public Mesh? Mesh;
        public IBuffer? Material;
        public MaterialData Parameters;
        public MaterialTextureSet Textures;
        public readonly Dictionary<(int X, int Z), FoliageChunkBatch> Chunks = [];
        public readonly Dictionary<IShaderProgram, IDescriptorSet> Sets = [];
    }

    private sealed class FoliageChunkBatch
    {
        public long DensityRevision = -1, HeightRevision = -1;
        public uint Count;
        public Vector3 Min, Max;
        public IBuffer? Instances;
        public readonly Dictionary<IShaderProgram, IDescriptorSet> Sets = [];
    }

    private readonly record struct FoliagePipelineKey(bool Prepass, bool Gi, bool Rt, bool Ssgi, uint Samples,
        bool Temporal, bool Specular);
    private readonly Dictionary<Terrain, FoliageTile> _foliageTiles = [];
    private readonly Dictionary<FoliagePipelineKey, TerrainMaterialPipeline> _foliagePipelines = [];
    private readonly List<TerrainFoliageInstance> _foliageInstances = [];
    private Mesh? _foliageCards;

    public int FoliageDrawCalls { get; private set; }
    public long FoliageDrawnInstances { get; private set; }
    public long FoliageInstanceUploadBytes { get; private set; }

    private void BeginTerrainFoliageFrame()
    {
        FoliageDrawCalls = 0;
        FoliageDrawnInstances = 0;
        FoliageInstanceUploadBytes = 0;
    }

    private void SyncTerrainFoliage(Terrain terrain, TerrainData data)
    {
        if (!data.FoliageBlocks.Any() || terrain.SizeX <= 0f || terrain.SizeZ <= 0f || _defaultMaterialTextures is null)
        {
            RemoveTerrainFoliage(terrain);
            return;
        }
        if (!_foliageTiles.TryGetValue(terrain, out FoliageTile? tile))
            _foliageTiles.Add(terrain, tile = new FoliageTile());
        Matrix4x4 model = terrain.Transform.GetInterpolatedWorldMatrix(RenderInterpolationAlpha);
        tile.PreviousModel = tile.Data is null ? model : tile.Model;
        tile.Model = model;
        if (tile.Data != data || tile.Width != data.Width || tile.Depth != data.Depth || tile.SizeX != terrain.SizeX
            || tile.SizeZ != terrain.SizeZ || tile.HeightScale != terrain.HeightScale)
        {
            foreach (FoliagePrototypeBatch batch in tile.Prototypes.Values)
                RetireFoliagePrototype(batch);
            tile.Prototypes.Clear();
            tile.Data = data;
            tile.Width = data.Width;
            tile.Depth = data.Depth;
            tile.SizeX = terrain.SizeX;
            tile.SizeZ = terrain.SizeZ;
            tile.HeightScale = terrain.HeightScale;
        }
        foreach (var (id, x, z) in data.FoliageBlocks)
        {
            if (!tile.Prototypes.TryGetValue(id, out FoliagePrototypeBatch? batch))
                tile.Prototypes.Add(id, batch = new FoliagePrototypeBatch { Prototype = data.GetFoliagePrototype(id)! });
            if (!batch.Chunks.ContainsKey((x, z)))
                batch.Chunks.Add((x, z), new FoliageChunkBatch());
        }
        uint tileSeed = TerrainFoliagePlacement.HashGuid(terrain.Id);
        foreach (var (id, batch) in tile.Prototypes.ToArray())
        {
            TerrainFoliagePrototype? prototype = data.GetFoliagePrototype(id);
            foreach (var (key, chunk) in batch.Chunks.ToArray())
            {
                if (data.FoliageDensity(id, key.X, key.Z).IsEmpty)
                {
                    RetireFoliageChunk(chunk);
                    batch.Chunks.Remove(key);
                }
            }
            if (prototype is null || batch.Chunks.Count == 0)
            {
                RetireFoliagePrototype(batch);
                tile.Prototypes.Remove(id);
                continue;
            }
            bool placementChanged = !SameFoliagePlacement(batch.Prototype, prototype);
            batch.Prototype = prototype;
            ResolveFoliageResources(batch);
            foreach (var (key, chunk) in batch.Chunks)
            {
                long density = data.FoliageDensityRevision(id, key.X, key.Z);
                long heights = data.FoliageHeightRevision(key.X, key.Z);
                if (!placementChanged && chunk.DensityRevision == density && chunk.HeightRevision == heights)
                    continue;
                TerrainFoliagePlacement.Build(data, prototype, key.X, key.Z, terrain.SizeX, terrain.SizeZ,
                    terrain.HeightScale, tileSeed, _foliageInstances, out chunk.Min, out chunk.Max);
                UpdateFoliageChunk(chunk);
                chunk.DensityRevision = density;
                chunk.HeightRevision = heights;
            }
        }
    }

    private static bool SameFoliagePlacement(TerrainFoliagePrototype a, TerrainFoliagePrototype b) =>
        a.Kind == b.Kind && a.Width == b.Width && a.Height == b.Height && a.MinScale == b.MinScale
        && a.MaxScale == b.MaxScale && a.RotationRange == b.RotationRange && a.InstancesPerCell == b.InstancesPerCell && a.Seed == b.Seed;

    private void UpdateFoliageChunk(FoliageChunkBatch chunk)
    {
        RetireFoliageChunk(chunk);
        chunk.Count = (uint)_foliageInstances.Count;
        if (chunk.Count == 0)
            return;
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_foliageInstances));
        IBuffer buffer = _device!.CreateBuffer(new BufferDescription
        {
            Size = (ulong)bytes.Length, Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            ElementStride = (uint)Marshal.SizeOf<TerrainFoliageInstance>(), Memory = MemoryUsage.CpuToGpu,
        });
        try { _device.UploadBufferData(buffer, bytes); }
        catch { buffer.Dispose(); throw; }
        chunk.Instances = buffer;
        FoliageInstanceUploadBytes += bytes.Length;
    }

    private void ResolveFoliageResources(FoliagePrototypeBatch batch)
    {
        TerrainFoliagePrototype prototype = batch.Prototype;
        batch.Mesh = null;
        if (prototype.Source.IsEmpty)
            return;
        try
        {
            Mesh? mesh = prototype.Kind == TerrainFoliageKind.Texture ? _foliageCards ??= CreateFoliageCards()
                : MeshRequestResolver is { } request ? request(prototype.Mesh.Key) : MeshResolver?.Invoke(prototype.Mesh.Key);
            if (mesh is null || mesh.IsSkinned)
                return;
            MaterialProperties? properties = prototype.Material.IsEmpty ? null : MaterialResolver?.Invoke(prototype.Material)?.Properties;
            AssetReference albedo = prototype.Kind == TerrainFoliageKind.Texture ? prototype.Texture : properties?.AlbedoTexture ?? default;
            ITexture? albedoTexture = ResolveTexture(albedo, MaterialTextureSlot.Albedo);
            if (!albedo.IsEmpty && albedoTexture is null)
                return;
            MaterialTextureSet defaults = _defaultMaterialTextures!.TextureSet;
            MaterialTextureSet textures = new(albedoTexture ?? defaults.Albedo,
                ResolveTexture(properties?.MetallicTexture ?? default, MaterialTextureSlot.Metallic) ?? defaults.Metallic,
                ResolveTexture(properties?.RoughnessTexture ?? default, MaterialTextureSlot.Roughness) ?? defaults.Roughness,
                ResolveTexture(properties?.NormalTexture ?? default, MaterialTextureSlot.Normal) ?? defaults.Normal,
                ResolveTexture(properties?.AmbientOcclusionTexture ?? default, MaterialTextureSlot.AmbientOcclusion) ?? defaults.AmbientOcclusion,
                ResolveTexture(properties?.EmissionTexture ?? default, MaterialTextureSlot.Emission) ?? defaults.Emission);
            MaterialData parameters = new()
            {
                AlbedoColor = properties?.AlbedoColor ?? Vector3.One,
                Metallic = properties?.Metallic ?? 0f,
                Roughness = properties?.Roughness ?? 0.9f,
                EmissiveIntensity = properties?.EmissiveIntensity ?? 0f,
                UvScale = properties?.UvScale ?? new Vector2(1f, 1f),
                UvOffset = properties?.UvOffset ?? default,
                NormalScale = properties?.NormalScale ?? 1f,
                AoStrength = properties?.AoStrength ?? 1f,
                EmissionColor = properties?.EmissionColor ?? Vector3.One,
                LegacyEmission = properties?.LegacyEmission == true ? 1u : 0u,
                MetallicChannel = (uint)(properties?.MetallicChannel ?? default),
                RoughnessChannel = (uint)(properties?.RoughnessChannel ?? default),
                AmbientOcclusionChannel = (uint)(properties?.AmbientOcclusionChannel ?? default),
                Opacity = properties?.Opacity ?? 1f,
                Padding0 = textures.Normal.Format == TextureFormat.BC5Unorm ? 1f : 0f,
                Padding1 = new Vector2(prototype.AlphaCutoff, 0f),
            };
            if (batch.Material is null || !batch.Parameters.Equals(parameters) || batch.Textures != textures)
            {
                IBuffer buffer = _device!.CreateBuffer(new BufferDescription
                {
                    Size = (ulong)Marshal.SizeOf<MaterialData>(), Usage = BufferUsage.Uniform | BufferUsage.TransferDestination,
                    Memory = MemoryUsage.CpuToGpu,
                });
                try { _device.UploadBufferData(buffer, StructuredSpan(in parameters)); }
                catch { buffer.Dispose(); throw; }
                RetireFoliageMaterial(batch);
                batch.Material = buffer;
                batch.Parameters = parameters;
                batch.Textures = textures;
            }
            if (albedoTexture is not null)
                TextureResidencyRequested?.Invoke(albedoTexture, float.MaxValue);
            batch.Mesh = mesh;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException)
        {
            batch.Mesh = null;
        }
    }

    private Mesh CreateFoliageCards()
    {
        Vertex[] vertices = new Vertex[8];
        for (int card = 0; card < 2; card++)
        for (int corner = 0; corner < 4; corner++)
        {
            float x = (corner & 1) == 0 ? -0.5f : 0.5f;
            float y = (corner & 2) == 0 ? 0f : 1f;
            vertices[card * 4 + corner] = new Vertex
            {
                Position = card == 0 ? new Vector3(x, y, 0f) : new Vector3(0f, y, -x),
                Normal = card == 0 ? Vector3.UnitZ : Vector3.UnitX,
                UV = new Vector2(x + 0.5f, 1f - y),
                Tangent = card == 0 ? new Vector4(1f, 0f, 0f, 1f) : new Vector4(0f, 0f, -1f, 1f),
            };
        }
        return new Mesh(_device!, vertices, [0, 1, 2, 1, 3, 2, 4, 5, 6, 5, 7, 6], "Terrain Foliage Cards", rayTracing: false);
    }

    private void DrawTerrainFoliage(ICommandBuffer commands, bool gameView, bool rt, bool ssgi,
        FrameAllocation cameraAllocation, FrameAllocation shadowAllocation, RenderGraphResource shadowDepth) =>
        DrawFoliageBatches(commands, gameView, new(false, false, rt, ssgi, MsaaActive ? ActiveMsaaSamples : 1u,
            _temporalEnabled, _rayTracingEnabled), cameraAllocation, shadowAllocation, shadowDepth);

    private void DrawTerrainFoliagePrepass(ICommandBuffer commands, bool gameView, bool gi, FrameAllocation cameraAllocation) =>
        DrawFoliageBatches(commands, gameView, new(true, gi, false, false, 1, false, false), cameraAllocation, default, null);

    private void DrawFoliageBatches(ICommandBuffer commands, bool gameView, FoliagePipelineKey key,
        FrameAllocation cameraAllocation, FrameAllocation shadowAllocation, RenderGraphResource? shadowDepth)
    {
        if (_foliageTiles.Count == 0)
            return;
        Matrix4x4 projection = gameView ? _gameCurrentViewProjection : _sceneCurrentViewProjection;
        Vector3 camera = gameView ? _gameSkyCameraPosition : _sceneSkyCameraPosition;
        TerrainMaterialPipeline? pipeline = null;
        foreach (FoliageTile tile in _foliageTiles.Values)
        {
            bool tileBound = false;
            Matrix4x4 clip = projection * tile.Model;
            foreach (FoliagePrototypeBatch batch in tile.Prototypes.Values)
            {
                if (batch.Mesh is not { } mesh)
                    continue;
                bool batchBound = false;
                float radius = batch.Prototype.Kind == TerrainFoliageKind.Texture
                    ? new Vector3(batch.Prototype.Width * 0.5f, batch.Prototype.Height, 0f).Length
                    : Vector3.Max(Vector3.Max(mesh.BoundsMax, -mesh.BoundsMin), Vector3.Zero).Length;
                radius *= batch.Prototype.MaxScale;
                Vector3 padding = new(radius, radius, radius);
                foreach (FoliageChunkBatch chunk in batch.Chunks.Values)
                {
                    if (chunk.Instances is null || !IsFoliageChunkVisible(chunk.Min - padding, chunk.Max + padding,
                        tile.Model, clip, camera, batch.Prototype.DrawDistance))
                        continue;
                    if (pipeline is null)
                    {
                        pipeline = GetFoliagePipeline(key);
                        commands.BindGraphicsPipeline(pipeline.Pipeline);
                        commands.BindDescriptorSet(CreateFoliageFrameSet(pipeline.Program, gameView, key, cameraAllocation,
                            shadowAllocation, shadowDepth), 0);
                    }
                    IShaderProgram program = pipeline.Program;
                    if (!tileBound)
                    {
                        ModelConstants transforms = ModelConstants.FromModel(tile.Model, tile.PreviousModel);
                        commands.PushConstants(StructuredSpan(in transforms), program.Reflection.PushConstants[0].Stages);
                        tileBound = true;
                    }
                    if (!batchBound)
                    {
                        commands.BindDescriptorSet(GetFoliageMaterialSet(batch, program, key.Prepass), 1);
                        commands.BindVertexBuffer(0, mesh.VertexBuffer);
                        commands.BindIndexBuffer(mesh.IndexBuffer, IndexType.UInt32);
                        batchBound = true;
                    }
                    if (!chunk.Sets.TryGetValue(program, out IDescriptorSet? set))
                    {
                        set = program.CreateDescriptorSet(2);
                        set.WriteStorageBuffer(0, chunk.Instances);
                        chunk.Sets.Add(program, set);
                    }
                    commands.BindDescriptorSet(set, 2);
                    commands.DrawIndexed(mesh.IndexCount, chunk.Count);
                    FoliageDrawCalls++;
                    FoliageDrawnInstances += chunk.Count;
                }
            }
        }
    }

    internal static bool IsFoliageChunkVisible(Vector3 min, Vector3 max, Matrix4x4 model, Matrix4x4 clip,
        Vector3 camera, float distance)
    {
        Vector3 center = Vector3.TransformPoint((min + max) * 0.5f, model);
        Vector3 extent = (max - min) * 0.5f;
        Vector3 x = Vector3.TransformDirection(new Vector3(extent.X, 0f, 0f), model);
        Vector3 y = Vector3.TransformDirection(new Vector3(0f, extent.Y, 0f), model);
        Vector3 z = Vector3.TransformDirection(new Vector3(0f, 0f, extent.Z), model);
        static Vector3 Abs(Vector3 value) => new(MathF.Abs(value.X), MathF.Abs(value.Y), MathF.Abs(value.Z));
        Vector3 worldExtent = Abs(x) + Abs(y) + Abs(z);
        Vector3 outside = Vector3.Max(Abs(center - camera) - worldExtent, Vector3.Zero);
        return outside.LengthSquared <= distance * distance && FrustumCulling.IsVisible(min, max, clip);
    }

    private IDescriptorSet CreateFoliageFrameSet(IShaderProgram program, bool gameView, FoliagePipelineKey key,
        FrameAllocation cameraAllocation, FrameAllocation shadowAllocation, RenderGraphResource? shadowDepth)
    {
        IDescriptorSet frame = program.CreateDescriptorSet(0);
        _frameSets[_activeFrameSlot].Add(frame);
        frame.WriteUniformBuffer(0, _uniformRing!.Buffer, cameraAllocation.Offset, (ulong)CameraData.SizeInBytes);
        if (key.Prepass)
            return frame;
        frame.WriteUniformBuffer(1, _uniformRing.Buffer, shadowAllocation.Offset, (ulong)Marshal.SizeOf<ShadowData>());
        frame.WriteTexture(2, _graph!.GetTexture(shadowDepth!));
        frame.WriteSampler(3, _shadowCompareSampler!);
        BindClusteredLighting(frame, gameView, 4, 11, 12);
        frame.WriteTexture(5, _iblResources!.Irradiance);
        frame.WriteTexture(6, _iblResources.PrefilteredSpecular);
        frame.WriteTexture(7, _iblResources.BrdfLut);
        frame.WriteSampler(8, _iblResources.Sampler);
        if (key.Rt)
        {
            frame.WriteTexture(9, _graph.GetTexture(gameView ? _gameRtResolvedVisibility! : _rtResolvedVisibility!));
            FrameAllocation control = gameView ? _rtGameControlAllocation : _rtSceneControlAllocation;
            frame.WriteUniformBuffer(10, _uniformRing.Buffer, control.Offset, (ulong)RtShadowControl.SizeInBytes);
        }
        return frame;
    }

    private IDescriptorSet GetFoliageMaterialSet(FoliagePrototypeBatch batch, IShaderProgram program, bool prepass)
    {
        if (batch.Sets.TryGetValue(program, out IDescriptorSet? set))
            return set;
        set = program.CreateDescriptorSet(1);
        set.WriteUniformBuffer(0, batch.Material!);
        set.WriteSampler(6, _linearSampler!);
        if (prepass)
        {
            set.WriteTexture(1, batch.Textures.Albedo);
            set.WriteTexture(3, batch.Textures.Roughness);
            set.WriteTexture(4, batch.Textures.Normal);
        }
        else
            WriteMaterialTextures(set, batch.Textures);
        batch.Sets.Add(program, set);
        return set;
    }

    private TerrainMaterialPipeline GetFoliagePipeline(FoliagePipelineKey key)
    {
        if (_foliagePipelines.TryGetValue(key, out TerrainMaterialPipeline? pipeline))
            return pipeline;
        Dictionary<string, string?> defines = key.Prepass ? [] : PbrDefines(key.Ssgi);
        if (key.Rt) defines["RT_SHADOWS"] = "1";
        if (key.Gi) defines["RT_GI_SURFACE"] = "1";
        string source = key.Prepass ? "TerrainFoliagePrepass.slang" : "TerrainFoliage.slang";
        IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(Path.Combine(_shaderDirectory, source),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], defines));
        try
        {
            pipeline = new(program, _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = key.Prepass ? "TerrainFoliagePrepass" : "TerrainFoliage",
                ShaderProgram = program, VertexLayouts = [Vertex.Layout], CullMode = CullMode.None,
                DepthTest = true, DepthWrite = true, DepthAttachmentFormat = TextureFormat.D32Float, SampleCount = key.Samples,
                ColorAttachmentFormats = key.Prepass
                    ? key.Gi ? [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float, TextureFormat.R32G32B32A32Float]
                        : [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float]
                    : key.Ssgi ? SsgiColorFormats() : PbrColorFormats(),
            }));
            _foliagePipelines.Add(key, pipeline);
            return pipeline;
        }
        catch { program.Dispose(); throw; }
    }

    private void RetireFoliageChunk(FoliageChunkBatch chunk)
    {
        foreach (IDescriptorSet set in chunk.Sets.Values) RetireTerrainResource(set);
        chunk.Sets.Clear();
        if (chunk.Instances is not null) RetireTerrainResource(chunk.Instances);
        chunk.Instances = null;
    }

    private void RetireFoliageMaterial(FoliagePrototypeBatch batch)
    {
        foreach (IDescriptorSet set in batch.Sets.Values) RetireTerrainResource(set);
        batch.Sets.Clear();
        if (batch.Material is not null) RetireTerrainResource(batch.Material);
        batch.Material = null;
    }

    private void RetireFoliagePrototype(FoliagePrototypeBatch batch)
    {
        foreach (FoliageChunkBatch chunk in batch.Chunks.Values) RetireFoliageChunk(chunk);
        RetireFoliageMaterial(batch);
    }

    private void RemoveTerrainFoliage(Terrain terrain)
    {
        if (_foliageTiles.Remove(terrain, out FoliageTile? tile))
            foreach (FoliagePrototypeBatch batch in tile.Prototypes.Values) RetireFoliagePrototype(batch);
    }

    private void ClearTerrainFoliage()
    {
        foreach (FoliageTile tile in _foliageTiles.Values)
        foreach (FoliagePrototypeBatch batch in tile.Prototypes.Values)
            RetireFoliagePrototype(batch);
        _foliageTiles.Clear();
        foreach (TerrainMaterialPipeline pipeline in _foliagePipelines.Values) RetireTerrainResource(pipeline);
        _foliagePipelines.Clear();
        if (_foliageCards is not null) RetireTerrainResource(_foliageCards);
        _foliageCards = null;
        BeginTerrainFoliageFrame();
    }
}
