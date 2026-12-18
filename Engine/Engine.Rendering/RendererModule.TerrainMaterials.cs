using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private sealed record TerrainMaterialPipeline(IShaderProgram Program, IGraphicsPipeline Pipeline) : IDisposable
    {
        public void Dispose()
        {
            Pipeline.Dispose();
            Program.Dispose();
        }
    }

    private readonly Dictionary<(int Banks, bool Rt, bool Ssgi, uint Samples, bool Prepass, bool Gi), TerrainMaterialPipeline> _terrainMaterialPipelines = [];
    public void RetireTexture(ITexture texture) => RetireTerrainResource(texture);

    public void RetireTexture(ITexture texture, Action completion) =>
        RetireTerrainResource(new RetiredTexture(texture, completion));

    private sealed class RetiredTexture(ITexture texture, Action completion) : IDisposable
    {
        public void Dispose()
        {
            texture.Dispose();
            completion();
        }
    }

    private TerrainTextureBankPool? _terrainTextureBanks;
    private readonly Dictionary<RenderItem, TerrainMaterialResources> _terrainMaterialItems = [];

    private bool CanUseTerrainMaterials(Terrain terrain, TerrainData data) =>
        _device is not null && _compiler is not null && _defaultMaterialTextures is not null;

    private void SetTerrainLayeredMaterial(TerrainChunk chunk)
    {
        Material material = CreateMaterial();
        material.AlbedoColor = Vector3.One;
        _materials.Remove(chunk.Material);
        RetireTerrainResource(chunk.Material);
        foreach (ITexture texture in chunk.Textures)
            RetireTerrainResource(texture);
        chunk.Textures = [];
        chunk.Material = material;
        chunk.Item.Material = material;
        chunk.Gpu = true;
        chunk.Preview = false;
    }

    private TerrainMaterialPipeline GetTerrainMaterialPipeline(int banks, bool rt, bool ssgi, uint samples, bool prepass = false, bool gi = false)
    {
        var key = (banks, rt, ssgi, samples, prepass, gi);
        if (_terrainMaterialPipelines.TryGetValue(key, out TerrainMaterialPipeline? existing))
            return existing;
        Dictionary<string, string?> defines = prepass ? [] : PbrDefines(ssgi);
        defines["TERRAIN_LAYERED"] = "1";
        defines["TERRAIN_TEXTURE_COUNT"] = banks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (rt)
            defines["RT_SHADOWS"] = "1";
        if (gi)
            defines["RT_GI_SURFACE"] = "1";
        IShaderProgram program = _device!.CreateShaderProgram(_compiler!.CompileProgram(
            Path.Combine(_shaderDirectory, prepass ? "RtPrepass.slang" : "PBR.slang"),
            [(ShaderStage.Vertex, "vsMain"), (ShaderStage.Fragment, "psMain")], defines));
        try
        {
            IGraphicsPipeline pipeline = _device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Name = prepass ? "TerrainPrepass" : "TerrainLayered",
                ShaderProgram = program,
                VertexLayouts = [Vertex.Layout],
                CullMode = CullMode.None,
                DepthTest = true,
                DepthWrite = true,
                ColorAttachmentFormats = prepass
                    ? gi ? [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float, TextureFormat.R32G32B32A32Float]
                        : [TextureFormat.R16G16B16A16Float, TextureFormat.R16G16B16A16Float]
                    : ssgi ? SsgiColorFormats() : PbrColorFormats(),
                DepthAttachmentFormat = TextureFormat.D32Float,
                SampleCount = samples,
            });
            TerrainMaterialPipeline result = new(program, pipeline);
            _terrainMaterialPipelines.Add(key, result);
            return result;
        }
        catch
        {
            program.Dispose();
            throw;
        }
    }

    private TerrainMaterialResources CreateTerrainMaterialResources(Terrain terrain, TerrainState state)
    {
        TerrainData data = state.Data!;
        int count = data.WeightLayerCount;
        TerrainLayerData[] layers = new TerrainLayerData[count];
        ITexture[] sources = new ITexture[checked(count * 7)];
        MaterialTextureSet defaults = _defaultMaterialTextures!.TextureSet;
        for (int i = 0; i < count; i++)
        {
            MaterialProperties properties = state.Layers[i].Properties ?? new MaterialProperties();
            layers[i] = new TerrainLayerData
            {
                AlbedoMetallic = new Vector4(properties.AlbedoColor.X, properties.AlbedoColor.Y, properties.AlbedoColor.Z, properties.Metallic),
                EmissionRoughness = new Vector4(properties.EmissionColor.X, properties.EmissionColor.Y, properties.EmissionColor.Z, properties.Roughness),
                UvScaleOffset = new Vector4(properties.UvScale.X, properties.UvScale.Y, properties.UvOffset.X, properties.UvOffset.Y),
                NormalAoEmissionLegacy = new Vector4(properties.NormalScale, properties.AoStrength, properties.EmissiveIntensity, properties.LegacyEmission ? 1f : 0f),
                MetallicChannel = (uint)properties.MetallicChannel,
                RoughnessChannel = (uint)properties.RoughnessChannel,
                AoChannel = (uint)properties.AmbientOcclusionChannel,
                MissingMaterial = state.Layers[i].Properties is null ? 1u : 0u,
            };
            int start = i * 7;
            sources[start] = ResolveTexture(properties.AlbedoTexture, MaterialTextureSlot.Albedo) ?? defaults.Albedo;
            sources[start + 1] = ResolveTexture(properties.MetallicTexture, MaterialTextureSlot.Metallic) ?? defaults.Metallic;
            sources[start + 2] = ResolveTexture(properties.RoughnessTexture, MaterialTextureSlot.Roughness) ?? defaults.Roughness;
            sources[start + 3] = ResolveTexture(properties.NormalTexture, MaterialTextureSlot.Normal) ?? defaults.Normal;
            layers[i].Padding0 = sources[start + 3].Format == TextureFormat.BC5Unorm ? 1u : 0u;
            sources[start + 4] = ResolveTexture(properties.AmbientOcclusionTexture, MaterialTextureSlot.AmbientOcclusion) ?? defaults.AmbientOcclusion;
            sources[start + 5] = ResolveTexture(properties.EmissionTexture, MaterialTextureSlot.Emission) ?? defaults.Emission!;
            sources[start + 6] = terrain.MicroHeightBlend > 0f
                ? ResolveTexture(properties.HeightTexture, MaterialTextureSlot.Height) ?? defaults.Height! : defaults.Height!;
        }
        TerrainWeightMap? weights = null;
        IBuffer? layerBuffer = null;
        IBuffer? constantsBuffer = null;
        ITexture[] banks = [];
        TerrainTextureBankPool.Lease? bankLease = null;
        try
        {
            _terrainTextureBanks ??= new TerrainTextureBankPool(_device!);
            bankLease = _terrainTextureBanks.Acquire(sources);
            banks = bankLease.Banks;
            uint[] references = bankLease.References;
            for (int i = 0; i < count; i++)
            {
                layers[i].Albedo = references[i * 7];
                layers[i].Metallic = references[i * 7 + 1];
                layers[i].Roughness = references[i * 7 + 2];
                layers[i].Normal = references[i * 7 + 3];
                layers[i].AmbientOcclusion = references[i * 7 + 4];
                layers[i].Emission = references[i * 7 + 5];
                layers[i].Height = references[i * 7 + 6];
            }
            weights = new TerrainWeightMap(_device!, data, state.TextureResolution, compact: true);
            weights.Update();
            layerBuffer = _device!.CreateBuffer(new BufferDescription
            {
                Size = checked((ulong)(Marshal.SizeOf<TerrainLayerData>() * count)),
                Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
                ElementStride = (uint)Marshal.SizeOf<TerrainLayerData>(),
            });
            _device.UploadBufferData(layerBuffer, MemoryMarshal.AsBytes(layers.AsSpan()));
            float slopeStart = Math.Clamp(terrain.AutoTextureSlopeStart, 0f, 89.9f);
            float slopeEnd = Math.Clamp(terrain.AutoTextureSlopeEnd, slopeStart + 0.1f, 90f);
            TerrainLayerConstants constants = new()
            {
                Size = new Vector2(terrain.SizeX, terrain.SizeZ),
                LayerCount = (uint)count,
                WeightResolution = (uint)state.TextureResolution,
                Surface = new Vector4(Math.Clamp(terrain.MicroHeightBlend, 0f, 1f), Math.Clamp(terrain.TriplanarBlend, 0f, 1f),
                    Math.Clamp(terrain.TilingVariation, 0f, 1f), weights.IsCompact ? 1f : 0f),
                Slope = new Vector4(slopeStart, slopeEnd, Math.Clamp(terrain.AutoTextureSlopeLayer, 0, count - 1), terrain.AutoTextureBySlope ? 1f : 0f),
                AutoTexture = new Vector4(terrain.AutoTextureStartHeight, MathF.Max(terrain.AutoTextureHeightInterval, 0.001f),
                    Math.Clamp(terrain.AutoTextureBlendDistance, 0.001f, MathF.Max(terrain.AutoTextureHeightInterval, 0.001f)), terrain.AutoTextureByHeight ? 1f : 0f),
            };
            constantsBuffer = _device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)Marshal.SizeOf<TerrainLayerConstants>(),
                Usage = BufferUsage.Uniform | BufferUsage.TransferDestination,
                Memory = MemoryUsage.CpuToGpu,
            });
            _device.UploadBufferData(constantsBuffer, StructuredSpan(in constants));
            return new TerrainMaterialResources
            {
                Weights = weights, Layers = layerBuffer, Constants = constantsBuffer, Textures = banks,
                LayerData = layers, Parameters = constants, BankLease = bankLease, SourceTextures = sources.Distinct().ToArray(),
                MaximumTextureSpan = layers.Max(layer => 1f / MathF.Max(MathF.Max(MathF.Abs(layer.UvScaleOffset.X), MathF.Abs(layer.UvScaleOffset.Y)), 0.0001f)),
            };
        }
        catch
        {
            weights?.Dispose();
            layerBuffer?.Dispose();
            constantsBuffer?.Dispose();
            bankLease?.Dispose();
            throw;
        }
    }

    private void BindTerrainDetail(ICommandBuffer commands, IShaderProgram program, in RayTracingDrawItem draw)
    {
        if (draw.TerrainMorphOffsets is null)
            return;
        FrameAllocation allocation = _uniformRing!.Allocate(16);
        Vector4 morph = new(draw.TerrainMorph, 0, 0, 0);
        _uniformRing.Write(allocation, StructuredSpan(in morph));
        IDescriptorSet set = program.CreateDescriptorSet(3);
        set.WriteUniformBuffer(0, _uniformRing.Buffer, allocation.Offset, 16);
        set.WriteStorageBuffer(1, draw.TerrainMorphOffsets);
        _frameSets[_activeFrameSlot].Add(set);
        commands.BindDescriptorSet(set, 3);
    }

    private static IDescriptorSet GetTerrainParameterSet(TerrainMaterialResources resources, IShaderProgram program, IBuffer parameters)
    {
        var key = (program, parameters);
        if (resources.MaterialSets.TryGetValue(key, out IDescriptorSet? existing))
            return existing;
        IDescriptorSet set = program.CreateDescriptorSet(1);
        try
        {
            set.WriteUniformBuffer(0, parameters);
            resources.MaterialSets.Add(key, set);
            return set;
        }
        catch
        {
            set.Dispose();
            throw;
        }
    }

    private IDescriptorSet GetTerrainMaterialSet(TerrainMaterialResources resources, IShaderProgram program)
    {
        if (resources.Sets.TryGetValue(program, out IDescriptorSet? existing))
            return existing;
        IDescriptorSet set = program.CreateDescriptorSet(2);
        try
        {
            set.WriteTexture(0, resources.Weights.Texture);
            set.WriteStorageBuffer(1, resources.Layers);
            set.WriteTextureArray(2, resources.Textures);
            set.WriteSampler(3, _linearSampler!);
            set.WriteUniformBuffer(4, resources.Constants);
            resources.Sets.Add(program, set);
            return set;
        }
        catch
        {
            set.Dispose();
            throw;
        }
    }
}
