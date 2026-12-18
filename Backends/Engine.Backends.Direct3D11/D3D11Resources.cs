using System.Runtime.InteropServices;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D11;

internal sealed unsafe class D3D11Buffer : IBuffer
{
    private readonly D3D11Device _owner;
    private readonly ComPtr<ID3D11Buffer> _buffer;
    private ComPtr<ID3D11ShaderResourceView> _shaderResource;
    private ComPtr<ID3D11UnorderedAccessView> _unorderedAccess;
    private IntPtr _mapped;
    private readonly byte[]? _uploadData;
    internal readonly byte[]? UniformData;
    private GCHandle _uploadPin;
    private bool _disposed;

    public D3D11Buffer(D3D11Device owner, ComPtr<ID3D11Buffer> buffer, in BufferDescription description, ulong size)
    {
        _owner = owner;
        _buffer = buffer;
        Description = description;
        Size = size;
        if (description.Usage.HasFlag(BufferUsage.Uniform) && description.Memory == MemoryUsage.GpuOnly)
            UniformData = new byte[checked((int)size)];
        if (description.Memory == MemoryUsage.CpuToGpu && description.Usage == BufferUsage.TransferSource)
            _uploadData = new byte[checked((int)size)];
    }

    public bool IsCpuUploadOnly => _uploadData is not null;

    public ReadOnlySpan<byte> UploadData => _uploadData ?? throw new NotSupportedException(
        "Direct3D 11 buffer-to-texture copies require a CPU-to-GPU transfer source buffer.");

    public void WriteUploadData(ReadOnlySpan<byte> data, ulong offset)
    {
        if (_uploadData is not null)
            data.CopyTo(_uploadData.AsSpan(checked((int)offset)));
    }

    public BufferDescription Description { get; }

    public uint ElementStride => Description.ElementStride;

    public D3D11Device Owner => _owner;

    public ID3D11Buffer* Handle => _buffer.Handle;

    public bool IsDisposed => _disposed;

    public ID3D11Resource* Resource => (ID3D11Resource*)_buffer.Handle;

    public ulong Size { get; }

    public BufferUsage Usage => Description.Usage;

    public MemoryUsage Memory => Description.Memory;

    public uint ElementSize => Math.Max(1u, ElementStride == 0 ? 4u : ElementStride);

    public ID3D11ShaderResourceView* ShaderResourceView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shaderResource.Handle is not null)
                return _shaderResource.Handle;
            if ((Usage & BufferUsage.Storage) == 0)
                throw new D3D11Exception($"Buffer of size {Size} was not created for storage access.");
            ShaderResourceViewDesc description = new()
            {
                Format = ElementStride == 0 ? Silk.NET.DXGI.Format.FormatR32Typeless : Silk.NET.DXGI.Format.FormatUnknown,
                ViewDimension = ElementStride == 0 ? D3DSrvDimension.D3D11SrvDimensionBufferex : D3DSrvDimension.D3D11SrvDimensionBuffer,
                Anonymous = new ShaderResourceViewDescUnion
                {
                    BufferEx = new BufferexSrv
                    {
                        FirstElement = 0,
                        NumElements = checked((uint)(Size / ElementSize)),
                        Flags = ElementStride == 0 ? 1u : 0u,
                    },
                },
            };
            ID3D11ShaderResourceView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateShaderResourceView(Resource, &description, &pointer), "CreateShaderResourceView (buffer)");
            _shaderResource.Handle = pointer;
            return _shaderResource.Handle;
        }
    }

    public ID3D11UnorderedAccessView* UnorderedAccessView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_unorderedAccess.Handle is not null)
                return _unorderedAccess.Handle;
            if ((Usage & BufferUsage.Storage) == 0)
                throw new D3D11Exception($"Buffer of size {Size} was not created for storage access.");
            UnorderedAccessViewDesc description = new()
            {
                Format = ElementStride == 0 ? Silk.NET.DXGI.Format.FormatR32Typeless : Silk.NET.DXGI.Format.FormatUnknown,
                ViewDimension = UavDimension.Buffer,
                Anonymous = new UnorderedAccessViewDescUnion
                {
                    Buffer = new BufferUav
                    {
                        FirstElement = 0,
                        NumElements = checked((uint)(Size / ElementSize)),
                        Flags = (uint)(ElementStride == 0 ? BufferUavFlag.Raw : BufferUavFlag.None),
                    },
                },
            };
            ID3D11UnorderedAccessView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateUnorderedAccessView(Resource, &description, &pointer), "CreateUnorderedAccessView (buffer)");
            _unorderedAccess.Handle = pointer;
            return _unorderedAccess.Handle;
        }
    }

    public IntPtr Map()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_mapped != IntPtr.Zero)
            return _mapped;
        if (_uploadData is not null)
        {
            _uploadPin = GCHandle.Alloc(_uploadData, GCHandleType.Pinned);
            return _mapped = _uploadPin.AddrOfPinnedObject();
        }
        if (Memory != MemoryUsage.GpuToCpu)
            return IntPtr.Zero;
        MappedSubresource mapped = default;
        D3D11Map.Throw(_owner.ContextPointer->Map(Resource, 0, Silk.NET.Direct3D11.Map.Read, 0, &mapped), "Map readback buffer");
        return _mapped = (IntPtr)mapped.PData;
    }

    public void Unmap()
    {
        if (_disposed || _mapped == IntPtr.Zero)
            return;
        _mapped = IntPtr.Zero;
        if (_uploadPin.IsAllocated)
            _uploadPin.Free();
        else
            _owner.ContextPointer->Unmap(Resource, 0);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        if (_uploadPin.IsAllocated)
            _uploadPin.Free();
        else if (_mapped != IntPtr.Zero)
            _owner.ContextPointer->Unmap(Resource, 0);
        _disposed = true;
        _unorderedAccess.Dispose();
        _shaderResource.Dispose();
        _buffer.Dispose();
    }
}

