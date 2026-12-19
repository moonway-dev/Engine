using System.Runtime.InteropServices;
using Engine.Core;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;

namespace Engine.Backends.Direct3D12;

internal sealed class D3D12MemoryAllocator : IMemoryAllocator
{
    private ulong _used;
    private ulong _allocated;

    public ulong UsedMemory => _used;

    public ulong AllocatedMemory => _allocated;

    public void Track(ulong size)
    {
        _used += size;
        _allocated += size;
    }

    public void Release(ulong size) => _used -= Math.Min(_used, size);

    public void Dispose()
    {
    }
}

internal sealed unsafe class D3D12Buffer : IBuffer
{
    private readonly D3D12MemoryAllocator _allocator;
    private readonly ulong _allocation;
    private bool _disposed;
    private readonly D3D12Device? _owner;

    public D3D12Buffer(ComPtr<ID3D12Resource> resource, BufferUsage usage, MemoryUsage memory, ulong size, D3D12MemoryAllocator allocator, D3D12Device? owner = null)
    {
        Resource = resource;
        _owner = owner;
        Usage = usage;
        Memory = memory;
        Size = size;
        _allocator = allocator;
        _allocation = size;
        allocator.Track(size);
    }

    public ComPtr<ID3D12Resource> Resource { get; }

    public ulong Size { get; }

    public BufferUsage Usage { get; }

    public MemoryUsage Memory { get; }

    public ResourceStates State { get; set; } = ResourceStates.Common;

    public ResourceStates InitialState { get; init; } = ResourceStates.Common;

    public ulong DeviceAddress => D3D12ResourceNative.GetGpuVirtualAddress(Resource);

    public IntPtr Map()
    {
        void* pointer = null;
        D3D12Map.Throw(D3D12ResourceNative.Map(Resource, 0, &pointer), "Map");
        return (IntPtr)pointer;
    }

    public void Unmap() => D3D12ResourceNative.Unmap(Resource, 0);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _allocator.Release(_allocation);
        if (_owner is null)
            Resource.Dispose();
        else
            _owner.DeferRelease(Resource);
    }
}

internal sealed unsafe class D3D12Texture : ITexture
{
    private readonly D3D12MemoryAllocator _allocator;
    private readonly ulong _allocation;
    private bool _disposed;
    private readonly D3D12Device? _owner;

    public D3D12Texture(ComPtr<ID3D12Resource> resource, in TextureDescription description, D3D12MemoryAllocator allocator,
        CpuDescriptorHandle? renderTarget, CpuDescriptorHandle? depthStencil, bool depth, ResourceStates initialState, D3D12Device? owner = null)
    {
        Resource = resource;
        _owner = owner;
        Description = description;
        Format = description.Format;
        Width = (uint)description.Extent.Width;
        Height = (uint)description.Extent.Height;
        Depth = description.Dimension == TextureDimension.Texture3D ? Math.Max(1u, description.Depth) : 1;
        MipLevels = Math.Max(1u, description.MipLevels);
        ArrayLayers = description.Dimension switch
        {
            TextureDimension.Cube => 6u * Math.Max(1u, description.ArrayLayers),
            TextureDimension.Texture2DArray => Math.Max(1u, description.ArrayLayers),
            _ => 1u,
        };
        Dimension = description.Dimension;
        IsDepth = depth;
        ShaderResourceFormat = D3D12Map.ShaderResourceFormat(description.Format);
        RenderTargetView = renderTarget;
        DepthStencilView = depthStencil;
        State = initialState;
        _allocator = allocator;
        for (uint mip = 0; mip < MipLevels; mip++)
            _allocation += Format.SizeBytes(Math.Max(1u, Width >> (int)mip), Math.Max(1u, Height >> (int)mip),
                Math.Max(1u, Depth >> (int)mip)) * ArrayLayers;
        allocator.Track(_allocation);
    }

    public ComPtr<ID3D12Resource> Resource { get; }

    public TextureDescription Description { get; }

    public TextureFormat Format { get; }

    public uint Width { get; }

    public uint Height { get; }

    public uint Depth { get; }

    public uint MipLevels { get; }

    public uint ArrayLayers { get; }

    public TextureDimension Dimension { get; }

    public bool IsDepth { get; }

    public Silk.NET.DXGI.Format ShaderResourceFormat { get; }

    public CpuDescriptorHandle? RenderTargetView { get; }

    public CpuDescriptorHandle? DepthStencilView { get; }

    public int RenderTargetIndex { get; init; } = -1;

    public int DepthStencilIndex { get; init; } = -1;

    public ResourceStates State { get; set; }

    internal bool BelongsTo(D3D12Device? owner) => !_disposed && ReferenceEquals(_owner, owner);

    public uint Subresources => MipLevels * ArrayLayers;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _allocator.Release(_allocation);
        TextureSampling.Release(this);
        if (_owner is null)
        {
            Resource.Dispose();
            TextureMemoryBudget.Release(this);
        }
        else
            _owner.DeferRelease(Resource, RenderTargetIndex, DepthStencilIndex, () => TextureMemoryBudget.Release(this));
    }
}

internal sealed class D3D12TextureView : ITextureView
{
    public D3D12TextureView(ITexture texture, in TextureViewDescription description)
    {
        Texture = texture;
        Type = description.Type;
        BaseMipLevel = description.BaseMipLevel;
        MipLevelCount = description.MipLevelCount;
        BaseArrayLayer = description.BaseArrayLayer;
        ArrayLayerCount = description.ArrayLayerCount;
    }

    public ITexture Texture { get; }

    public TextureViewType Type { get; }

    public uint BaseMipLevel { get; }

    public uint MipLevelCount { get; }

    public uint BaseArrayLayer { get; }

    public uint ArrayLayerCount { get; }

    public void Dispose()
    {
    }
}

internal sealed class D3D12Sampler(in Silk.NET.Direct3D12.SamplerDesc description) : ISampler
{
    public Silk.NET.Direct3D12.SamplerDesc Description { get; } = description;

