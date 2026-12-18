using Engine.RHI;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal sealed class D3D12Exception : Exception
{
    public D3D12Exception(string message) : base(message)
    {
    }

    public D3D12Exception(string message, int hresult) : base(message)
    {
        HResult = hresult;
    }
}

internal static unsafe class D3D12Map
{
    public static void Throw(int result, string operation)
    {
        if (result < 0)
        {
            D3D12Debug.Dump();
            throw new D3D12Exception($"{operation} failed with HRESULT 0x{result:X8}.", result);
        }
    }

    public static int Check(int result, string operation)
    {
        Throw(result, operation);
        return result;
    }

    public static Silk.NET.DXGI.Format Format(TextureFormat format) => format switch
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
        _ => throw new NotSupportedException($"Unsupported texture format {format}."),
    };

    public static Silk.NET.DXGI.Format ResourceFormat(TextureFormat format) => format switch
    {
        TextureFormat.D32Float => Silk.NET.DXGI.Format.FormatR32Typeless,
        TextureFormat.D24UnormS8Uint => Silk.NET.DXGI.Format.FormatR24G8Typeless,
        TextureFormat.D16Unorm => Silk.NET.DXGI.Format.FormatR16Typeless,
        TextureFormat.D32FloatS8Uint => Silk.NET.DXGI.Format.FormatR32G8X24Typeless,
        _ => Format(format),
    };

    public static Silk.NET.DXGI.Format ShaderResourceFormat(TextureFormat format) => format switch
    {
        TextureFormat.D32Float => Silk.NET.DXGI.Format.FormatR32Float,
        TextureFormat.D24UnormS8Uint => Silk.NET.DXGI.Format.FormatR24UnormX8Typeless,
        TextureFormat.D16Unorm => Silk.NET.DXGI.Format.FormatR16Unorm,
        TextureFormat.D32FloatS8Uint => Silk.NET.DXGI.Format.FormatR32FloatX8X24Typeless,
        _ => Format(format),
    };

    public static bool IsDepthFormat(TextureFormat format) => format is TextureFormat.D16Unorm or TextureFormat.D32Float
        or TextureFormat.D24UnormS8Uint or TextureFormat.D32FloatS8Uint;

    public static bool HasStencil(TextureFormat format) => format is TextureFormat.D24UnormS8Uint or TextureFormat.D32FloatS8Uint;

    public static uint BytesPerPixel(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => 1,
        TextureFormat.R8G8B8A8UNorm or TextureFormat.R8G8B8A8Srgb => 4,
        TextureFormat.B8G8R8A8UNorm or TextureFormat.B8G8R8A8Srgb => 4,
        TextureFormat.R16G16B16A16Float => 8,
        TextureFormat.R32G32B32A32Float => 16,
        TextureFormat.R11G11B10Float or TextureFormat.R16G16Float or TextureFormat.R32Float => 4,
        TextureFormat.D16Unorm => 2,
        TextureFormat.D32Float => 4,
        TextureFormat.D24UnormS8Uint => 4,
        TextureFormat.D32FloatS8Uint => 8,
        _ => 4,
    };

    public static ResourceStates LayoutStates(ImageLayout layout, bool depth) => layout switch
    {
        ImageLayout.ColorAttachmentOptimal => ResourceStates.RenderTarget,
        ImageLayout.DepthAttachmentOptimal or ImageLayout.DepthStencilAttachmentOptimal => ResourceStates.DepthWrite,
        ImageLayout.DepthStencilReadOnlyOptimal or ImageLayout.DepthReadOnly => ResourceStates.DepthRead,
        ImageLayout.ShaderReadOnlyOptimal => ResourceStates.PixelShaderResource | ResourceStates.NonPixelShaderResource,
        ImageLayout.TransferSrcOptimal => ResourceStates.CopySource,
        ImageLayout.TransferDstOptimal => ResourceStates.CopyDest,
        ImageLayout.PresentSrcKhr => ResourceStates.Present,
        ImageLayout.General => ResourceStates.UnorderedAccess,
        _ => depth ? ResourceStates.DepthWrite : ResourceStates.Common,
    };

    public static ResourceStates BufferStates(BufferUsage usage)
    {
        if ((usage & BufferUsage.Storage) != 0)
            return ResourceStates.UnorderedAccess;
        if (usage == BufferUsage.None || usage == BufferUsage.TransferDestination)
            return ResourceStates.Common;
        if (usage == BufferUsage.TransferSource)
            return ResourceStates.CopySource;
        ResourceStates states = ResourceStates.Common;
        if ((usage & (BufferUsage.Vertex | BufferUsage.Uniform)) != 0)
            states |= ResourceStates.VertexAndConstantBuffer;
        if ((usage & (BufferUsage.Index | BufferUsage.Indirect)) != 0)
            states |= ResourceStates.IndexBuffer;
        return states;
    }

    public static Silk.NET.Core.Native.D3DPrimitiveTopology Topology(PrimitiveTopology topology) => topology switch
    {
        PrimitiveTopology.TriangleStrip => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyTrianglestrip,
        PrimitiveTopology.LineList => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyLinelist,
        PrimitiveTopology.PointList => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyPointlist,
        _ => Silk.NET.Core.Native.D3DPrimitiveTopology.D3DPrimitiveTopologyTrianglelist,
    };

    public static PrimitiveTopologyType TopologyType(PrimitiveTopology topology) => topology switch
    {
        PrimitiveTopology.TriangleStrip => PrimitiveTopologyType.Triangle,
        PrimitiveTopology.LineList => PrimitiveTopologyType.Line,
        PrimitiveTopology.PointList => PrimitiveTopologyType.Point,
        _ => PrimitiveTopologyType.Triangle,
    };

    public static Silk.NET.DXGI.Format VertexFormat(VertexFormat format) => format switch
    {
        RHI.VertexFormat.Float1 => Silk.NET.DXGI.Format.FormatR32Float,
        RHI.VertexFormat.Float2 => Silk.NET.DXGI.Format.FormatR32G32Float,
        RHI.VertexFormat.Float3 => Silk.NET.DXGI.Format.FormatR32G32B32Float,
        RHI.VertexFormat.Float4 => Silk.NET.DXGI.Format.FormatR32G32B32A32Float,
        RHI.VertexFormat.UByte4Norm => Silk.NET.DXGI.Format.FormatR8G8B8A8Unorm,
        RHI.VertexFormat.UShort4Norm => Silk.NET.DXGI.Format.FormatR16G16B16A16Unorm,
        _ => throw new NotSupportedException($"Unsupported vertex format {format}."),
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

    public static Silk.NET.Direct3D12.StencilOp Stencil(RHI.StencilOp op) => op switch
    {
        RHI.StencilOp.Keep => Silk.NET.Direct3D12.StencilOp.Keep,
        RHI.StencilOp.Zero => Silk.NET.Direct3D12.StencilOp.Zero,
        RHI.StencilOp.Replace => Silk.NET.Direct3D12.StencilOp.Replace,
        RHI.StencilOp.IncrementSaturate => Silk.NET.Direct3D12.StencilOp.IncrSat,
        _ => Silk.NET.Direct3D12.StencilOp.DecrSat,
    };

    public static Filter Filter(RHI.FilterMode min, RHI.FilterMode mag, bool compare, uint anisotropy = 1) => (min, mag, compare, anisotropy > 1) switch
    {
        (_, _, true, true) => Silk.NET.Direct3D12.Filter.ComparisonAnisotropic,
        (_, _, false, true) => Silk.NET.Direct3D12.Filter.Anisotropic,
        (RHI.FilterMode.Nearest, RHI.FilterMode.Nearest, true, false) => Silk.NET.Direct3D12.Filter.ComparisonMinMagMipPoint,
        (RHI.FilterMode.Nearest, RHI.FilterMode.Nearest, false, false) => Silk.NET.Direct3D12.Filter.MinMagMipPoint,
        (_, _, true, false) => Silk.NET.Direct3D12.Filter.ComparisonMinMagMipLinear,
        _ => Silk.NET.Direct3D12.Filter.MinMagMipLinear,
    };

    public static TextureAddressMode Address(RHI.AddressMode mode) => mode switch
    {
        RHI.AddressMode.Clamp => TextureAddressMode.Clamp,
        RHI.AddressMode.MirroredRepeat => TextureAddressMode.Mirror,
        _ => TextureAddressMode.Wrap,
    };

    public static Silk.NET.DXGI.SampleDesc SampleDesc(uint count) => new() { Count = Math.Max(1u, count), Quality = 0 };

    public static ResourceDesc BufferDesc(ulong size) => new()
    {
        Dimension = ResourceDimension.Buffer,
        Alignment = 0,
        Width = Math.Max(1, size),
        Height = 1,
        DepthOrArraySize = 1,
        MipLevels = 1,
        Format = Silk.NET.DXGI.Format.FormatUnknown,
        SampleDesc = SampleDesc(1),
        Layout = TextureLayout.LayoutRowMajor,
        Flags = ResourceFlags.None,
    };

    public static ResourceDesc TextureDesc(in TextureDescription description)
    {
        bool cube = description.Dimension == TextureDimension.Cube;
        ResourceDimension dimension = description.Dimension switch
        {
            TextureDimension.Texture3D => ResourceDimension.Texture3D,
            _ => ResourceDimension.Texture2D,
        };
        ushort arraySize = description.Dimension switch
        {
            TextureDimension.Texture2DArray => (ushort)Math.Max(1u, description.ArrayLayers),
            TextureDimension.Cube => (ushort)(6 * Math.Max(1u, description.ArrayLayers)),
            _ => (ushort)1,
        };
        bool depth = IsDepthFormat(description.Format);
        Silk.NET.DXGI.Format format = ResourceFormat(description.Format);
        ResourceFlags flags = ResourceFlags.None;
        if (depth)
            flags |= ResourceFlags.AllowDepthStencil;
        if ((description.Usage & TextureUsage.ColorAttachment) != 0)
            flags |= ResourceFlags.AllowRenderTarget;
        if ((description.Usage & TextureUsage.Storage) != 0)
            flags |= ResourceFlags.AllowUnorderedAccess;
        return new ResourceDesc
        {
            Dimension = dimension,
            Alignment = 0,
            Width = (ulong)Math.Max(1, description.Extent.Width),
            Height = (uint)Math.Max(1, description.Extent.Height),
            DepthOrArraySize = description.Dimension == TextureDimension.Texture3D ? (ushort)Math.Max(1u, description.Depth) : arraySize,
            MipLevels = (ushort)Math.Max(1u, description.MipLevels),
            Format = format,
            SampleDesc = SampleDesc(description.SampleCount),
            Layout = TextureLayout.LayoutUnknown,
            Flags = flags | (cube ? ResourceFlags.None : ResourceFlags.None),
        };
    }

    public static ResourceBarrier Transition(ID3D12Resource* resource, uint subresource, ResourceStates before, ResourceStates after) => new()
    {
        Type = ResourceBarrierType.Transition,
        Flags = ResourceBarrierFlags.None,
        Anonymous = new ResourceBarrierUnion
        {
            Transition = new ResourceTransitionBarrier
            {
                PResource = resource,
                Subresource = subresource,
                StateBefore = before,
                StateAfter = after,
            },
        },
    };

    public static uint AlignRow(uint width, uint bytesPerPixel) =>
        TextureUploadValidation.AlignRowPitch(width, bytesPerPixel);

    public static string VendorName(uint vendorId) => vendorId switch
    {
        0x10DE => "NVIDIA",
        0x1002 or 0x1022 => "AMD",
        0x8086 => "Intel",
        0x1414 => "Microsoft",
        0x106B => "Apple",
        0x13B5 => "ARM",
        0x5143 => "Qualcomm",
        _ => $"Vendor 0x{vendorId:X4}",
    };
}
