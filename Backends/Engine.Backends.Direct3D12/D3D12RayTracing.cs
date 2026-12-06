using System.Runtime.InteropServices;
using Engine.RHI;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D12;
using Silk.NET.DXGI;

namespace Engine.Backends.Direct3D12;

internal sealed unsafe class D3D12AccelerationStructure : IAccelerationStructure
{
    private readonly D3D12Device _device;
    private bool _disposed;

    internal D3D12AccelerationStructure(D3D12Device device, ComPtr<ID3D12Resource> resource, AccelerationStructureType type, ulong size)
    {
        _device = device;
        Resource = resource;
        Type = type;
        Size = size;
        DeviceAddress = resource.GetGPUVirtualAddress();
        if (DeviceAddress == 0)
            throw new D3D12Exception("Acceleration structure resource has no GPU virtual address.");
    }

    internal ComPtr<ID3D12Resource> Resource { get; }

    internal AccelerationStructureBuildDescription? BuildDescription { get; set; }

    public AccelerationStructureType Type { get; }

    public ulong Size { get; }

    public ulong DeviceAddress { get; }

    public bool IsBuilt { get; internal set; }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _device.DeferRelease(Resource);
    }
}

internal sealed unsafe class D3D12RayTracingPipeline : IRayTracingPipeline
{
    private readonly ComPtr<ID3D12StateObject> _stateObject;
    private readonly string[] _groupExports;
    private bool _disposed;

    internal D3D12RayTracingPipeline(ComPtr<ID3D12StateObject> stateObject, RayTracingPipelineDescription description,
        IShaderProgram program, string[] groupExports)
    {
        _stateObject = stateObject;
        Description = description;
        ShaderProgram = program;
        _groupExports = groupExports;
    }

    internal ComPtr<ID3D12StateObject> StateObject => _stateObject;

    public IShaderProgram ShaderProgram { get; }

    public RayTracingPipelineDescription Description { get; }

    public byte[] GetShaderGroupHandles()
    {
        ComPtr<ID3D12StateObjectProperties> properties = D3D12RayTracingOperations.QueryStateObjectProperties(_stateObject);
        try
        {
            byte[] handles = new byte[checked(_groupExports.Length * (int)D3D12RayTracingOperations.ShaderIdentifierSize)];
            fixed (byte* destination = handles)
            {
                for (int index = 0; index < _groupExports.Length; index++)
                {
                    void* identifier = properties.GetShaderIdentifier(_groupExports[index]);
                    if (identifier is null)
                        throw new D3D12Exception($"Shader group '{_groupExports[index]}' has no shader identifier.");
                    Buffer.MemoryCopy(identifier, destination + index * D3D12RayTracingOperations.ShaderIdentifierSize,
                        D3D12RayTracingOperations.ShaderIdentifierSize, D3D12RayTracingOperations.ShaderIdentifierSize);
                }
            }
            return handles;
        }
        finally
        {
            properties.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _stateObject.Dispose();
    }
}

internal static unsafe class D3D12RayTracingOperations
{
    public const uint ShaderIdentifierSize = 32;

    public static readonly RayTracingLimits Limits = new()
    {
        ShaderGroupHandleSize = ShaderIdentifierSize,
        ShaderGroupHandleAlignment = 32,
        ShaderGroupBaseAlignment = 64,
        MaxShaderGroupStride = 4096,
        MaxRayRecursionDepth = 31,
        MaxRayDispatchInvocationCount = 1u << 30,
        MinScratchAlignment = 256,
        MaxGeometryCount = 1u << 24,
        MaxPrimitiveCount = (1u << 29) - 1,
        MaxInstanceCount = 1u << 24,
    };

    public static ComPtr<ID3D12Device5> QueryDevice5(ComPtr<ID3D12Device> device) =>
        QueryInterface<ID3D12Device5>(device.Handle, typeof(ID3D12Device5).GUID);

    public static ComPtr<T> QueryInterface<T>(void* source, Guid iid) where T : unmanaged, IComVtbl<T>
    {
        void** table = *(void***)source;
        void* result = null;
        delegate* unmanaged[Stdcall]<void*, Guid*, void**, int> query = (delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)table[0];
        if (query(source, &iid, &result) < 0 || result is null)
            return default;
        ComPtr<T> wrapper = default;
        wrapper.Handle = (T*)result;
        return wrapper;
    }