    public void Dispose()
    {
    }
}

internal sealed class D3D12Fence : IFence
{
    private readonly ComPtr<ID3D12Fence> _fence;
    private ulong _pending;

    public D3D12Fence(ComPtr<ID3D12Fence> fence)
    {
        _fence = fence;
    }

    public void Reset() => _pending = 0;

    public bool Wait(ulong timeoutNanoseconds)
    {
        if (_pending == 0)
            return true;
        using System.Threading.ManualResetEventSlim wait = new(false);
        D3D12FenceNative.SetEventOnCompletion(_fence, _pending, wait.WaitHandle.SafeWaitHandle.DangerousGetHandle());
        return wait.Wait(TimeSpan.FromTicks((long)Math.Min(timeoutNanoseconds / 100, 10_000_000)));
    }

    public bool IsSignaled => _pending == 0 || _fence.GetCompletedValue() >= _pending;

    public void Dispose() => _fence.Dispose();
}

internal sealed class D3D12Semaphore : ISemaphore
{
    public void Dispose()
    {
    }
}

internal sealed class D3D12RenderPass : IRenderPass
{
    public void Dispose()
    {
    }
}

internal sealed class D3D12Framebuffer : IFramebuffer
{
    public void Dispose()
    {
    }
}

internal sealed unsafe class D3D12DescriptorAllocator : IDisposable
{
    public const int ResourceCapacity = 65536;
    public const int SamplerCapacity = 2048;
    private const int RenderTargetCapacity = 1024;
    private const int DepthCapacity = 256;

    private readonly ComPtr<ID3D12Device> _device;
    private readonly ComPtr<ID3D12DescriptorHeap> _resourceHeap;
    private readonly ComPtr<ID3D12DescriptorHeap> _samplerHeap;
    private readonly ComPtr<ID3D12DescriptorHeap> _rtvHeap;
    private readonly ComPtr<ID3D12DescriptorHeap> _dsvHeap;
    private readonly CpuDescriptorHandle _resourceCpu;
    private readonly GpuDescriptorHandle _resourceGpu;
    private readonly CpuDescriptorHandle _samplerCpu;
    private readonly GpuDescriptorHandle _samplerGpu;
    private readonly CpuDescriptorHandle _rtvCpu;
    private readonly CpuDescriptorHandle _dsvCpu;
    private readonly List<(int Start, int Count)> _freeResources = [];
    private readonly List<(int Start, int Count)> _freeSamplers = [];
    private readonly Dictionary<Silk.NET.Direct3D12.SamplerDesc, int> _samplerDescriptors = [];
    private readonly List<(int Start, int Count)> _freeRenderTargets = [];
    private readonly List<(int Start, int Count)> _freeDepthStencils = [];
    private int _resourceCursor;
    private int _samplerCursor;
    private int _rtvCursor;
    private int _dsvCursor;

    public D3D12DescriptorAllocator(ComPtr<ID3D12Device> device)
    {
        _device = device;
        DescriptorHeapDesc resourceDescription = new()
        {
            Type = DescriptorHeapType.CbvSrvUav,
            NumDescriptors = ResourceCapacity,
            Flags = DescriptorHeapFlags.ShaderVisible,
        };
        D3D12Map.Throw(device.CreateDescriptorHeap(ref resourceDescription, out _resourceHeap), "CreateDescriptorHeap (CbvSrvUav)");
        DescriptorHeapDesc samplerDescription = new()
        {
            Type = DescriptorHeapType.Sampler,
            NumDescriptors = SamplerCapacity,
            Flags = DescriptorHeapFlags.ShaderVisible,
        };
        D3D12Map.Throw(device.CreateDescriptorHeap(ref samplerDescription, out _samplerHeap), "CreateDescriptorHeap (Sampler)");
        DescriptorHeapDesc renderTargetDescription = new() { Type = DescriptorHeapType.Rtv, NumDescriptors = RenderTargetCapacity };
        D3D12Map.Throw(device.CreateDescriptorHeap(ref renderTargetDescription, out _rtvHeap), "CreateDescriptorHeap (Rtv)");
        DescriptorHeapDesc depthDescription = new() { Type = DescriptorHeapType.Dsv, NumDescriptors = DepthCapacity };
        D3D12Map.Throw(device.CreateDescriptorHeap(ref depthDescription, out _dsvHeap), "CreateDescriptorHeap (Dsv)");
        ResourceIncrement = device.GetDescriptorHandleIncrementSize(DescriptorHeapType.CbvSrvUav);
        SamplerIncrement = device.GetDescriptorHandleIncrementSize(DescriptorHeapType.Sampler);
        RtvIncrement = device.GetDescriptorHandleIncrementSize(DescriptorHeapType.Rtv);
        DsvIncrement = device.GetDescriptorHandleIncrementSize(DescriptorHeapType.Dsv);
        _resourceCpu = _resourceHeap.GetCPUDescriptorHandleForHeapStart();
        _resourceGpu = _resourceHeap.GetGPUDescriptorHandleForHeapStart();
        _samplerCpu = _samplerHeap.GetCPUDescriptorHandleForHeapStart();
        _samplerGpu = _samplerHeap.GetGPUDescriptorHandleForHeapStart();
        _rtvCpu = _rtvHeap.GetCPUDescriptorHandleForHeapStart();
        _dsvCpu = _dsvHeap.GetCPUDescriptorHandleForHeapStart();
    }

    public uint ResourceIncrement { get; }

    public uint SamplerIncrement { get; }

    public uint RtvIncrement { get; }

    public uint DsvIncrement { get; }

    public ComPtr<ID3D12DescriptorHeap> ResourceHeap => _resourceHeap;

    public ComPtr<ID3D12DescriptorHeap> SamplerHeap => _samplerHeap;

    public int AllocateResources(int count) =>
        Allocate(_freeResources, ref _resourceCursor, count, ResourceCapacity, "shader-visible resource descriptors");

