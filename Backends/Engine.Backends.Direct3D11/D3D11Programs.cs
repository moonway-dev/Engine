using Engine.Core;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;

namespace Engine.Backends.Direct3D11;

internal unsafe interface ID3D11BindingSink
{
    void SetConstantBuffer(ShaderStages stages, uint index, ID3D11Buffer* buffer, uint firstConstant, uint constantCount);

    void SetShaderResource(ShaderStages stages, uint index, ID3D11ShaderResourceView* view);

    void SetUnorderedAccess(ShaderStages stages, uint index, ID3D11UnorderedAccessView* view);

    void SetSampler(ShaderStages stages, uint index, ID3D11SamplerState* sampler);
}

internal sealed unsafe class D3D11ShaderProgram : IShaderProgram{
    private readonly D3D11Device _device;
    private ComPtr<ID3D11VertexShader> _vertexShader;
    private ComPtr<ID3D11PixelShader> _pixelShader;
    private ComPtr<ID3D11ComputeShader> _computeShader;
    private bool _disposed;

    public D3D11ShaderProgram(D3D11Device device, in ShaderProgramDescription description)
    {
        _device = device;
        Name = description.Name;
        Reflection = description.Reflection;
        Stages = description.Stages;
        foreach (ShaderStageCode stage in description.Stages)
        {
            byte[] bytecode = stage.Bytecode;
            fixed (byte* pointer = bytecode)
            {
                switch (stage.Stage)
                {
                    case ShaderStage.Vertex:
                        ID3D11VertexShader* vertexPointer = null;
                        D3D11Map.Throw(device.DevicePointer->CreateVertexShader(pointer, (nuint)bytecode.Length, (ID3D11ClassLinkage*)null, &vertexPointer),
                            $"CreateVertexShader '{description.Name}.{stage.EntryPoint}'");
                        _vertexShader.Handle = vertexPointer;
                        break;
                    case ShaderStage.Fragment:
                        ID3D11PixelShader* pixelPointer = null;
                        D3D11Map.Throw(device.DevicePointer->CreatePixelShader(pointer, (nuint)bytecode.Length, (ID3D11ClassLinkage*)null, &pixelPointer),
                            $"CreatePixelShader '{description.Name}.{stage.EntryPoint}'");
                        _pixelShader.Handle = pixelPointer;
                        break;
                    case ShaderStage.Compute:
                        ID3D11ComputeShader* computePointer = null;
                        D3D11Map.Throw(device.DevicePointer->CreateComputeShader(pointer, (nuint)bytecode.Length, (ID3D11ClassLinkage*)null, &computePointer),
                            $"CreateComputeShader '{description.Name}.{stage.EntryPoint}'");
                        _computeShader.Handle = computePointer;
                        break;
                    default:
                        throw new NotSupportedException($"Direct3D 11 backend does not support the {stage.Stage} stage of '{description.Name}'.");
                }
            }
        }
    }

    public string Name { get; }

    public PipelineReflection Reflection { get; }

    public IReadOnlyList<ShaderStageCode> Stages { get; }

    public ID3D11VertexShader* VertexShader => _vertexShader.Handle;

    public ID3D11PixelShader* PixelShader => _pixelShader.Handle;

    public ID3D11ComputeShader* ComputeShader => _computeShader.Handle;

    public ShaderStageCode? FindStage(ShaderStage stage) => Stages.FirstOrDefault(candidate => candidate.Stage == stage);

    internal D3D11Device Device => _device;

    public IDescriptorSet CreateDescriptorSet(uint setIndex) => new D3D11DescriptorSet(this, setIndex, _device.Logger);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _computeShader.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }
}

internal sealed unsafe class D3D11DescriptorSet : IDescriptorSet
{
    private enum WriteKind
    {
        UniformBuffer,
        StorageBuffer,
        Texture,
        TextureArray,
        StorageImage,
        Sampler,
    }

    private readonly record struct Write(uint Binding, WriteKind Kind, object Resource, ISampler? Sampler, ulong Offset, ulong Range);

    private readonly List<Write> _writes = [];
    private readonly HashSet<uint> _skippedDisposed = [];

    private readonly ILogger? _log;