internal sealed unsafe class D3D11Texture : ITexture
{
    private readonly D3D11Device _owner;
    private readonly ComPtr<ID3D11Resource> _texture;
    private ComPtr<ID3D11ShaderResourceView> _shaderResource;
    private ComPtr<ID3D11UnorderedAccessView> _unorderedAccess;
    private ComPtr<ID3D11RenderTargetView> _renderTarget;
    private ComPtr<ID3D11DepthStencilView> _depthStencil;
    private ComPtr<ID3D11DepthStencilView> _readOnlyDepthStencil;
    private bool _disposed;

    public D3D11Texture(D3D11Device owner, ComPtr<ID3D11Resource> texture, in TextureDescription description, uint arrayLayers)
    {
        _owner = owner;
        _texture = texture;
        Description = description;
        ArrayLayers = arrayLayers;
    }

    public TextureDescription Description { get; }

    public ID3D11Resource* Resource => _texture.Handle;

    public bool IsDisposed => _disposed;

    public TextureFormat Format => Description.Format;

    public uint Width => (uint)Math.Max(1, Description.Extent.Width);

    public uint Height => (uint)Math.Max(1, Description.Extent.Height);

    public uint Depth => Math.Max(1u, Description.Depth);

    public uint MipLevels => Math.Max(1u, Description.MipLevels);

    public uint ArrayLayers { get; }

    public TextureDimension Dimension => Description.Dimension;

    public uint SampleCount => Description.SampleCount;

    public bool IsMultisampled => SampleCount > 1;

    public bool SupportShaderResource => (Description.Usage & TextureUsage.Sampled) != 0 || D3D11Map.IsDepth(Format);

    public bool SupportUnorderedAccess => (Description.Usage & TextureUsage.Storage) != 0;

    public uint SubresourceIndex(uint mipLevel, uint arrayLayer) => mipLevel + arrayLayer * MipLevels;