    public static ComPtr<ID3D12StateObjectProperties> QueryStateObjectProperties(ComPtr<ID3D12StateObject> stateObject)
    {
        if (stateObject.Handle is null)
            throw new D3D12Exception("Ray tracing state object is unavailable.");
        ComPtr<ID3D12StateObjectProperties> properties = QueryInterface<ID3D12StateObjectProperties>(stateObject.Handle, typeof(ID3D12StateObjectProperties).GUID);
        if (properties.Handle is null)
            throw new D3D12Exception("Ray tracing state object does not expose shader identifiers.");
        return properties;
    }

    public static ulong BufferAddress(IBuffer buffer)
    {
        if (buffer is not D3D12Buffer d3d12)
            throw new D3D12Exception("Acceleration structure input buffer was created by another backend.");
        if (d3d12.DeviceAddress == 0)
            throw new D3D12Exception("Acceleration structure input buffer has no device address.");
        return d3d12.DeviceAddress;
    }

    public static RaytracingAccelerationStructureType ToStructureType(AccelerationStructureType type) => type switch
    {
        AccelerationStructureType.BottomLevel => RaytracingAccelerationStructureType.BottomLevel,
        AccelerationStructureType.TopLevel => RaytracingAccelerationStructureType.TopLevel,
        _ => throw new NotSupportedException($"Unsupported acceleration structure type {type}."),
    };

    public static RaytracingAccelerationStructureBuildFlags ToBuildFlags(AccelerationStructureBuildFlags flags, bool update)
    {
        RaytracingAccelerationStructureBuildFlags result = RaytracingAccelerationStructureBuildFlags.None;
        if (flags.HasFlag(AccelerationStructureBuildFlags.AllowUpdate))
            result |= RaytracingAccelerationStructureBuildFlags.AllowUpdate;
        if (flags.HasFlag(AccelerationStructureBuildFlags.PreferFastBuild))
            result |= RaytracingAccelerationStructureBuildFlags.PreferFastBuild;
        if (flags.HasFlag(AccelerationStructureBuildFlags.PreferFastTrace))
            result |= RaytracingAccelerationStructureBuildFlags.PreferFastTrace;
        if (update)
            result |= RaytracingAccelerationStructureBuildFlags.PerformUpdate;
        return result;
    }

    private static RaytracingGeometryFlags ToGeometryFlags(AccelerationStructureGeometryFlags flags)
    {
        RaytracingGeometryFlags result = RaytracingGeometryFlags.None;
        if (flags.HasFlag(AccelerationStructureGeometryFlags.Opaque))
            result |= RaytracingGeometryFlags.Opaque;
        if (flags.HasFlag(AccelerationStructureGeometryFlags.NoDuplicateAnyHit))
            result |= RaytracingGeometryFlags.NoDuplicateAnyhitInvocation;
        return result;
    }

    public static RaytracingGeometryDesc[] CreateGeometryDescs(AccelerationStructureBuildDescription description)
    {
        RaytracingGeometryDesc[] descs = new RaytracingGeometryDesc[description.Geometries.Count];
        for (int index = 0; index < descs.Length; index++)
        {
            AccelerationStructureGeometry geometry = description.Geometries[index];
            RaytracingGeometryDesc desc = new()
            {
                Flags = ToGeometryFlags(geometry.Flags),
            };
            switch (geometry)
            {
                case TriangleGeometry triangles:
                    desc.Type = RaytracingGeometryType.Triangles;
                    desc.Anonymous = new RaytracingGeometryDescUnion
                    {
                        Triangles = new RaytracingGeometryTrianglesDesc
                        {
                            Transform3x4 = 0,
                            IndexFormat = triangles.IndexBuffer is null ? Format.FormatUnknown
                                : triangles.IndexType == IndexType.UInt16 ? Format.FormatR16Uint : Format.FormatR32Uint,
                            VertexFormat = Format.FormatR32G32B32Float,
                            IndexCount = triangles.IndexBuffer is null ? triangles.VertexCount : triangles.IndexCount,
                            VertexCount = triangles.VertexCount,
                            IndexBuffer = triangles.IndexBuffer is null ? 0 : BufferAddress(triangles.IndexBuffer) + triangles.IndexOffset,
                            VertexBuffer = new GpuVirtualAddressAndStride
                            {
                                StartAddress = BufferAddress(triangles.VertexBuffer) + triangles.VertexOffset,
                                StrideInBytes = triangles.VertexStride,
                            },
                        },
                    };
                    break;
                case AabbGeometry aabbs:
                    desc.Type = RaytracingGeometryType.ProceduralPrimitiveAabbs;
                    desc.Anonymous = new RaytracingGeometryDescUnion
                    {
                        AABBs = new RaytracingGeometryAabbsDesc
                        {
                            AABBCount = aabbs.Count,
                            AABBs = new GpuVirtualAddressAndStride
                            {
                                StartAddress = BufferAddress(aabbs.Buffer) + aabbs.Offset,
                                StrideInBytes = aabbs.Stride,
                            },
                        },
                    };
                    break;
                default:
                    throw new NotSupportedException($"Unsupported acceleration structure geometry '{geometry.GetType().Name}'.");
            }
            descs[index] = desc;
        }
        return descs;
    }

