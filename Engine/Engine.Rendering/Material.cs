using System.Runtime.CompilerServices;
using Engine.Mathematics;
using Engine.Scene;
using Engine.RHI;

[assembly: InternalsVisibleTo("Engine.Tests.Rendering")]

namespace Engine.Rendering;

public enum LightType
{
    Directional,
    Point,
    Spot,
}

public sealed class Light
{
    public LightType Type { get; set; } = LightType.Directional;
    public Vector3 DirectionOrPosition { get; set; } = new(0.5f, -1f, 0.3f);
    public Vector3 Color { get; set; } = new(1f, 1f, 1f);
    public float Intensity { get; set; } = 1f;
    public float Range { get; set; } = 20f;
    public Vector3 Direction { get; set; } = new(0f, 0f, -1f);
    public float InnerConeAngle { get; set; } = 20f;
    public float OuterConeAngle { get; set; } = 30f;

    public static Light Directional(Vector3 direction, Vector3 color, float intensity = 1f) => new()
    {
        Type = LightType.Directional,
        DirectionOrPosition = direction.Normalized,
        Color = color,
        Intensity = intensity,
    };

    public static Light Point(Vector3 position, Vector3 color, float intensity = 1f, float range = 20f) => new()
    {
        Type = LightType.Point,
        DirectionOrPosition = position,
        Color = color,
        Intensity = intensity,
        Range = range,
    };

    public static Light Spot(Vector3 position, Vector3 direction, Vector3 color, float intensity = 1f, float range = 20f, float innerConeAngle = 20f, float outerConeAngle = 30f) => new()
    {
        Type = LightType.Spot,
        DirectionOrPosition = position,
        Direction = direction.Normalized,
        Color = color,
        Intensity = intensity,
        Range = range,
        InnerConeAngle = innerConeAngle,
        OuterConeAngle = outerConeAngle,
    };
}

public enum MaterialTextureSlot
{
    Albedo,
    Metallic,
    Roughness,
    Normal,
    AmbientOcclusion,
    Emission,
    Height,
}

public readonly record struct MaterialTextureSet(
    ITexture Albedo,
    ITexture Metallic,
    ITexture Roughness,
    ITexture Normal,
    ITexture AmbientOcclusion,
    ITexture? Emission = null,
    ITexture? Height = null)
{
    public ITexture this[MaterialTextureSlot slot] => slot switch
    {
        MaterialTextureSlot.Albedo => Albedo,
        MaterialTextureSlot.Metallic => Metallic,
        MaterialTextureSlot.Roughness => Roughness,
        MaterialTextureSlot.Normal => Normal,
        MaterialTextureSlot.AmbientOcclusion => AmbientOcclusion,
        MaterialTextureSlot.Emission => Emission ?? Albedo,
        MaterialTextureSlot.Height => Height ?? Albedo,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
    };
}

public sealed class MaterialDefaultTextures : IDisposable
{
    private readonly ITexture _whiteLinear;
    private bool _disposed;

    public ITexture WhiteSrgb { get; }
    public ITexture WhiteLinear => _whiteLinear;
    public ITexture BlackLinear { get; }
    public ITexture FlatNormal { get; }
    public ITexture NeutralHeight { get; }

    public MaterialTextureSet TextureSet => new(
        WhiteSrgb,
        _whiteLinear,
        _whiteLinear,
        FlatNormal,
        _whiteLinear,
        WhiteSrgb,
        NeutralHeight);

    private MaterialDefaultTextures(
        ITexture whiteSrgb,
        ITexture whiteLinear,
        ITexture blackLinear,
        ITexture flatNormal,
        ITexture neutralHeight)
    {
        WhiteSrgb = whiteSrgb;
        _whiteLinear = whiteLinear;
        BlackLinear = blackLinear;
        FlatNormal = flatNormal;
        NeutralHeight = neutralHeight;
    }