    public D3D11DescriptorSet(D3D11ShaderProgram program, uint setIndex, ILogger? log = null)
    {
        Program = program;
        SetIndex = setIndex;
        _log = log;
    }

    public D3D11ShaderProgram Program { get; }

    IShaderProgram IDescriptorSet.Program => Program;

    public uint SetIndex { get; }

    public void WriteUniformBuffer(uint binding, IBuffer buffer, ulong offset = 0, ulong range = 0) =>
        _writes.Add(new Write(binding, WriteKind.UniformBuffer, buffer, null, offset, range));

    public void WriteStorageBuffer(uint binding, IBuffer buffer, ulong offset = 0, ulong range = 0) =>
        _writes.Add(new Write(binding, WriteKind.StorageBuffer, buffer, null, offset, range));

    public void WriteTexture(uint binding, ITexture texture, ISampler? sampler = null) =>
        _writes.Add(new Write(binding, WriteKind.Texture, texture, sampler, 0, 0));

    public void WriteTexture(uint binding, ITextureView view, ISampler? sampler = null) =>
        _writes.Add(new Write(binding, WriteKind.Texture, view, sampler, 0, 0));

    public void WriteTextureArray(uint binding, IReadOnlyList<ITexture> textures)
    {
        ArgumentNullException.ThrowIfNull(textures);
        DescriptorBinding descriptor = FindBinding(binding);
        if (descriptor.ArrayCount == 0 || textures.Count == 0 || (uint)textures.Count > descriptor.ArrayCount
            || descriptor.Register is not { } register || (ulong)register.Index + (uint)textures.Count > 128)
            throw new D3D11Exception($"Binding {binding} cannot accept {textures.Count} textures.");
        ITexture[] copy = new ITexture[textures.Count];
        for (int i = 0; i < copy.Length; i++)
            copy[i] = textures[i] is D3D11Texture ? textures[i] : throw new D3D11Exception("Texture was created by another backend.");
        _writes.Add(new Write(binding, WriteKind.TextureArray, copy, null, 0, 0));
    }

    public void WriteStorageImage(uint binding, ITexture texture) =>
        _writes.Add(new Write(binding, WriteKind.StorageImage, texture, null, 0, 0));

    public void WriteStorageImage(uint binding, ITextureView view) =>
        _writes.Add(new Write(binding, WriteKind.StorageImage, view, null, 0, 0));

    public void WriteSampler(uint binding, ISampler sampler) =>
        _writes.Add(new Write(binding, WriteKind.Sampler, sampler, sampler, 0, 0));

    public void WriteAccelerationStructure(uint binding, IAccelerationStructure accelerationStructure) =>
        throw new NotSupportedException("Direct3D 11 does not support acceleration-structure descriptors.");

    public void Apply(ID3D11BindingSink sink)
    {
        foreach (Write write in _writes)
        {
            DescriptorBinding binding = FindBinding(write.Binding);
            ShaderRegister register = binding.Register ?? throw new D3D11Exception(
                $"Descriptor set {SetIndex} of '{Program.Name}' has no register for binding {write.Binding}.");
            if (IsReleased(write.Resource) && _skippedDisposed.Add(write.Binding))
                _log?.Warning($"Bindings of descriptor set {SetIndex} ('{Program.Name}') still reference a released resource " +
                              $"for binding {write.Binding} ('{binding.Name}'); the slot was unbound for this frame.");
            switch (write.Kind)
            {
                case WriteKind.UniformBuffer:
                    WriteUniform(sink, binding, register, write);
                    break;
                case WriteKind.StorageBuffer:
                    WriteStorage(sink, binding, register, write);
                    break;
                case WriteKind.Texture:
                    WriteTextureBinding(sink, binding, register, write);
                    break;
                case WriteKind.TextureArray:
                    WriteTextureArrayBinding(sink, binding, register, write);
                    break;
                case WriteKind.StorageImage:
                    WriteStorageImageBinding(sink, binding, register, write);
                    break;
                case WriteKind.Sampler:
                    WriteSamplerBinding(sink, binding, register, write);
                    break;
            }
        }
    }