    public int AllocateSamplers(int count) =>
        Allocate(_freeSamplers, ref _samplerCursor, count, SamplerCapacity, "sampler descriptors");

    public (int Index, bool IsNew) GetSamplerDescriptor(D3D12Sampler sampler)
    {
        Silk.NET.Direct3D12.SamplerDesc description = sampler.Description;
        if (_samplerDescriptors.TryGetValue(description, out int index))
            return (index, false);
        index = AllocateSamplers(1);
        _samplerDescriptors.Add(description, index);
        return (index, true);
    }

    public void FreeResources(int index, int count) => Release(_freeResources, index, count);

    public void FreeSamplers(int index, int count) => Release(_freeSamplers, index, count);

    private static int Allocate(List<(int Start, int Count)> free, ref int cursor, int count, int capacity, string name)
    {
        if (count <= 0)
            return -1;
        for (int slot = 0; slot < free.Count; slot++)
        {
            (int start, int available) = free[slot];
            if (available < count)
                continue;
            free[slot] = (start + count, available - count);
            if (free[slot].Count == 0)
                free.RemoveAt(slot);
            return start;
        }
        int index = cursor;
        cursor += count;
        if (cursor > capacity)
            throw new D3D12Exception($"Out of {name} ({capacity} slots).");
        return index;
    }

    private static void Release(List<(int Start, int Count)> free, int index, int count)
    {
        if (index < 0 || count <= 0)
            return;
        int insert = free.Count;
        for (int slot = 0; slot < free.Count; slot++)
        {
            if (free[slot].Start <= index)
                continue;
            insert = slot;
            break;
        }
        free.Insert(insert, (index, count));
        // Coalesce neighbouring ranges so long running sessions do not fragment the heap.
        for (int slot = free.Count - 1; slot > 0; slot--)
        {
            (int start, int length) = free[slot - 1];
            if (start + length != free[slot].Start)
                continue;
            free[slot - 1] = (start, length + free[slot].Count);
            free.RemoveAt(slot);
        }
    }

    public CpuDescriptorHandle ResourceCpu(int index) => new(_resourceCpu.Ptr + (nuint)(index * ResourceIncrement));

    public GpuDescriptorHandle ResourceGpu(int index) => new(_resourceGpu.Ptr + (nuint)(index * ResourceIncrement));

    public CpuDescriptorHandle SamplerCpu(int index) => new(_samplerCpu.Ptr + (nuint)(index * SamplerIncrement));

    public GpuDescriptorHandle SamplerGpu(int index) => new(_samplerGpu.Ptr + (nuint)(index * SamplerIncrement));

    public CpuDescriptorHandle? AllocateRenderTarget()
    {
        int index = TryAllocate(_freeRenderTargets, ref _rtvCursor, RenderTargetCapacity);
        return index < 0 ? null : new CpuDescriptorHandle(_rtvCpu.Ptr + (nuint)(index * RtvIncrement));
    }

    public CpuDescriptorHandle? AllocateDepthStencil()
    {
        int index = TryAllocate(_freeDepthStencils, ref _dsvCursor, DepthCapacity);
        return index < 0 ? null : new CpuDescriptorHandle(_dsvCpu.Ptr + (nuint)(index * DsvIncrement));
    }

    public void FreeRenderTarget(int index) => Release(_freeRenderTargets, index, 1);

    public void FreeDepthStencil(int index) => Release(_freeDepthStencils, index, 1);

    public int RenderTargetIndexOf(CpuDescriptorHandle handle) => (int)((handle.Ptr - _rtvCpu.Ptr) / RtvIncrement);

    public int DepthStencilIndexOf(CpuDescriptorHandle handle) => (int)((handle.Ptr - _dsvCpu.Ptr) / DsvIncrement);

    private static int TryAllocate(List<(int Start, int Count)> free, ref int cursor, int capacity)
    {
        if (free.Count > 0)
        {
            (int start, int count) = free[0];
            free[0] = (start + 1, count - 1);
            if (free[0].Count == 0)
                free.RemoveAt(0);
            return start;
        }
        if (cursor >= capacity)
            return -1;
        return cursor++;
    }

    public void Dispose()
    {
        _resourceHeap.Dispose();
        _samplerHeap.Dispose();
        _rtvHeap.Dispose();
        _dsvHeap.Dispose();
    }
}

internal sealed class DescriptorSetLayoutInfo
{
    public required uint SetIndex { get; init; }
    public int ResourceRootIndex { get; init; } = -1;
    public int SamplerRootIndex { get; init; } = -1;
    public int PushRootIndex { get; init; } = -1;
    public int ResourceCount { get; init; }
    public int SamplerCount { get; init; }
    public Dictionary<ShaderRegisterClass, (uint Base, uint Count, int Offset)> Ranges { get; init; } = [];
}

internal sealed unsafe class D3D12ShaderProgram : IShaderProgram
{
    private readonly D3D12Device _device;
    private readonly Dictionary<uint, DescriptorSetLayoutInfo> _sets = [];

    public D3D12ShaderProgram(D3D12Device device, in ShaderProgramDescription description)
    {
        _device = device;
        Name = description.Name;
        Reflection = description.Reflection;
        Stages = description.Stages;
        RootSignature = BuildRootSignature();
    }

    public string Name { get; }

    public PipelineReflection Reflection { get; }

    public IReadOnlyList<ShaderStageCode> Stages { get; }

    public ComPtr<ID3D12RootSignature> RootSignature { get; }

    public IReadOnlyDictionary<uint, DescriptorSetLayoutInfo> Sets => _sets;

    public int GetRootIndex(uint setIndex, ShaderRegisterClass registerClass) => registerClass == ShaderRegisterClass.Sampler
        ? _sets[setIndex].SamplerRootIndex
        : _sets[setIndex].ResourceRootIndex;