    public ID3D11ShaderResourceView* ShaderResourceView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shaderResource.Handle is not null)
                return _shaderResource.Handle;
            if (!SupportShaderResource)
                throw new D3D11Exception($"Texture {Format} {Width}x{Height} was not created for sampling.");
            ShaderResourceViewDesc description = new()
            {
                Format = D3D11Map.ShaderResourceFormat(Format),
                ViewDimension = ViewDimension,
                Anonymous = new ShaderResourceViewDescUnion
                {
                    Texture2D = new Tex2DSrv { MostDetailedMip = 0, MipLevels = MipLevels },
                    Texture2DArray = new Tex2DArraySrv { MostDetailedMip = 0, MipLevels = MipLevels, FirstArraySlice = 0, ArraySize = ArrayLayers },
                    Texture3D = new Tex3DSrv { MostDetailedMip = 0, MipLevels = MipLevels },
                },
            };
            ID3D11ShaderResourceView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateShaderResourceView(Resource, &description, &pointer), $"CreateShaderResourceView ({Format} {Width}x{Height}, {Dimension}, {SampleCount} samples)");
            _shaderResource.Handle = pointer;
            return _shaderResource.Handle;
        }
    }

    public ID3D11UnorderedAccessView* UnorderedAccessView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_unorderedAccess.Handle is not null)
                return _unorderedAccess.Handle;
            if (!SupportUnorderedAccess)
                throw new D3D11Exception($"Texture {Format} {Width}x{Height} was not created for storage access.");
            UnorderedAccessViewDesc description = new()
            {
                Format = D3D11Map.Format(Format),
                ViewDimension = ArrayLayers > 1 && Dimension is TextureDimension.Texture2DArray or TextureDimension.Cube
                    ? UavDimension.Texture2Darray : UavDimension.Texture2D,
                Anonymous = new UnorderedAccessViewDescUnion
                {
                    Texture2D = new Tex2DUav { MipSlice = 0 },
                    Texture2DArray = new Tex2DArrayUav { MipSlice = 0, FirstArraySlice = 0, ArraySize = ArrayLayers },
                },
            };
            ID3D11UnorderedAccessView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateUnorderedAccessView(Resource, &description, &pointer), "CreateUnorderedAccessView (texture)");
            _unorderedAccess.Handle = pointer;
            return _unorderedAccess.Handle;
        }
    }

    public ID3D11RenderTargetView* RenderTargetView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_renderTarget.Handle is not null)
                return _renderTarget.Handle;
            RenderTargetViewDesc description = new()
            {
                Format = D3D11Map.Format(Format),
                ViewDimension = IsMultisampled ? RtvDimension.Texture2Dms : RtvDimension.Texture2D,
                Anonymous = new RenderTargetViewDescUnion
                {
                    Texture2D = new Tex2DRtv { MipSlice = 0 },
                    Texture2DMS = new Tex2DmsRtv(),
                },
            };
            ID3D11RenderTargetView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateRenderTargetView(Resource, &description, &pointer), "CreateRenderTargetView");
            _renderTarget.Handle = pointer;
            return _renderTarget.Handle;
        }
    }

    public ID3D11DepthStencilView* DepthStencilView => GetDepthStencilView(ref _depthStencil, false);

    public ID3D11DepthStencilView* ReadOnlyDepthStencilView => GetDepthStencilView(ref _readOnlyDepthStencil, true);

    private ID3D11DepthStencilView* GetDepthStencilView(ref ComPtr<ID3D11DepthStencilView> view, bool readOnly)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (view.Handle is not null)
            return view.Handle;
        bool hasStencil = Format is TextureFormat.D24UnormS8Uint or TextureFormat.D32FloatS8Uint;
        DepthStencilViewDesc description = new()
        {
            Format = D3D11Map.Format(Format),
            ViewDimension = IsMultisampled ? DsvDimension.Texture2Dms : DsvDimension.Texture2D,
            Flags = readOnly ? (hasStencil ? 3u : 1u) : 0u,
        };
        ID3D11DepthStencilView* pointer = null;
        D3D11Map.Throw(_owner.DevicePointer->CreateDepthStencilView(Resource, &description, &pointer), "CreateDepthStencilView");
        return view.Handle = pointer;
    }

    private D3DSrvDimension ViewDimension => Dimension switch
    {
        TextureDimension.Texture3D => D3DSrvDimension.D3D11SrvDimensionTexture3D,
        TextureDimension.Cube => D3DSrvDimension.D3D11SrvDimensionTexturecube,
        TextureDimension.Texture2DArray => D3DSrvDimension.D3D11SrvDimensionTexture2Darray,
        _ => IsMultisampled ? D3DSrvDimension.D3D11SrvDimensionTexture2Dms : D3DSrvDimension.D3D11SrvDimensionTexture2D,
    };

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        TextureSampling.Release(this);
        TextureMemoryBudget.Release(this);
        _depthStencil.Dispose();
        _readOnlyDepthStencil.Dispose();
        _renderTarget.Dispose();
        _unorderedAccess.Dispose();
        _shaderResource.Dispose();
        _texture.Dispose();
    }
}

internal sealed unsafe class D3D11TextureView : ITextureView
{
    private readonly D3D11Device _owner;
    private ComPtr<ID3D11ShaderResourceView> _shaderResource;
    private ComPtr<ID3D11UnorderedAccessView> _unorderedAccess;
    private bool _disposed;