    public static BuildRaytracingAccelerationStructureInputs CreateInputs(AccelerationStructureBuildDescription description,
        RaytracingGeometryDesc* geometryDescs)
    {
        BuildRaytracingAccelerationStructureInputs inputs = new()
        {
            Type = ToStructureType(description.Type),
            Flags = ToBuildFlags(description.Flags, update: false),
        };
        if (description.Type == AccelerationStructureType.TopLevel)
        {
            InstanceGeometry instances = description.Geometries.OfType<InstanceGeometry>().First();
            inputs.NumDescs = instances.Count;
            inputs.DescsLayout = ElementsLayout.Array;
            inputs.Anonymous = new BuildRaytracingAccelerationStructureInputsUnion
            {
                InstanceDescs = BufferAddress(instances.Buffer) + instances.Offset,
            };
        }
        else
        {
            inputs.NumDescs = (uint)description.Geometries.Count;
            inputs.DescsLayout = ElementsLayout.Array;
            inputs.Anonymous = new BuildRaytracingAccelerationStructureInputsUnion { PGeometryDescs = geometryDescs };
        }
        return inputs;
    }

    public static (ComPtr<ID3D12StateObject> StateObject, string[] GroupExports) CreateStateObject(
        ComPtr<ID3D12Device5> device, RayTracingPipelineDescription description, D3D12ShaderProgram program)
    {
        if (device.Handle is null)
            throw new NotSupportedException("Ray tracing state objects are unavailable on this device.");
        List<char> names = [];
        int AddName(string value)
        {
            int offset = names.Count;
            names.AddRange(value);
            names.Add('\0');
            return offset;
        }

        int[] stageNameOffsets = new int[program.Stages.Count];
        for (int index = 0; index < program.Stages.Count; index++)
            stageNameOffsets[index] = AddName(program.Stages[index].EntryPoint);
        string[] groupExports = new string[description.Groups.Count];
        int[] hitGroupNameOffsets = new int[description.Groups.Count];
        for (int index = 0; index < description.Groups.Count; index++)
        {
            RayTracingShaderGroup group = description.Groups[index];
            switch (group.Type)
            {
                case RayTracingShaderGroupType.General:
                    groupExports[index] = program.Stages[group.GeneralShader].EntryPoint;
                    break;
                case RayTracingShaderGroupType.TrianglesHit:
                    groupExports[index] = $"HitGroup{index}";
                    break;
                case RayTracingShaderGroupType.ProceduralHit:
                    groupExports[index] = $"ProceduralHitGroup{index}";
                    break;
                default:
                    throw new NotSupportedException($"Unsupported shader group type {group.Type}.");
            }
            hitGroupNameOffsets[index] = AddName(groupExports[index]);
        }

        List<GCHandle> pins = [];
        try
        {
            void* Pin(object value)
            {
                GCHandle handle = GCHandle.Alloc(value, GCHandleType.Pinned);
                pins.Add(handle);
                return (void*)handle.AddrOfPinnedObject();
            }

            char* nameBase = (char*)Pin(names.ToArray());
            DxilLibraryDesc[] libraries = new DxilLibraryDesc[program.Stages.Count];
            ExportDesc[] exports = new ExportDesc[program.Stages.Count];
            for (int index = 0; index < program.Stages.Count; index++)
            {
                ShaderStageCode stage = program.Stages[index];
                exports[index] = new ExportDesc
                {
                    Name = nameBase + stageNameOffsets[index],
                    ExportToRename = null,
                    Flags = ExportFlags.None,
                };
                libraries[index] = new DxilLibraryDesc
                {
                    DXILLibrary = new ShaderBytecode
                    {
                        PShaderBytecode = Pin(stage.Bytecode),
                        BytecodeLength = (nuint)stage.Bytecode.Length,
                    },
                    NumExports = 1,
                };
            }
            ExportDesc* exportsPointer = (ExportDesc*)Pin(exports);
            for (int index = 0; index < libraries.Length; index++)
                libraries[index].PExports = exportsPointer + index;
            DxilLibraryDesc* librariesPointer = (DxilLibraryDesc*)Pin(libraries);

            List<HitGroupDesc> hitGroups = [];
            List<int> hitGroupIndices = [];
            for (int index = 0; index < description.Groups.Count; index++)
            {
                RayTracingShaderGroup group = description.Groups[index];
                if (group.Type == RayTracingShaderGroupType.General)
                    continue;
                hitGroupIndices.Add(index);
            }
            for (int slot = 0; slot < hitGroupIndices.Count; slot++)
            {
                RayTracingShaderGroup group = description.Groups[hitGroupIndices[slot]];
                hitGroups.Add(new HitGroupDesc
                {
                    HitGroupExport = nameBase + hitGroupNameOffsets[hitGroupIndices[slot]],
                    Type = group.Type == RayTracingShaderGroupType.ProceduralHit ? HitGroupType.ProceduralPrimitive : HitGroupType.Triangles,
                    AnyHitShaderImport = group.AnyHitShader >= 0 ? nameBase + stageNameOffsets[group.AnyHitShader] : null,
                    ClosestHitShaderImport = group.ClosestHitShader >= 0 ? nameBase + stageNameOffsets[group.ClosestHitShader] : null,
                    IntersectionShaderImport = group.IntersectionShader >= 0 ? nameBase + stageNameOffsets[group.IntersectionShader] : null,
                });
            }
            HitGroupDesc* hitGroupsPointer = hitGroups.Count > 0 ? (HitGroupDesc*)Pin(hitGroups.ToArray()) : null;

            RaytracingShaderConfig shaderConfig = new()
            {
                MaxPayloadSizeInBytes = Math.Max(4u, description.MaxPayloadSizeInBytes),
                MaxAttributeSizeInBytes = Math.Max(4u, description.MaxAttributeSizeInBytes),
            };
            RaytracingPipelineConfig pipelineConfig = new() { MaxTraceRecursionDepth = description.MaxRecursionDepth };
            GlobalRootSignature rootSignature = new() { PGlobalRootSignature = program.RootSignature.Handle };

            StateSubobject[] subobjects = new StateSubobject[program.Stages.Count + hitGroups.Count + 3];
            int cursor = 0;
            for (int index = 0; index < libraries.Length; index++)
                subobjects[cursor++] = new StateSubobject { Type = StateSubobjectType.DxilLibrary, PDesc = librariesPointer + index };
            for (int index = 0; index < hitGroups.Count; index++)
                subobjects[cursor++] = new StateSubobject { Type = StateSubobjectType.HitGroup, PDesc = hitGroupsPointer + index };
            subobjects[cursor++] = new StateSubobject { Type = StateSubobjectType.RaytracingShaderConfig, PDesc = Pin(shaderConfig) };
            subobjects[cursor++] = new StateSubobject { Type = StateSubobjectType.RaytracingPipelineConfig, PDesc = Pin(pipelineConfig) };
            subobjects[cursor] = new StateSubobject { Type = StateSubobjectType.GlobalRootSignature, PDesc = Pin(rootSignature) };

            StateObjectDesc objectDesc = new()
            {
                Type = StateObjectType.RaytracingPipeline,
                NumSubobjects = (uint)subobjects.Length,
                PSubobjects = (StateSubobject*)Pin(subobjects),
            };
            void* stateObjectPointer = null;
            Guid iid = typeof(ID3D12StateObject).GUID;
            D3D12Map.Throw(device.CreateStateObject(&objectDesc, &iid, &stateObjectPointer), $"CreateStateObject ('{description.Name}')");
            if (stateObjectPointer is null)
                throw new D3D12Exception($"CreateStateObject ('{description.Name}') returned no state object.");
            ComPtr<ID3D12StateObject> stateObject = default;
            stateObject.Handle = (ID3D12StateObject*)stateObjectPointer;
            return (stateObject, groupExports);
        }
        finally
        {
            foreach (GCHandle handle in pins)
                handle.Free();
        }
    }
}
