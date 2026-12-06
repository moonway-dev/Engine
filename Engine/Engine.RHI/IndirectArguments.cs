using System.Runtime.InteropServices;

namespace Engine.RHI;

[StructLayout(LayoutKind.Sequential)]
public struct DrawIndirectArguments
{
    public uint VertexCount;
    public uint InstanceCount;
    public uint FirstVertex;
    public uint FirstInstance;

    public const uint SizeInBytes = 16;
}

[StructLayout(LayoutKind.Sequential)]
public struct DrawIndexedIndirectArguments
{
    public uint IndexCount;
    public uint InstanceCount;
    public uint FirstIndex;
    public int VertexOffset;
    public uint FirstInstance;

    public const uint SizeInBytes = 20;

    public static DrawIndexedIndirectArguments Empty => new()
    {
        IndexCount = 0,
        InstanceCount = 1,
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct DispatchIndirectArguments
{
    public uint GroupCountX;
    public uint GroupCountY;
    public uint GroupCountZ;

    public const uint SizeInBytes = 12;

    public static DispatchIndirectArguments Empty => new()
    {
        GroupCountX = 1,
        GroupCountY = 1,
        GroupCountZ = 1,
    };
}