    private static bool IsReleased(object resource) => resource switch
    {
        D3D11Buffer buffer => buffer.IsDisposed,
        D3D11Texture texture => texture.IsDisposed,
        D3D11TextureView textureView => textureView.IsDisposed,
        _ => false,
    };

    private DescriptorBinding FindBinding(uint binding)
    {
        DescriptorSetLayout? target = Program.Reflection.DescriptorSets.FirstOrDefault(set => set.SetIndex == SetIndex);
        DescriptorBinding? descriptor = target?.Bindings.FirstOrDefault(candidate => candidate.Binding == binding);
        if (descriptor is null)
        {
            string available = Program.Reflection.DescriptorSets.Count == 0
                ? "<no sets>"
                : string.Join(", ", Program.Reflection.DescriptorSets.Select(set => $"set{set.SetIndex}:[{string.Join('|', set.Bindings.Select(b => $"{b.Binding}:{b.Name}:{b.Type}"))}]"));
            throw new D3D11Exception($"Descriptor set {SetIndex} of '{Program.Name}' has no binding {binding} ({available}).");
        }
        return descriptor;
    }

    private static void WriteUniform(ID3D11BindingSink sink, DescriptorBinding binding, ShaderRegister register, in Write write)
    {
        if (write.Resource is not D3D11Buffer buffer)
            throw new D3D11Exception($"Binding {binding.Binding} expects a buffer but received {write.Resource.GetType().Name}.");
        if (buffer.IsDisposed)
        {
            sink.SetConstantBuffer(binding.Stages, register.Index, (ID3D11Buffer*)null, 0, 0);
            return;
        }
        uint byteOffset = checked((uint)write.Offset);
        if (byteOffset % 256 != 0)
            throw new D3D11Exception($"Constant buffer '{binding.Name}' offset {byteOffset} is not 256-byte aligned.");
        ulong available = buffer.Size - Math.Min(buffer.Size, write.Offset);
        ulong bytes = write.Range == 0 ? available : Math.Min(write.Range, available);
        uint constantCount = (uint)Math.Min(4096ul, ((bytes + 255) / 256) * 16);
        sink.SetConstantBuffer(binding.Stages, register.Index, buffer.Handle, byteOffset / 16, constantCount);
    }

    private static void WriteStorage(ID3D11BindingSink sink, DescriptorBinding binding, ShaderRegister register, in Write write)
    {
        if (write.Resource is not D3D11Buffer buffer)
            throw new D3D11Exception($"Binding {binding.Binding} expects a buffer but received {write.Resource.GetType().Name}.");
        if (binding.ElementStride != buffer.ElementStride)
            throw new D3D11Exception(
                $"Structured buffer '{binding.Name}' of binding {binding.Binding} expects element stride {binding.ElementStride} " +
                $"but the buffer was created with stride {buffer.ElementStride}. Direct3D 11 fixes the structure at buffer creation.");
        if (buffer.IsDisposed)
        {
            if (register.Class == ShaderRegisterClass.UnorderedAccess)
                sink.SetUnorderedAccess(binding.Stages, register.Index, (ID3D11UnorderedAccessView*)null);
            else
                sink.SetShaderResource(binding.Stages, register.Index, (ID3D11ShaderResourceView*)null);
            return;
        }
        if (register.Class == ShaderRegisterClass.UnorderedAccess)
            sink.SetUnorderedAccess(binding.Stages, register.Index, buffer.UnorderedAccessView);
        else
            sink.SetShaderResource(binding.Stages, register.Index, buffer.ShaderResourceView);
    }

    private static void WriteTextureBinding(ID3D11BindingSink sink, DescriptorBinding binding, ShaderRegister register, in Write write)
    {
        ID3D11ShaderResourceView* view = write.Resource switch
        {
            D3D11Texture texture when texture.IsDisposed => null,
            D3D11TextureView textureView when textureView.IsDisposed => null,
            D3D11Texture texture => texture.ShaderResourceView,
            D3D11TextureView textureView => textureView.ShaderResourceView,
            _ => throw new D3D11Exception($"Binding {binding.Binding} expects a texture but received {write.Resource.GetType().Name}."),
        };
        sink.SetShaderResource(binding.Stages, register.Index, view);
        if (write.Sampler is null)
            return;
        ShaderRegister? samplerRegister = binding.SamplerRegister;
        if (samplerRegister is null && binding.Type != DescriptorType.CombinedImageSampler)
            return;
        uint samplerIndex = samplerRegister?.Index ?? register.Index;
        sink.SetSampler(binding.Stages, samplerIndex, ((D3D11Sampler)write.Sampler).Handle);
    }

