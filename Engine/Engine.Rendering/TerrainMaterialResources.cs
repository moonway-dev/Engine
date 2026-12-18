using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
internal struct TerrainLayerData
{
    public Vector4 AlbedoMetallic;
    public Vector4 EmissionRoughness;
    public Vector4 UvScaleOffset;
    public Vector4 NormalAoEmissionLegacy;
    public uint MetallicChannel;
    public uint RoughnessChannel;
    public uint AoChannel;
    public uint MissingMaterial;
    public uint Albedo;
    public uint Metallic;
    public uint Roughness;
    public uint Normal;
    public uint AmbientOcclusion;
    public uint Emission;
    public uint Padding0;
    public uint Height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TerrainLayerConstants
{
    public Vector2 Size;
    public uint LayerCount;
    public uint WeightResolution;
    public Vector4 AutoTexture;
    public Vector4 Surface;
    public Vector4 Slope;
}

internal sealed class TerrainMaterialResources : IDisposable
{
    public const int RayTracingBankCapacity = 32;
    public required TerrainWeightMap Weights;
    public required IBuffer Layers;
    public required IBuffer Constants;
    public required TerrainLayerData[] LayerData;
    public required TerrainLayerConstants Parameters;
    public required ITexture[] Textures;
    public ITexture[] SourceTextures = [];
    public float MaximumTextureSpan = 1;
    public IDisposable? BankLease;
    public readonly Dictionary<IShaderProgram, IDescriptorSet> Sets = [];
    public readonly Dictionary<(IShaderProgram Program, IBuffer Parameters), IDescriptorSet> MaterialSets = [];

    public void Dispose()
    {
        foreach (IDescriptorSet set in Sets.Values)
            set.Dispose();
        foreach (IDescriptorSet set in MaterialSets.Values)
            set.Dispose();
        Weights.Dispose();
        Layers.Dispose();
        Constants.Dispose();
        if (BankLease is not null)
            BankLease.Dispose();
        else
            foreach (ITexture texture in Textures)
                texture.Dispose();
    }

    internal static (ITexture[] Banks, uint[] References) CreateTextureBanks(IDevice device, IReadOnlyList<ITexture> textures)
    {
        Dictionary<ITexture, uint> references = [];
        List<List<ITexture>> groups = [];
        foreach (ITexture texture in textures)
        {
            if (references.ContainsKey(texture))
                continue;
            if (texture.Dimension != TextureDimension.Texture2D)
                throw new NotSupportedException("Terrain materials require two-dimensional source textures.");
            int bank = groups.FindIndex(group => group.Count < 2048 && group[0].Width == texture.Width
                && group[0].Height == texture.Height && group[0].Format == texture.Format && group[0].MipLevels == texture.MipLevels
                && (TextureSampling.View(group[0])?.BaseMipLevel ?? 0) == (TextureSampling.View(texture)?.BaseMipLevel ?? 0));
            if (bank < 0)
            {
                bank = groups.Count;
                groups.Add([]);
            }
            references.Add(texture, checked((uint)(bank << 16 | groups[bank].Count)));
            groups[bank].Add(texture);
        }
        uint limit = Math.Min(device.Features.MaxPerStageSampledImages, device.Features.MaxDescriptorSetSampledImages);
        if (limit != 0 && groups.Count + 6 > limit)
            throw new NotSupportedException($"Terrain uses {groups.Count} texture banks, exceeding the device descriptor limit {limit}.");
        List<ITexture> banks = [];
        try
        {
            device.FlushUploads();
            using ICommandBuffer commands = device.CreateCommandBuffer();
            commands.Begin();
            foreach (List<ITexture> group in groups)
            {
                ITexture first = group[0];
                uint firstMip = TextureSampling.View(first)?.BaseMipLevel ?? 0;
                ITexture bank = device.CreateTexture(new TextureDescription
                {
                    Extent = new Size2D((int)Math.Max(1u, first.Width >> (int)firstMip), (int)Math.Max(1u, first.Height >> (int)firstMip)),
                    Format = first.Format,
                    Dimension = TextureDimension.Texture2DArray,
                    ArrayLayers = (uint)group.Count,
                    MipLevels = first.MipLevels - firstMip,
                    Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
                });
                banks.Add(bank);
                commands.ImageBarrier(bank, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
                for (int layer = 0; layer < group.Count; layer++)
                {
                    ITexture source = group[layer];
                    commands.ImageBarrier(source, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal);
                    for (uint mip = firstMip; mip < source.MipLevels; mip++)
                        commands.CopyImageSubresource(source, mip, 0, bank, mip - firstMip, (uint)layer);
                    commands.ImageBarrier(source, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);
                }
                commands.ImageBarrier(bank, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
            }
            commands.End();
            device.Submit(commands);
            return (banks.ToArray(), textures.Select(texture => references[texture]).ToArray());
        }
        catch
        {
            foreach (ITexture bank in banks)
                bank.Dispose();
            throw;
        }
    }
}