    public static MaterialDefaultTextures Create(IDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        ITexture? whiteSrgb = null;
        ITexture? whiteLinear = null;
        ITexture? blackLinear = null;
        ITexture? flatNormal = null;
        ITexture? neutralHeight = null;
        try
        {
            whiteSrgb = CreateTexture(device, TextureFormat.R8G8B8A8Srgb, [255, 255, 255, 255]);
            whiteLinear = CreateTexture(device, TextureFormat.R8G8B8A8UNorm, [255, 255, 255, 255]);
            blackLinear = CreateTexture(device, TextureFormat.R8G8B8A8UNorm, [0, 0, 0, 255]);
            flatNormal = CreateTexture(device, TextureFormat.R8G8B8A8UNorm, [128, 128, 255, 255]);
            neutralHeight = CreateTexture(device, TextureFormat.R8G8B8A8UNorm, [128, 128, 128, 255]);
            return new MaterialDefaultTextures(whiteSrgb, whiteLinear, blackLinear, flatNormal, neutralHeight);
        }
        catch
        {
            whiteSrgb?.Dispose();
            whiteLinear?.Dispose();
            blackLinear?.Dispose();
            flatNormal?.Dispose();
            neutralHeight?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        WhiteSrgb.Dispose();
        _whiteLinear.Dispose();
        BlackLinear.Dispose();
        FlatNormal.Dispose();
        NeutralHeight.Dispose();
    }

    private static ITexture CreateTexture(IDevice device, TextureFormat format, byte[] pixels)
    {
        ITexture texture = device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(1, 1),
            Format = format,
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
        });
        try
        {
            device.UploadTextureData(texture, pixels);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }
}

public sealed class Material : IDisposable
{
    public Vector3 AlbedoColor { get; set; } = new(0.8f, 0.8f, 0.8f);
    public float Metallic { get; set; }
    public float Roughness { get; set; } = 0.5f;
    public float EmissiveIntensity { get; set; }
    public float Opacity { get; set; } = 1f;
    public bool Transparent { get; set; }
    public Vector3 EmissionColor { get; set; } = Vector3.One;
    public bool LegacyEmission { get; set; } = true;
    public Vector2 UvOffset { get; set; }
    public TextureChannel MetallicChannel { get; set; }
    public TextureChannel RoughnessChannel { get; set; }
    public TextureChannel AmbientOcclusionChannel { get; set; }
    public Vector2 UvScale { get; set; } = new(1f, 1f);
    public float NormalScale { get; set; } = 1f;
    public float AoStrength { get; set; } = 1f;
    public ITexture? EmissionTexture { get; set; }
    public ITexture? HeightTexture { get; set; }
    public ITexture? AlbedoTexture { get; set; }
    public ITexture? MetallicTexture { get; set; }
    public ITexture? RoughnessTexture { get; set; }
    public ITexture? NormalTexture { get; set; }
    public ITexture? AmbientOcclusionTexture { get; set; }

    public MaterialTextureSet ResolveTextures(MaterialDefaultTextures defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        MaterialTextureSet fallback = defaults.TextureSet;
        return new MaterialTextureSet(
            AlbedoTexture ?? fallback.Albedo,
            MetallicTexture ?? fallback.Metallic,
            RoughnessTexture ?? fallback.Roughness,
            NormalTexture ?? fallback.Normal,
            AmbientOcclusionTexture ?? fallback.AmbientOcclusion,
            EmissionTexture ?? fallback.Emission,
            HeightTexture ?? fallback.Height);
    }

    public ITexture? GetTexture(MaterialTextureSlot slot) => slot switch
    {
        MaterialTextureSlot.Albedo => AlbedoTexture,
        MaterialTextureSlot.Metallic => MetallicTexture,
        MaterialTextureSlot.Roughness => RoughnessTexture,
        MaterialTextureSlot.Normal => NormalTexture,
        MaterialTextureSlot.AmbientOcclusion => AmbientOcclusionTexture,
        MaterialTextureSlot.Emission => EmissionTexture,
        MaterialTextureSlot.Height => HeightTexture,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
    };