    private static void WriteTextureArrayBinding(ID3D11BindingSink sink, DescriptorBinding binding, ShaderRegister register, in Write write)
    {
        ITexture[] textures = (ITexture[])write.Resource;
        for (int index = 0; index < textures.Length; index++)
        {
            D3D11Texture texture = (D3D11Texture)textures[index];
            sink.SetShaderResource(binding.Stages, checked(register.Index + (uint)index), texture.IsDisposed ? null : texture.ShaderResourceView);
        }
    }

    private static void WriteStorageImageBinding(ID3D11BindingSink sink, DescriptorBinding binding, ShaderRegister register, in Write write)
    {
        ID3D11UnorderedAccessView* view = write.Resource switch
        {
            D3D11Texture texture when texture.IsDisposed => null,
            D3D11TextureView textureView when textureView.IsDisposed => null,
            D3D11Texture texture => texture.UnorderedAccessView,
            D3D11TextureView textureView => textureView.UnorderedAccessView,
            _ => throw new D3D11Exception($"Binding {binding.Binding} expects a texture but received {write.Resource.GetType().Name}."),
        };
        sink.SetUnorderedAccess(binding.Stages, register.Index, view);
    }

    private static void WriteSamplerBinding(ID3D11BindingSink sink, DescriptorBinding binding, ShaderRegister register, in Write write)
    {
        if (write.Sampler is not D3D11Sampler sampler)
            throw new D3D11Exception($"Binding {binding.Binding} expects a sampler.");
        sink.SetSampler(binding.Stages, register.Index, sampler.Handle);
    }

    public void Dispose()
    {
    }
}

internal sealed unsafe class D3D11GraphicsPipeline : IGraphicsPipeline
{
    private ComPtr<ID3D11InputLayout> _inputLayout;
    private ComPtr<ID3D11RasterizerState> _rasterizer;
    private ComPtr<ID3D11DepthStencilState> _depthStencil;
    private ComPtr<ID3D11BlendState> _blend;
    private bool _disposed;

    public D3D11GraphicsPipeline(D3D11ShaderProgram program, ComPtr<ID3D11InputLayout> inputLayout,
        ComPtr<ID3D11RasterizerState> rasterizer, ComPtr<ID3D11DepthStencilState> depthStencil, ComPtr<ID3D11BlendState> blend,
        PrimitiveTopology topology, uint vertexStride, bool depthWrite)
    {
        Program = program;
        _inputLayout = inputLayout;
        _rasterizer = rasterizer;
        _depthStencil = depthStencil;
        _blend = blend;
        Topology = D3D11Map.Topology(topology);
        VertexStride = vertexStride;
        DepthWrite = depthWrite;
    }

    public D3D11ShaderProgram Program { get; }

    IShaderProgram IGraphicsPipeline.ShaderProgram => Program;

    public Silk.NET.Core.Native.D3DPrimitiveTopology Topology { get; }

    public uint VertexStride { get; }

    public bool DepthWrite { get; }

    public ID3D11InputLayout* InputLayout => _inputLayout.Handle;

    public ID3D11RasterizerState* Rasterizer => _rasterizer.Handle;

    public ID3D11DepthStencilState* DepthStencil => _depthStencil.Handle;

    public ID3D11BlendState* Blend => _blend.Handle;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _blend.Dispose();
        _depthStencil.Dispose();
        _rasterizer.Dispose();
        _inputLayout.Dispose();
    }
}

internal sealed class D3D11ComputePipeline : IComputePipeline
{

    public D3D11ComputePipeline(D3D11ShaderProgram program) => Program = program;

    public D3D11ShaderProgram Program { get; }

    IShaderProgram IComputePipeline.ShaderProgram => Program;

    public void Dispose() { }
}