    public IDescriptorSet CreateDescriptorSet(uint setIndex)
    {
        if (!_sets.TryGetValue(setIndex, out DescriptorSetLayoutInfo? layout))
            throw new D3D12Exception($"Shader '{Name}' declares no descriptor set {setIndex}.");
        int resourceStart = layout.ResourceCount > 0 ? _device.Descriptors.AllocateResources(layout.ResourceCount) : -1;
        int samplerStart = layout.SamplerCount > 1 ? _device.Descriptors.AllocateSamplers(layout.SamplerCount) : -1;
        return new D3D12DescriptorSet(_device, this, layout, resourceStart, samplerStart);
    }

    private ComPtr<ID3D12RootSignature> BuildRootSignature()
    {
        List<RootParameter> parameters = [];
        List<DescriptorRange[]> tables = [];
        Dictionary<uint, DescriptorSetLayoutInfo> sets = [];
        foreach (DescriptorSetLayout layout in Reflection.DescriptorSets.OrderBy(set => set.SetIndex))
        {
            Dictionary<ShaderRegisterClass, (uint Base, uint Count, int Offset)> ranges = [];
            int resourceOffset = 0;
            int samplerOffset = 0;
            List<(ShaderRegisterClass Class, uint Index, uint Count)> registers = [];
            foreach (DescriptorBinding binding in layout.Bindings)
            {
                uint count = Math.Max(1u, binding.ArrayCount);
                if (binding.Register is { } register)
                    registers.Add((register.Class, register.Index, count));
                if (binding.SamplerRegister is { } samplerRegister)
                    registers.Add((samplerRegister.Class, samplerRegister.Index, count));
            }
            foreach (IGrouping<ShaderRegisterClass, (ShaderRegisterClass Class, uint Index, uint Count)> group in registers
                .GroupBy(entry => entry.Class)
                .OrderBy(group => group.Key))
            {
                uint baseRegister = group.Min(entry => entry.Index);
                uint count = group.Max(entry => entry.Index + entry.Count - 1) - baseRegister + 1;
                bool sampler = group.Key == ShaderRegisterClass.Sampler;
                int offset = sampler ? samplerOffset : resourceOffset;
                ranges[group.Key] = (baseRegister, count, offset);
                if (sampler)
                    samplerOffset += (int)count;
                else
                    resourceOffset += (int)count;
            }
            int resourceRoot = -1;
            int samplerRoot = -1;
            if (resourceOffset > 0)
            {
                DescriptorRange[] resourceRanges = [.. ranges
                    .Where(pair => pair.Key != ShaderRegisterClass.Sampler)
                    .OrderBy(pair => pair.Value.Offset)
                    .Select(pair => new DescriptorRange
                    {
                        RangeType = pair.Key == ShaderRegisterClass.ConstantBuffer ? DescriptorRangeType.Cbv
                            : pair.Key == ShaderRegisterClass.UnorderedAccess ? DescriptorRangeType.Uav : DescriptorRangeType.Srv,
                        NumDescriptors = pair.Value.Count,
                        BaseShaderRegister = pair.Value.Base,
                        RegisterSpace = 0,
                        OffsetInDescriptorsFromTableStart = (uint)pair.Value.Offset,
                    })];
                tables.Add(resourceRanges);
                parameters.Add(new RootParameter { ParameterType = RootParameterType.TypeDescriptorTable, ShaderVisibility = ShaderVisibility.All });
                resourceRoot = parameters.Count - 1;
            }
            if (samplerOffset > 0)
            {
                DescriptorRange[] samplerRanges = [.. ranges
                    .Where(pair => pair.Key == ShaderRegisterClass.Sampler)
                    .Select(pair => new DescriptorRange
                    {
                        RangeType = DescriptorRangeType.Sampler,
                        NumDescriptors = pair.Value.Count,
                        BaseShaderRegister = pair.Value.Base,
                        RegisterSpace = 0,
                        OffsetInDescriptorsFromTableStart = (uint)pair.Value.Offset,
                    })];
                tables.Add(samplerRanges);
                parameters.Add(new RootParameter { ParameterType = RootParameterType.TypeDescriptorTable, ShaderVisibility = ShaderVisibility.All });
                samplerRoot = parameters.Count - 1;
            }
            sets[layout.SetIndex] = new DescriptorSetLayoutInfo
            {
                SetIndex = layout.SetIndex,
                ResourceRootIndex = resourceRoot,
                SamplerRootIndex = samplerRoot,
                ResourceCount = resourceOffset,
                SamplerCount = samplerOffset,
                Ranges = ranges,
            };
        }
        int pushRoot = -1;
        uint pushSize = 0;
        if (Reflection.PushConstants.Count > 0 && Reflection.PushConstants[0].Register is { } pushRegister)
        {
            parameters.Add(new RootParameter
            {
                ParameterType = RootParameterType.TypeCbv,
                ShaderVisibility = ShaderVisibility.All,
                Anonymous = new RootParameterUnion
                {
                    Descriptor = new RootDescriptor { ShaderRegister = pushRegister.Index, RegisterSpace = 0 },
                },
            });
            pushRoot = parameters.Count - 1;
            pushSize = (Reflection.PushConstants[0].Size + 255) & ~255u;
        }
        if (pushRoot >= 0)
        {
            foreach (KeyValuePair<uint, DescriptorSetLayoutInfo> pair in sets.ToList())
                sets[pair.Key] = new DescriptorSetLayoutInfo
                {
                    SetIndex = pair.Value.SetIndex,
                    ResourceRootIndex = pair.Value.ResourceRootIndex,
                    SamplerRootIndex = pair.Value.SamplerRootIndex,
                    PushRootIndex = pushRoot,
                    ResourceCount = pair.Value.ResourceCount,
                    SamplerCount = pair.Value.SamplerCount,
                    Ranges = pair.Value.Ranges,
                };
        }
        PushSize = Math.Max(pushSize, 256);
        PushRootIndex = pushRoot;
        _sets.Clear();
        foreach (KeyValuePair<uint, DescriptorSetLayoutInfo> pair in sets)
            _sets[pair.Key] = pair.Value;

        RootParameter[] parameterArray = [.. parameters];
        List<GCHandle> handles = [];
        try
        {
            for (int index = 0, table = 0; index < parameterArray.Length; index++)
            {
                if (parameterArray[index].ParameterType != RootParameterType.TypeDescriptorTable)
                    continue;
                DescriptorRange[] rangeArray = tables[table++];
                GCHandle handle = GCHandle.Alloc(rangeArray, GCHandleType.Pinned);
                handles.Add(handle);
                parameterArray[index].Anonymous.DescriptorTable = new RootDescriptorTable
                {
                    NumDescriptorRanges = (uint)rangeArray.Length,
                    PDescriptorRanges = (DescriptorRange*)handle.AddrOfPinnedObject(),
                };
            }
            fixed (RootParameter* pointer = parameterArray)
            {
                RootSignatureDesc description = new()
                {
                    NumParameters = (uint)parameterArray.Length,
                    PParameters = pointer,
                    NumStaticSamplers = 0,
                    PStaticSamplers = null,
                    Flags = RootSignatureFlags.AllowInputAssemblerInputLayout,
                };
                byte[] blob;
                try
                {
                    blob = D3D12RootSignatureSerializer.Serialize(ref description);
                }
                catch (D3D12Exception exception)
                {
                    string layout = string.Join(";", parameterArray.Select((parameter, index) =>
                        parameter.ParameterType == RootParameterType.TypeDescriptorTable
                            ? $"[{index}] table n={parameter.Anonymous.DescriptorTable.NumDescriptorRanges} " +
                              $"r0={(parameter.Anonymous.DescriptorTable.NumDescriptorRanges > 0 ? parameter.Anonymous.DescriptorTable.PDescriptorRanges[0].NumDescriptors : 0)} " +
                              $"r1={(parameter.Anonymous.DescriptorTable.NumDescriptorRanges > 1 ? parameter.Anonymous.DescriptorTable.PDescriptorRanges[1].NumDescriptors : 0)}"
                            : $"[{index}] {parameter.ParameterType}"));
                    string setLayout = string.Join(";", sets.Values.Select(set =>
                        $"set {set.SetIndex} res={set.ResourceCount} smp={set.SamplerCount} " +
                        string.Join(",", set.Ranges.Select(pair => $"{pair.Key}:{pair.Value.Base}+{pair.Value.Count}@{pair.Value.Offset}"))));
                    throw new D3D12Exception($"{exception.Message} | params: {layout} | {setLayout} | tables: " +
                        string.Join(";", tables.Select((table, index) =>
                            $"T{index}[" + string.Join(",", table.Select(range => $"{range.RangeType}:{range.NumDescriptors}@{range.OffsetInDescriptorsFromTableStart}")) + "]")));
                }
                fixed (byte* blobPointer = blob)
                {
                    D3D12Map.Throw(_device.Device.CreateRootSignature(0, blobPointer, (nuint)blob.Length,
                        out ComPtr<ID3D12RootSignature> rootSignature), "CreateRootSignature");
                    return rootSignature;
                }
            }
        }
        finally
        {
            foreach (GCHandle handle in handles)
                handle.Free();
        }
    }