    public void SetTexture(MaterialTextureSlot slot, ITexture? texture)
    {
        switch (slot)
        {
            case MaterialTextureSlot.Albedo:
                AlbedoTexture = texture;
                break;
            case MaterialTextureSlot.Metallic:
                MetallicTexture = texture;
                break;
            case MaterialTextureSlot.Roughness:
                RoughnessTexture = texture;
                break;
            case MaterialTextureSlot.Normal:
                NormalTexture = texture;
                break;
            case MaterialTextureSlot.AmbientOcclusion:
                AmbientOcclusionTexture = texture;
                break;
            case MaterialTextureSlot.Emission:
                EmissionTexture = texture;
                break;
            case MaterialTextureSlot.Height:
                HeightTexture = texture;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(slot), slot, null);
        }
    }

    internal IBuffer ParamsBuffer { get; set; } = null!;
    internal IDescriptorSet? Set { get; set; }
    internal IDescriptorSet? RtSet { get; set; }
    internal IDescriptorSet? TransparentSet { get; set; }
    internal IDescriptorSet? RtTransparentSet { get; set; }
    internal IDescriptorSet? VgSet { get; set; }
    internal IDescriptorSet? RtVgSet { get; set; }
    internal IDescriptorSet? SsgiSet { get; set; }
    internal IDescriptorSet? RtSsgiSet { get; set; }
    internal IDescriptorSet? SsgiVgSet { get; set; }
    internal IDescriptorSet? RtSsgiVgSet { get; set; }
    internal IDescriptorSet? RtPrepassSet { get; set; }
    internal IDescriptorSet? RtGiPrepassSet { get; set; }
    internal IDescriptorSet? RtVgPrepassSet { get; set; }
    internal IDescriptorSet? RtVgGiPrepassSet { get; set; }
    internal bool ParamsDirty { get; set; } = true;

    public MaterialData ToData()
    {
        return new MaterialData
        {
            AlbedoColor = AlbedoColor,
            Metallic = Metallic,
            Roughness = Roughness,
            UvScale = UvScale,
            NormalScale = NormalScale,
            AoStrength = AoStrength,
            EmissiveIntensity = EmissiveIntensity,
            Opacity = Opacity,
            Transparent = Transparent ? 1u : 0u,
            EmissionColor = EmissionColor,
            UvOffset = UvOffset,
            MetallicChannel = (uint)MetallicChannel,
            RoughnessChannel = (uint)RoughnessChannel,
            AmbientOcclusionChannel = (uint)AmbientOcclusionChannel,
            LegacyEmission = LegacyEmission ? 1u : 0u,
            Padding0 = NormalTexture?.Format == TextureFormat.BC5Unorm ? 1f : 0f,
        };
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Set?.Dispose();
        RtSet?.Dispose();
        VgSet?.Dispose();
        RtVgSet?.Dispose();
        SsgiSet?.Dispose();
        RtSsgiSet?.Dispose();
        SsgiVgSet?.Dispose();
        RtSsgiVgSet?.Dispose();
        TransparentSet?.Dispose();
        RtTransparentSet?.Dispose();
        RtPrepassSet?.Dispose();
        RtGiPrepassSet?.Dispose();
        RtVgPrepassSet?.Dispose();
        RtVgGiPrepassSet?.Dispose();
        ParamsBuffer?.Dispose();
    }
}

public sealed class RenderItem
{
    private Matrix4x4 _modelMatrix;
    private Transform? _modelMatrixTransform;
    private ulong _modelMatrixVersion;
    private bool _modelMatrixHadParent;

    public required Mesh Mesh { get; set; }
    public required Material Material { get; set; }
    public Vector3 Position { get; set; } = Vector3.Zero;
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    public Vector3 Scale { get; set; } = Vector3.One;
    public MeshRenderingMode RenderingMode { get; set; } = MeshRenderingMode.Full;

    internal TerrainMaterialResources? TerrainMaterials { get; set; }
    internal TerrainDetailGeometry? TerrainDetail { get; set; }
    internal float TerrainMaximumPixelError { get; set; } = 1f;
    internal Transform? BoundTransform { get; set; }
    internal Transform? MeshTransform { get; set; }
    internal MeshRenderer? SourceRenderer { get; set; }

    internal float RenderInterpolationAlpha
    {
        get;
        set
        {
            field = value;
            _modelMatrixTransform = null;
        }
    } = 1f;

    public Matrix4x4 ModelMatrix
    {
        get
        {
            if ((MeshTransform ?? BoundTransform) is not { } transform)
                return Matrix4x4.CreateTRS(Position, Rotation, Scale);

            bool hasParent = transform.Parent is not null;
            if (transform == _modelMatrixTransform && transform.RenderMatrixVersion == _modelMatrixVersion
                && hasParent == _modelMatrixHadParent)
                return _modelMatrix;

            _modelMatrix = transform.GetInterpolatedWorldMatrix(RenderInterpolationAlpha);
            _modelMatrixTransform = transform;
            _modelMatrixVersion = transform.RenderMatrixVersion;
            _modelMatrixHadParent = hasParent;
            return _modelMatrix;
        }
    }
}