    public D3D11TextureView(D3D11Device owner, ITexture texture, in TextureViewDescription description)
    {
        _owner = owner;
        Texture = texture;
        Type = description.Type;
        BaseMipLevel = description.BaseMipLevel;
        uint mipLevelCount = description.MipLevelCount;
        MipLevelCount = mipLevelCount == 0 ? Math.Max(1u, texture.MipLevels - description.BaseMipLevel) : mipLevelCount;
        BaseArrayLayer = description.BaseArrayLayer;
        uint layerCount = description.ArrayLayerCount;
        ArrayLayerCount = layerCount == 0 ? Math.Max(1u, texture.ArrayLayers - description.BaseArrayLayer) : layerCount;
    }

    public ITexture Texture { get; }

    public bool IsDisposed => _disposed || Texture is D3D11Texture { IsDisposed: true };

    public TextureViewType Type { get; }

    public uint BaseMipLevel { get; }

    public uint MipLevelCount { get; }

    public uint BaseArrayLayer { get; }

    public uint ArrayLayerCount { get; }

    public ID3D11ShaderResourceView* ShaderResourceView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shaderResource.Handle is not null)
                return _shaderResource.Handle;
            D3D11Texture texture = (D3D11Texture)Texture;
            ShaderResourceViewDesc description = new()
            {
                Format = D3D11Map.ShaderResourceFormat(texture.Format),
                ViewDimension = Type switch
                {
                    TextureViewType.Cube => D3DSrvDimension.D3D11SrvDimensionTexturecube,
                    TextureViewType.Texture2DArray => D3DSrvDimension.D3D11SrvDimensionTexture2Darray,
                    _ => D3DSrvDimension.D3D11SrvDimensionTexture2D,
                },
                Anonymous = new ShaderResourceViewDescUnion
                {
                    Texture2D = new Tex2DSrv { MostDetailedMip = BaseMipLevel, MipLevels = MipLevelCount },
                    Texture2DArray = new Tex2DArraySrv
                    {
                        MostDetailedMip = BaseMipLevel,
                        MipLevels = MipLevelCount,
                        FirstArraySlice = BaseArrayLayer,
                        ArraySize = ArrayLayerCount,
                    },
                    TextureCube = new TexcubeSrv { MostDetailedMip = BaseMipLevel, MipLevels = MipLevelCount },
                },
            };
            ID3D11ShaderResourceView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateShaderResourceView(texture.Resource, &description, &pointer), "CreateShaderResourceView (view)");
            _shaderResource.Handle = pointer;
            return _shaderResource.Handle;
        }
    }

    public ID3D11UnorderedAccessView* UnorderedAccessView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_unorderedAccess.Handle is not null)
                return _unorderedAccess.Handle;
            D3D11Texture texture = (D3D11Texture)Texture;
            bool array = Type is TextureViewType.Texture2DArray or TextureViewType.Cube || ArrayLayerCount > 1;
            UnorderedAccessViewDesc description = new()
            {
                Format = D3D11Map.Format(texture.Format),
                ViewDimension = array ? UavDimension.Texture2Darray : UavDimension.Texture2D,
                Anonymous = new UnorderedAccessViewDescUnion
                {
                    Texture2D = new Tex2DUav { MipSlice = BaseMipLevel },
                    Texture2DArray = new Tex2DArrayUav
                    {
                        MipSlice = BaseMipLevel,
                        FirstArraySlice = BaseArrayLayer,
                        ArraySize = ArrayLayerCount,
                    },
                },
            };
            ID3D11UnorderedAccessView* pointer = null;
            D3D11Map.Throw(_owner.DevicePointer->CreateUnorderedAccessView(texture.Resource, &description, &pointer), "CreateUnorderedAccessView (view)");
            _unorderedAccess.Handle = pointer;
            return _unorderedAccess.Handle;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _unorderedAccess.Dispose();
        _shaderResource.Dispose();
    }
}

internal sealed unsafe class D3D11Sampler : ISampler
{
    private readonly ComPtr<ID3D11SamplerState> _sampler;
    private bool _disposed;

    public D3D11Sampler(ComPtr<ID3D11SamplerState> sampler, in SamplerDescription description)
    {
        _sampler = sampler;
        Description = description;
    }

    public SamplerDescription Description { get; }

    public ID3D11SamplerState* Handle => _sampler.Handle;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _sampler.Dispose();
    }
}
