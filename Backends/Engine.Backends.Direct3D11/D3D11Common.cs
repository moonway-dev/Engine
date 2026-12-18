using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;
using D3D11PrimitiveTopology = Silk.NET.Core.Native.D3DPrimitiveTopology;

namespace Engine.Backends.Direct3D11;

internal sealed class D3D11Exception : Exception
{
    public D3D11Exception(string message)
        : base(message)
    {
    }

    public D3D11Exception(string message, int hresult)
        : base(message)
    {
        HResult = hresult;
    }
}

internal static class D3D11Map
{
    public static void Throw(int result, string operation)
    {
        if (result < 0)
            throw new D3D11Exception($"{operation} failed with HRESULT 0x{result:X8}.", result);
    }

    public static bool IsDepth(TextureFormat format) => format.IsDepth();

    public static Format Format(TextureFormat format) => format switch
    {
        TextureFormat.BC4Unorm => Silk.NET.DXGI.Format.FormatBC4Unorm,
        TextureFormat.BC5Unorm => Silk.NET.DXGI.Format.FormatBC5Unorm,
        TextureFormat.BC7Unorm => Silk.NET.DXGI.Format.FormatBC7Unorm,
        TextureFormat.BC7Srgb => Silk.NET.DXGI.Format.FormatBC7UnormSrgb,
        TextureFormat.R8Unorm => Silk.NET.DXGI.Format.FormatR8Unorm,
        TextureFormat.R8G8B8A8UNorm => Silk.NET.DXGI.Format.FormatR8G8B8A8Unorm,
        TextureFormat.R8G8B8A8Srgb => Silk.NET.DXGI.Format.FormatR8G8B8A8UnormSrgb,
        TextureFormat.B8G8R8A8UNorm => Silk.NET.DXGI.Format.FormatB8G8R8A8Unorm,
        TextureFormat.B8G8R8A8Srgb => Silk.NET.DXGI.Format.FormatB8G8R8A8UnormSrgb,
        TextureFormat.R16G16B16A16Float => Silk.NET.DXGI.Format.FormatR16G16B16A16Float,
        TextureFormat.R32G32B32A32Float => Silk.NET.DXGI.Format.FormatR32G32B32A32Float,
        TextureFormat.R11G11B10Float => Silk.NET.DXGI.Format.FormatR11G11B10Float,
        TextureFormat.R16G16Float => Silk.NET.DXGI.Format.FormatR16G16Float,
        TextureFormat.R32Float => Silk.NET.DXGI.Format.FormatR32Float,
        TextureFormat.D16Unorm => Silk.NET.DXGI.Format.FormatD16Unorm,
        TextureFormat.D32Float => Silk.NET.DXGI.Format.FormatD32Float,
        TextureFormat.D24UnormS8Uint => Silk.NET.DXGI.Format.FormatD24UnormS8Uint,
        TextureFormat.D32FloatS8Uint => Silk.NET.DXGI.Format.FormatD32FloatS8X24Uint,
        _ => throw new D3D11Exception($"Unsupported texture format {format}."),
    };

    public static Format ResourceFormat(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => Silk.NET.DXGI.Format.FormatR8Typeless,
        TextureFormat.R8G8B8A8UNorm or TextureFormat.R8G8B8A8Srgb => Silk.NET.DXGI.Format.FormatR8G8B8A8Typeless,
        TextureFormat.B8G8R8A8UNorm or TextureFormat.B8G8R8A8Srgb => Silk.NET.DXGI.Format.FormatB8G8R8A8Typeless,
        TextureFormat.R16G16B16A16Float => Silk.NET.DXGI.Format.FormatR16G16B16A16Typeless,
        TextureFormat.R32G32B32A32Float => Silk.NET.DXGI.Format.FormatR32G32B32A32Typeless,
        TextureFormat.D16Unorm => Silk.NET.DXGI.Format.FormatR16Typeless,
        TextureFormat.D32Float => Silk.NET.DXGI.Format.FormatR32Typeless,
        TextureFormat.D24UnormS8Uint => Silk.NET.DXGI.Format.FormatR24G8Typeless,
        TextureFormat.D32FloatS8Uint => Silk.NET.DXGI.Format.FormatR32G8X24Typeless,
        _ => Format(format),
    };

    public static Format ShaderResourceFormat(TextureFormat format) => format switch
    {
        TextureFormat.D16Unorm => Silk.NET.DXGI.Format.FormatR16Unorm,
        TextureFormat.D32Float => Silk.NET.DXGI.Format.FormatR32Float,
        TextureFormat.D24UnormS8Uint => Silk.NET.DXGI.Format.FormatR24UnormX8Typeless,
        TextureFormat.D32FloatS8Uint => Silk.NET.DXGI.Format.FormatR32FloatX8X24Typeless,
        _ => Format(format),
    };