    public uint PushSize { get; private set; }

    public int PushRootIndex { get; private set; } = -1;

    public void Dispose() => RootSignature.Dispose();
}

internal sealed unsafe class D3D12DescriptorSet : IDescriptorSet
{
    private readonly D3D12Device _device;
    private readonly HashSet<(uint Set, uint Binding)> _emptyViews = [];
    private readonly D3D12ShaderProgram _program;
    private readonly DescriptorSetLayoutInfo _layout;
    private readonly int _resourceStart;
    private int _samplerStart;
    private bool _sharedSampler;

    public D3D12DescriptorSet(D3D12Device device, D3D12ShaderProgram program, DescriptorSetLayoutInfo layout, int resourceStart, int samplerStart)
    {
        _device = device;
        _program = program;
        _layout = layout;
        _resourceStart = resourceStart;
        _samplerStart = samplerStart;
    }

    public IShaderProgram Program => _program;

    public uint SetIndex => _layout.SetIndex;

    public int ResourceStart => _resourceStart;

    public int SamplerStart => _samplerStart;

    public int ResourceRootIndex => _layout.ResourceRootIndex;

    public int SamplerRootIndex => _layout.SamplerRootIndex;

    private readonly Dictionary<uint, D3D12Texture> _storageImages = [];
    private readonly Dictionary<(uint Binding, int Index), D3D12Texture> _sampledImages = [];
    private readonly Dictionary<uint, D3D12Buffer> _uniformBuffers = [];
    private readonly Dictionary<uint, D3D12Buffer> _shaderReadBuffers = [];
    private readonly Dictionary<uint, D3D12Buffer> _storageBuffers = [];

    public IEnumerable<D3D12Texture> StorageImages => _storageImages.Values;

    public IEnumerable<D3D12Texture> SampledImages => _sampledImages.Values;

    public IEnumerable<D3D12Buffer> UniformBuffers => _uniformBuffers.Values;

    public IEnumerable<D3D12Buffer> ShaderReadBuffers => _shaderReadBuffers.Values;

    public IEnumerable<D3D12Buffer> StorageBuffers => _storageBuffers.Values;

    private void RemoveBufferBinding(uint binding)
    {
        _uniformBuffers.Remove(binding);
        _shaderReadBuffers.Remove(binding);
        _storageBuffers.Remove(binding);
    }