    public static Format ResolveTargetFormat(TextureFormat format) => format switch
    {
        TextureFormat.D32Float => Silk.NET.DXGI.Format.FormatR32Float,
        TextureFormat.D16Unorm => Silk.NET.DXGI.Format.FormatR16Unorm,
        _ => throw new D3D11Exception($"Multisampled {format} depth cannot be resolved by Direct3D 11."),
    };

    public static uint BytesPerPixel(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => 1u,
        TextureFormat.R8G8B8A8UNorm or TextureFormat.R8G8B8A8Srgb or TextureFormat.B8G8R8A8UNorm
            or TextureFormat.B8G8R8A8Srgb or TextureFormat.D32Float or TextureFormat.D24UnormS8Uint => 4u,
        TextureFormat.D32FloatS8Uint or TextureFormat.R16G16B16A16Float => 8u,
        TextureFormat.R32G32B32A32Float => 16u,
        TextureFormat.R11G11B10Float or TextureFormat.R16G16Float or TextureFormat.R32Float => 4u,
        TextureFormat.D16Unorm => 2u,
        _ => throw new D3D11Exception($"Unsupported texture format {format}."),
    };

    public static Usage BufferUsageOf(MemoryUsage memory) => memory switch
    {
        MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly => Usage.Dynamic,
        MemoryUsage.GpuToCpu => Usage.Staging,
        _ => Usage.Default,
    };

    public static uint BufferBindFlags(BufferUsage usage)
    {
        uint flags = 0;
        if ((usage & BufferUsage.Vertex) != 0)
            flags |= (uint)BindFlag.VertexBuffer;
        if ((usage & BufferUsage.Index) != 0)
            flags |= (uint)BindFlag.IndexBuffer;
        if ((usage & BufferUsage.Uniform) != 0)
            flags |= (uint)BindFlag.ConstantBuffer;
        if ((usage & BufferUsage.Storage) != 0)
            flags |= (uint)BindFlag.ShaderResource | (uint)BindFlag.UnorderedAccess;
        return flags;
    }

    public static uint BufferMiscFlags(BufferUsage usage, uint elementStride)
    {
        uint flags = 0;
        if ((usage & BufferUsage.Storage) != 0)
            flags |= elementStride > 0 ? (uint)ResourceMiscFlag.BufferStructured : (uint)ResourceMiscFlag.BufferAllowRawViews;
        if ((usage & BufferUsage.Indirect) != 0)
            flags |= (uint)ResourceMiscFlag.DrawindirectArgs;
        return flags;
    }

    public static uint CpuAccessFlags(MemoryUsage memory) => memory switch
    {
        MemoryUsage.CpuToGpu or MemoryUsage.CpuOnly => (uint)CpuAccessFlag.Write,
        MemoryUsage.GpuToCpu => (uint)CpuAccessFlag.Read,
        _ => 0u,
    };

    public static uint TextureBindFlags(TextureUsage usage, bool depth)
    {
        uint flags = 0;
        if ((usage & TextureUsage.Sampled) != 0)
            flags |= (uint)BindFlag.ShaderResource;
        if ((usage & TextureUsage.Storage) != 0)
            flags |= (uint)BindFlag.UnorderedAccess;
        if ((usage & TextureUsage.ColorAttachment) != 0)
            flags |= (uint)BindFlag.RenderTarget;
        if ((usage & TextureUsage.DepthAttachment) != 0)
            flags |= (uint)BindFlag.DepthStencil;
        if (depth)
            flags |= (uint)BindFlag.ShaderResource;
        return flags;
    }

    public static D3D11PrimitiveTopology Topology(PrimitiveTopology topology) => topology switch
    {
        PrimitiveTopology.TriangleStrip => D3D11PrimitiveTopology.D3DPrimitiveTopologyTrianglestrip,
        PrimitiveTopology.LineList => D3D11PrimitiveTopology.D3DPrimitiveTopologyLinelist,
        PrimitiveTopology.PointList => D3D11PrimitiveTopology.D3DPrimitiveTopologyPointlist,
        _ => D3D11PrimitiveTopology.D3DPrimitiveTopologyTrianglelist,
    };

    public static Format VertexFormat(VertexFormat format) => format switch
    {
        RHI.VertexFormat.Float1 => Silk.NET.DXGI.Format.FormatR32Float,
        RHI.VertexFormat.Float2 => Silk.NET.DXGI.Format.FormatR32G32Float,
        RHI.VertexFormat.Float3 => Silk.NET.DXGI.Format.FormatR32G32B32Float,
        RHI.VertexFormat.Float4 => Silk.NET.DXGI.Format.FormatR32G32B32A32Float,
        RHI.VertexFormat.UByte4Norm => Silk.NET.DXGI.Format.FormatR8G8B8A8Unorm,
        RHI.VertexFormat.UShort4Norm => Silk.NET.DXGI.Format.FormatR16G16B16A16Unorm,
        _ => throw new D3D11Exception($"Unsupported vertex format {format}."),
    };

    public static ComparisonFunc Comparison(CompareOp op) => op switch
    {
        CompareOp.Never => ComparisonFunc.Never,
        CompareOp.Less => ComparisonFunc.Less,
        CompareOp.Equal => ComparisonFunc.Equal,
        CompareOp.LessOrEqual => ComparisonFunc.LessEqual,
        CompareOp.Greater => ComparisonFunc.Greater,
        CompareOp.NotEqual => ComparisonFunc.NotEqual,
        CompareOp.GreaterOrEqual => ComparisonFunc.GreaterEqual,
        _ => ComparisonFunc.Always,
    };

    public static Silk.NET.Direct3D11.StencilOp Stencil(RHI.StencilOp op) => op switch
    {
        RHI.StencilOp.Zero => Silk.NET.Direct3D11.StencilOp.Zero,
        RHI.StencilOp.Replace => Silk.NET.Direct3D11.StencilOp.Replace,
        RHI.StencilOp.IncrementSaturate => Silk.NET.Direct3D11.StencilOp.IncrSat,
        RHI.StencilOp.DecrementSaturate => Silk.NET.Direct3D11.StencilOp.DecrSat,
        _ => Silk.NET.Direct3D11.StencilOp.Keep,
    };

    public static FillMode Fill(PolygonMode mode) => mode switch
    {
        PolygonMode.Line => FillMode.Wireframe,
        PolygonMode.Point => FillMode.Wireframe,
        _ => FillMode.Solid,
    };

    public static Silk.NET.Direct3D11.CullMode Cull(RHI.CullMode mode) => mode switch
    {
        RHI.CullMode.None => Silk.NET.Direct3D11.CullMode.None,
        RHI.CullMode.Front => Silk.NET.Direct3D11.CullMode.Front,
        _ => Silk.NET.Direct3D11.CullMode.Back,
    };

    public static Filter SamplerFilter(FilterMode mag, FilterMode min, bool compare, uint anisotropy)
    {
        if (anisotropy > 1)
            return compare ? Filter.ComparisonAnisotropic : Filter.Anisotropic;
        bool magLinear = mag == FilterMode.Linear;
        bool minLinear = min == FilterMode.Linear;
        if (compare)
            return magLinear && minLinear ? Filter.ComparisonMinMagMipLinear
                : minLinear ? Filter.ComparisonMinLinearMagMipPoint
                : magLinear ? Filter.ComparisonMinMagLinearMipPoint
                : Filter.ComparisonMinMagMipPoint;
        return magLinear && minLinear ? Filter.MinMagMipLinear
            : minLinear ? Filter.MinLinearMagMipPoint
            : magLinear ? Filter.MinMagLinearMipPoint
            : Filter.MinMagMipPoint;
    }

    public static TextureAddressMode Address(AddressMode mode) => mode switch
    {
        AddressMode.MirroredRepeat => TextureAddressMode.Mirror,
        AddressMode.Clamp => TextureAddressMode.Clamp,
        _ => TextureAddressMode.Wrap,
    };

    public static Blend SourceBlend(BlendMode mode) => mode switch
    {
        BlendMode.Alpha => Blend.SrcAlpha,
        BlendMode.Premultiplied => Blend.One,
        BlendMode.Additive => Blend.One,
        BlendMode.Overwrite => Blend.One,
        BlendMode.Multiply => Blend.DestColor,
        BlendMode.Screen => Blend.InvDestColor,
        _ => Blend.One,
    };

    public static Blend DestinationBlend(BlendMode mode) => mode switch
    {
        BlendMode.Alpha or BlendMode.Premultiplied => Blend.InvSrcAlpha,
        BlendMode.Additive => Blend.One,
        BlendMode.Multiply => Blend.Zero,
        BlendMode.Screen => Blend.One,
        _ => Blend.Zero,
    };

    public static Blend SourceBlendAlpha(BlendMode mode) => mode switch
    {
        BlendMode.Alpha => Blend.SrcAlpha,
        BlendMode.Premultiplied or BlendMode.Additive or BlendMode.Overwrite => Blend.One,
        _ => Blend.One,
    };

    public static Blend DestinationBlendAlpha(BlendMode mode) => mode switch
    {
        BlendMode.Alpha or BlendMode.Premultiplied => Blend.InvSrcAlpha,
        BlendMode.Additive => Blend.One,
        _ => Blend.Zero,
    };

    public static string VendorName(uint vendorId) => vendorId switch
    {
        0x10DE => "NVIDIA",
        0x1002 or 0x1022 => "AMD",
        0x8086 => "Intel",
        0x5143 => "Qualcomm",
        0x13B5 => "ARM",
        _ => "Unknown",
    };
}