    private DescriptorBinding Binding(uint binding)
    {
        DescriptorSetLayout? target = _program.Reflection.DescriptorSets.FirstOrDefault(set => set.SetIndex == _layout.SetIndex);
        DescriptorBinding? descriptor = target?.Bindings.FirstOrDefault(candidate => candidate.Binding == binding);
        if (descriptor is null)
        {
            string available = _program.Reflection.DescriptorSets.Count == 0
                ? "<no sets>"
                : string.Join(", ", _program.Reflection.DescriptorSets.Select(set => $"set{set.SetIndex}:[{string.Join('|', set.Bindings.Select(b => $"{b.Binding}:{b.Name}:{b.Type}"))}]"));
            Console.Error.WriteLine($"[reflect] missing binding {binding} in set {_layout.SetIndex} of '{_program.Name}': {available}");
            throw new D3D12Exception($"Descriptor set {_layout.SetIndex} of '{_program.Name}' has no binding {binding}.");
        }
        return descriptor;
    }

    private CpuDescriptorHandle ResourceHandle(uint binding)
    {
        DescriptorBinding descriptor = Binding(binding);
        ShaderRegister register = descriptor.Register ?? throw new D3D12Exception($"Binding {binding} has no register.");
        (uint baseRegister, _, int offset) = _layout.Ranges[register.Class];
        int index = _resourceStart + offset + (int)(register.Index - baseRegister);
        return _device.Descriptors.ResourceCpu(index);
    }

    private CpuDescriptorHandle SamplerHandle(uint binding)
    {
        DescriptorBinding descriptor = Binding(binding);
        ShaderRegister register = descriptor.SamplerRegister
            ?? (descriptor.Register?.Class == ShaderRegisterClass.Sampler
                ? descriptor.Register.Value
                : throw new D3D12Exception($"Binding {binding} has no sampler register."));
        (uint baseRegister, _, int offset) = _layout.Ranges[ShaderRegisterClass.Sampler];
        int index = _samplerStart + offset + (int)(register.Index - baseRegister);
        return _device.Descriptors.SamplerCpu(index);
    }

    public void WriteUniformBuffer(uint binding, IBuffer buffer, ulong offset = 0, ulong range = 0)
    {
        D3D12Buffer d3d = (D3D12Buffer)buffer;
        RemoveBufferBinding(binding);
        _uniformBuffers[binding] = d3d;
        ulong size = range == 0 ? d3d.Size - offset : range;
        try
        {
            ConstantBufferViewDesc viewDescription = new()
            {
                BufferLocation = d3d.DeviceAddress + offset,
                SizeInBytes = (uint)((Math.Min(size, uint.MaxValue) + 255) & ~255ul),
            };
            _device.Device.CreateConstantBufferView(in viewDescription, ResourceHandle(binding));
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.SEHException or D3D12Exception)
        {
            D3D12Debug.Dump();
            throw;
        }
    }

    public void WriteStorageBuffer(uint binding, IBuffer buffer, ulong offset = 0, ulong range = 0)
    {
        D3D12Buffer d3d = (D3D12Buffer)buffer;
        ulong size = range == 0 ? d3d.Size - offset : range;
        DescriptorBinding descriptor = Binding(binding);
        ShaderRegister register = descriptor.Register ?? throw new D3D12Exception($"Binding {binding} has no register.");
        RemoveBufferBinding(binding);
        if (register.Class == ShaderRegisterClass.ShaderResource)
            _shaderReadBuffers[binding] = d3d;
        else
            _storageBuffers[binding] = d3d;
        uint stride = descriptor.ElementStride;
        uint elementSize = Math.Max(1u, stride);
        if (size < elementSize)
        {
            if (_emptyViews.Add((_layout.SetIndex, binding)))
                _device.Logger?.Warning($"Descriptor set {_layout.SetIndex} ('{_program.Name}') binds buffer '{descriptor.Name}' of binding {binding} " +
                    $"with {size} byte(s), which cannot hold one {elementSize} byte element; the binding was left empty for this frame.");
            ShaderResourceViewDesc emptyDescription = new()
            {
                Format = stride == 0 ? Silk.NET.DXGI.Format.FormatR32Typeless : Silk.NET.DXGI.Format.FormatUnknown,
                ViewDimension = SrvDimension.Buffer,
                Shader4ComponentMapping = 5768,
                Anonymous = new ShaderResourceViewDescUnion
                {
                    Buffer = new BufferSrv
                    {
                        FirstElement = 0,
                        NumElements = 1,
                        StructureByteStride = stride,
                    },
                },
            };
            _device.Device.CreateShaderResourceView(default(ComPtr<ID3D12Resource>), in emptyDescription, ResourceHandle(binding));
            return;
        }
        if (register.Class == ShaderRegisterClass.ShaderResource)
        {
            ShaderResourceViewDesc srvDescription = new()
            {
                Format = stride == 0 ? Silk.NET.DXGI.Format.FormatR32Typeless : Silk.NET.DXGI.Format.FormatUnknown,
                ViewDimension = SrvDimension.Buffer,
                Shader4ComponentMapping = 5768,
                Anonymous = new ShaderResourceViewDescUnion
                {
                    Buffer = new BufferSrv
                    {
                        FirstElement = (uint)(offset / elementSize),
                        NumElements = (uint)(size / elementSize),
                        StructureByteStride = stride,
                    },
                },
            };
            _device.Device.CreateShaderResourceView(d3d.Resource, in srvDescription, ResourceHandle(binding));
            return;
        }
        UnorderedAccessViewDesc uavDescription = new()
        {
            Format = stride == 0 ? Silk.NET.DXGI.Format.FormatR32Typeless : Silk.NET.DXGI.Format.FormatUnknown,
            ViewDimension = UavDimension.Buffer,
            Anonymous = new UnorderedAccessViewDescUnion
            {
                Buffer = new BufferUav
                {
                    FirstElement = stride == 0 ? offset / 4 : offset / stride,
                    NumElements = stride == 0 ? (uint)(size / 4) : (uint)(size / stride),
                    StructureByteStride = stride,
                    CounterOffsetInBytes = 0,
                    Flags = stride == 0 ? BufferUavFlags.Raw : BufferUavFlags.None,
                },
            },
        };
        _device.Device.CreateUnorderedAccessView(d3d.Resource, default, in uavDescription, ResourceHandle(binding));
    }

    public void WriteTexture(uint binding, ITexture texture, ISampler? sampler = null)
    {
        D3D12Texture d3d = (D3D12Texture)texture;
        CreateSampledView(d3d, ResourceHandle(binding));
        _sampledImages[(binding, 0)] = d3d;
        if (sampler is D3D12Sampler d3dSampler && Binding(binding).SamplerRegister is not null)
            WriteSamplerDescription(binding, d3dSampler);
    }

    public void WriteTexture(uint binding, ITextureView view, ISampler? sampler = null)
    {
        D3D12Texture d3d = (D3D12Texture)view.Texture;
        uint mipLevels = view.MipLevelCount == 0 ? Math.Max(1u, d3d.MipLevels - view.BaseMipLevel) : view.MipLevelCount;
        uint arrayLayers = view.ArrayLayerCount == 0 ? Math.Max(1u, d3d.ArrayLayers - view.BaseArrayLayer) : view.ArrayLayerCount;
        bool multisampled = d3d.Description.SampleCount > 1;
        SrvDimension dimension = multisampled ? SrvDimension.Texture2Dms : view.Type switch
        {
            TextureViewType.Cube => SrvDimension.Texturecube,
            TextureViewType.Texture3D => SrvDimension.Texture3D,
            TextureViewType.Texture2DArray => SrvDimension.Texture2Darray,
            _ => SrvDimension.Texture2D,
        };
        ShaderResourceViewDesc srvDescription = new()
        {
            Format = d3d.ShaderResourceFormat,
            ViewDimension = dimension,
            Shader4ComponentMapping = 5768,
            Anonymous = multisampled
                ? new ShaderResourceViewDescUnion { Texture2DMS = new Tex2DmsSrv() }
                : view.Type switch
                {
                    TextureViewType.Texture2DArray => new ShaderResourceViewDescUnion { Texture2DArray = new Tex2DArraySrv
                    {
                        MostDetailedMip = view.BaseMipLevel, MipLevels = mipLevels, FirstArraySlice = view.BaseArrayLayer, ArraySize = arrayLayers,
                    } },
                    TextureViewType.Cube => new ShaderResourceViewDescUnion { TextureCube = new TexcubeSrv { MostDetailedMip = view.BaseMipLevel, MipLevels = mipLevels } },
                    TextureViewType.Texture3D => new ShaderResourceViewDescUnion { Texture3D = new Tex3DSrv { MostDetailedMip = view.BaseMipLevel, MipLevels = mipLevels } },
                    _ => new ShaderResourceViewDescUnion { Texture2D = new Tex2DSrv { MostDetailedMip = view.BaseMipLevel, MipLevels = mipLevels } },
                },
        };
        _device.Device.CreateShaderResourceView(d3d.Resource, in srvDescription, ResourceHandle(binding));
        _sampledImages[(binding, 0)] = d3d;
        if (sampler is D3D12Sampler d3dSampler && Binding(binding).SamplerRegister is not null)
            WriteSamplerDescription(binding, d3dSampler);
    }

    public void WriteStorageImage(uint binding, ITexture texture)
    {
        D3D12Texture d3d = (D3D12Texture)texture;
        bool array = d3d.Dimension is TextureDimension.Texture2DArray or TextureDimension.Cube;
        UnorderedAccessViewDesc uavDescription = new()
        {
            Format = D3D12Map.Format(d3d.Format),
            ViewDimension = d3d.Dimension == TextureDimension.Texture3D ? UavDimension.Texture3D
                : array ? UavDimension.Texture2Darray : UavDimension.Texture2D,
            Anonymous = array
                ? new UnorderedAccessViewDescUnion
                {
                    Texture2DArray = new Tex2DArrayUav { MipSlice = 0, FirstArraySlice = 0, ArraySize = Math.Max(1u, d3d.ArrayLayers), PlaneSlice = 0 },
                }
                : new UnorderedAccessViewDescUnion
                {
                    Texture2D = new Tex2DUav { MipSlice = 0, PlaneSlice = 0 },
                },
        };
        _device.Device.CreateUnorderedAccessView(d3d.Resource, default, in uavDescription, ResourceHandle(binding));
        _storageImages[binding] = d3d;
    }

    public void WriteStorageImage(uint binding, ITextureView view)
    {
        D3D12Texture d3d = (D3D12Texture)view.Texture;
        bool array = d3d.Dimension is TextureDimension.Texture2DArray or TextureDimension.Cube;
        uint arrayLayers = view.ArrayLayerCount == 0 ? Math.Max(1u, d3d.ArrayLayers - view.BaseArrayLayer) : view.ArrayLayerCount;
        UnorderedAccessViewDesc uavDescription = new()
        {
            Format = D3D12Map.Format(d3d.Format),
            ViewDimension = view.Type == TextureViewType.Texture3D ? UavDimension.Texture3D
                : array ? UavDimension.Texture2Darray : UavDimension.Texture2D,
            Anonymous = array
                ? new UnorderedAccessViewDescUnion
                {
                    Texture2DArray = new Tex2DArrayUav
                    {
                        MipSlice = view.BaseMipLevel,
                        FirstArraySlice = view.BaseArrayLayer,
                        ArraySize = arrayLayers,
                        PlaneSlice = 0,
                    },
                }
                : new UnorderedAccessViewDescUnion
                {
                    Texture2D = new Tex2DUav { MipSlice = view.BaseMipLevel, PlaneSlice = 0 },
                },
        };
        _device.Device.CreateUnorderedAccessView(d3d.Resource, default, in uavDescription, ResourceHandle(binding));
        _storageImages[binding] = d3d;
    }

    public void WriteSampler(uint binding, ISampler sampler)
    {
        if (sampler is not D3D12Sampler d3dSampler)
            throw new D3D12Exception("Unsupported sampler type.");
        WriteSamplerDescription(binding, d3dSampler);
    }

    private void WriteSamplerDescription(uint binding, D3D12Sampler sampler)
    {
        Silk.NET.Direct3D12.SamplerDesc description = sampler.Description;
        if (_layout.SamplerCount == 1)
        {
            (int index, bool isNew) = _device.Descriptors.GetSamplerDescriptor(sampler);
            _samplerStart = index;
            _sharedSampler = true;
            if (isNew)
                _device.Device.CreateSampler(in description, _device.Descriptors.SamplerCpu(index));
            return;
        }
        _device.Device.CreateSampler(in description, SamplerHandle(binding));
    }

    public void WriteTextureArray(uint binding, IReadOnlyList<ITexture> textures)
    {
        ArgumentNullException.ThrowIfNull(textures);
        if (textures.Count == 0)
            throw new D3D12Exception("Texture array must contain at least one texture.");
        DescriptorBinding descriptor = Binding(binding);
        ShaderRegister register = descriptor.Register ?? throw new D3D12Exception($"Binding {binding} has no register.");
        (uint baseRegister, _, int offset) = _layout.Ranges[register.Class];
        int start = _resourceStart + offset + (int)(register.Index - baseRegister);
        for (int index = 0; index < textures.Count; index++)
        {
            D3D12Texture d3d = (D3D12Texture)textures[index];
            CreateSampledView(d3d, _device.Descriptors.ResourceCpu(start + index));
            _sampledImages[(binding, index)] = d3d;
        }
    }

    private void CreateSampledView(D3D12Texture d3d, CpuDescriptorHandle handle)
    {
        uint firstMip = TextureSampling.View(d3d)?.BaseMipLevel ?? 0;
        uint mipCount = d3d.MipLevels - firstMip;
        bool multisampled = d3d.Description.SampleCount > 1;
        ShaderResourceViewDesc srvDescription = new()
        {
            Format = d3d.ShaderResourceFormat,
            ViewDimension = multisampled ? SrvDimension.Texture2Dms : d3d.Dimension switch
            {
                TextureDimension.Cube => SrvDimension.Texturecube,
                TextureDimension.Texture3D => SrvDimension.Texture3D,
                TextureDimension.Texture2DArray => SrvDimension.Texture2Darray,
                _ => SrvDimension.Texture2D,
            },
            Shader4ComponentMapping = 5768,
            Anonymous = multisampled
                ? new ShaderResourceViewDescUnion { Texture2DMS = new Tex2DmsSrv() }
                : d3d.Dimension switch
                {
                    TextureDimension.Texture2DArray => new ShaderResourceViewDescUnion
                    {
                        Texture2DArray = new Tex2DArraySrv { MostDetailedMip = firstMip, MipLevels = mipCount, FirstArraySlice = 0, ArraySize = d3d.ArrayLayers },
                    },
                    TextureDimension.Cube => new ShaderResourceViewDescUnion
                    {
                        TextureCube = new TexcubeSrv { MostDetailedMip = firstMip, MipLevels = mipCount },
                    },
                    TextureDimension.Texture3D => new ShaderResourceViewDescUnion
                    {
                        Texture3D = new Tex3DSrv { MostDetailedMip = firstMip, MipLevels = mipCount },
                    },
                    _ => new ShaderResourceViewDescUnion
                    {
                        Texture2D = new Tex2DSrv { MostDetailedMip = firstMip, MipLevels = mipCount, PlaneSlice = 0 },
                    },
                },
        };
        _device.Device.CreateShaderResourceView(d3d.Resource, in srvDescription, handle);
    }

    public void WriteAccelerationStructure(uint binding, IAccelerationStructure accelerationStructure)
    {
        if (accelerationStructure is not D3D12AccelerationStructure d3d12)
            throw new D3D12Exception("Acceleration structure was created by another backend.");
        ShaderResourceViewDesc srvDescription = new()
        {
            ViewDimension = SrvDimension.RaytracingAccelerationStructure,
            Shader4ComponentMapping = 5768,
            Anonymous = new ShaderResourceViewDescUnion
            {
                RaytracingAccelerationStructure = new RaytracingAccelerationStructureSrv
                {
                    Location = d3d12.DeviceAddress,
                },
            },
        };
        _device.Device.CreateShaderResourceView(default(ComPtr<ID3D12Resource>), in srvDescription, ResourceHandle(binding));
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _device.Descriptors.FreeResources(_resourceStart, _layout.ResourceCount);
        if (!_sharedSampler)
            _device.Descriptors.FreeSamplers(_samplerStart, _layout.SamplerCount);
    }
}

internal sealed class D3D12GraphicsPipeline : IGraphicsPipeline
{
    private readonly ComPtr<ID3D12PipelineState> _pipeline;

    public D3D12GraphicsPipeline(D3D12ShaderProgram program, ComPtr<ID3D12PipelineState> pipeline, uint stride, Silk.NET.Core.Native.D3DPrimitiveTopology topology)
    {
        ShaderProgram = program;
        _pipeline = pipeline;
        Stride = stride;
        Topology = topology;
    }

    public uint Stride { get; }

    public Silk.NET.Core.Native.D3DPrimitiveTopology Topology { get; }

    public IShaderProgram ShaderProgram { get; }

    public D3D12ShaderProgram Program => (D3D12ShaderProgram)ShaderProgram;

    public ComPtr<ID3D12PipelineState> Pipeline => _pipeline;

    public void Dispose() => _pipeline.Dispose();
}

internal sealed class D3D12ComputePipeline : IComputePipeline
{
    private readonly ComPtr<ID3D12PipelineState> _pipeline;

    public D3D12ComputePipeline(D3D12ShaderProgram program, ComPtr<ID3D12PipelineState> pipeline)
    {
        ShaderProgram = program;
        _pipeline = pipeline;
    }

    public IShaderProgram ShaderProgram { get; }

    public D3D12ShaderProgram Program => (D3D12ShaderProgram)ShaderProgram;

    public ComPtr<ID3D12PipelineState> Pipeline => _pipeline;

    public void Dispose() => _pipeline.Dispose();
}
