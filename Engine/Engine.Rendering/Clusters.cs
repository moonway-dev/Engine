using System.Runtime.InteropServices;
using Engine.Animation;
using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct ClusterData
{
    public Vector3 BoundsCenter;
    public float BoundsRadius;
    public float Error;
    public uint VertexOffset;
    public uint VertexCount;
    public uint IndexOffset;
    public uint IndexCount;
    public int ChildGroup;
    public uint GroupIndex;
    public uint Padding;

    public const int SizeInBytes = 48;

    public readonly bool HasChildren => ChildGroup >= 0;
}

[StructLayout(LayoutKind.Sequential)]
public struct ClusterGroup
{
    public Vector3 BoundsCenter;
    public float BoundsRadius;
    public float Error;
    public uint FirstCluster;
    public uint ClusterCount;
    public int ParentCluster;

    public const int SizeInBytes = 32;
}

public sealed class MeshClusterData
{
    public required Vertex[] Vertices { get; init; }
    public required uint[] Indices { get; init; }
    public required ClusterData[] Clusters { get; init; }
    public required ClusterGroup[] Groups { get; init; }
    public SkinWeights? Skin { get; init; }
    public int Levels { get; init; }
    public int SourceTriangleCount { get; init; }

    public int TriangleCount => Indices.Length / 3;
    public int VertexCount => Vertices.Length;
    public int ClusterCount => Clusters.Length;
    public int GroupCount => Groups.Length;
    public int RootGroupIndex => 0;
    public bool IsEmpty => Clusters.Length == 0;
    public bool IsSkinned => Skin is { VertexCount: > 0 };

    public long MemoryBytes
    {
        get
        {
            long bytes = (long)Vertices.Length * Marshal.SizeOf<Vertex>() + (long)Indices.Length * sizeof(uint)
                + (long)Clusters.Length * ClusterData.SizeInBytes + (long)Groups.Length * ClusterGroup.SizeInBytes;
            if (Skin is { } skin)
                bytes += (long)skin.VertexCount * SkinWeights.InfluencesPerVertex * (sizeof(ushort) + sizeof(float));
            return bytes;
        }
    }

    public float MaximumError
    {
        get
        {
            float error = 0f;
            foreach (ClusterGroup group in Groups)
                error = MathF.Max(error, group.Error);
            return error;
        }
    }

    public ReadOnlySpan<Vertex> ClusterVertices(int cluster)
    {
        ClusterData data = Clusters[cluster];
        return Vertices.AsSpan((int)data.VertexOffset, (int)data.VertexCount);
    }

    public ReadOnlySpan<uint> ClusterIndices(int cluster)
    {
        ClusterData data = Clusters[cluster];
        return Indices.AsSpan((int)data.IndexOffset, (int)data.IndexCount);
    }

    public ReadOnlySpan<ClusterData> GroupClusters(int group)
    {
        ClusterGroup data = Groups[group];
        return Clusters.AsSpan((int)data.FirstCluster, (int)data.ClusterCount);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ClusterSkinVertex
    {
        public Vector4 Joints;
        public Vector4 Weights;

        public const int SizeInBytes = 32;
    }

    public const int DeformedFloat4PerVertex = 3;

    public static Vector4[] PackDeformedVertices(Vertex[] vertices)
    {
        Vector4[] packed = new Vector4[vertices.Length * DeformedFloat4PerVertex];
        for (int index = 0; index < vertices.Length; index++)
        {
            Vertex vertex = vertices[index];
            int offset = index * DeformedFloat4PerVertex;
            packed[offset] = new Vector4(vertex.Position, vertex.Normal.X);
            packed[offset + 1] = new Vector4(vertex.Normal.Y, vertex.Normal.Z, vertex.UV.X, vertex.UV.Y);
            packed[offset + 2] = vertex.Tangent;
        }
        return packed;
    }

    public ClusterSkinVertex[] PackSkin() =>
        Skin is not { } skin ? [] : PackSkin(skin);

    public static ClusterSkinVertex[] PackSkin(SkinWeights skin)
    {
        ClusterSkinVertex[] packed = new ClusterSkinVertex[skin.VertexCount];
        ReadOnlySpan<ushort> joints = skin.JointIndices;
        ReadOnlySpan<float> weights = skin.Weights;
        for (int index = 0; index < packed.Length; index++)
        {
            int offset = index * SkinWeights.InfluencesPerVertex;
            packed[index] = new ClusterSkinVertex
            {
                Joints = new Vector4(joints[offset], joints[offset + 1], joints[offset + 2], joints[offset + 3]),
                Weights = new Vector4(weights[offset], weights[offset + 1], weights[offset + 2], weights[offset + 3]),
            };
        }
        return packed;
    }

    public static MeshClusterData Empty() => new()
    {
        Vertices = [],
        Indices = [],
        Clusters = [],
        Groups = [],
    };
}

public sealed class MeshClusters : IDisposable
{
    private bool _disposed;

    private MeshClusters(IDevice device, MeshClusterData data)
    {
        Device = device;
        Data = data;
        int maximumTriangles = 1;
        foreach (ClusterData cluster in data.Clusters)
            maximumTriangles = Math.Max(maximumTriangles, (int)(cluster.IndexCount / 3));
        TriangleStride = (uint)maximumTriangles;
        IndexStride = TriangleStride * 3;
        BufferUsage streamed = BufferUsage.Storage | BufferUsage.TransferDestination;
        if (device.Features.SupportsBufferDeviceAddress)
            streamed |= BufferUsage.DeviceAddress;
        VertexBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = Math.Max(1UL, (ulong)data.Vertices.Length * (ulong)Marshal.SizeOf<Vertex>()),
            Usage = streamed,
            ElementStride = (uint)Marshal.SizeOf<Vertex>(),
            Memory = MemoryUsage.GpuOnly,
        });
        IndexBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = Math.Max(16UL, (ulong)data.Indices.Length * sizeof(uint)),
            Usage = streamed,
            ElementStride = sizeof(uint),
            Memory = MemoryUsage.GpuOnly,
        });
        ClusterBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)data.Clusters.Length * ClusterData.SizeInBytes,
            Usage = streamed,
            ElementStride = ClusterData.SizeInBytes,
            Memory = MemoryUsage.GpuOnly,
        });
        GroupBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = (ulong)data.Groups.Length * ClusterGroup.SizeInBytes,
            Usage = streamed,
            ElementStride = ClusterGroup.SizeInBytes,
            Memory = MemoryUsage.GpuOnly,
        });
        DeformedVertexBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = Math.Max(16UL, (ulong)data.Vertices.Length
                * MeshClusterData.DeformedFloat4PerVertex * (ulong)Marshal.SizeOf<Vector4>()),
            Usage = streamed,
            ElementStride = (uint)Marshal.SizeOf<Vector4>(),
            Memory = MemoryUsage.GpuOnly,
        });
        if (!data.IsSkinned && data.Vertices.Length > 0)
        {
            Vector4[] deformed = MeshClusterData.PackDeformedVertices(data.Vertices);
            device.UploadBufferData(DeformedVertexBuffer, MemoryMarshal.AsBytes(deformed.AsSpan()));
        }
        if (data.IsSkinned)
        {
            MeshClusterData.ClusterSkinVertex[] skin = data.PackSkin();
            SkinBuffer = device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)skin.Length * MeshClusterData.ClusterSkinVertex.SizeInBytes,
                Usage = streamed,
                ElementStride = MeshClusterData.ClusterSkinVertex.SizeInBytes,
                Memory = MemoryUsage.GpuOnly,
            });
            device.UploadBufferData(SkinBuffer, MemoryMarshal.AsBytes(skin.AsSpan()));
        }
        if (data.Vertices.Length > 0)
            device.UploadBufferData(VertexBuffer,
                MemoryMarshal.AsBytes(MeshClusterData.PackDeformedVertices(data.Vertices).AsSpan()));
        if (data.Indices.Length > 0)
            device.UploadBufferData(IndexBuffer, MemoryMarshal.AsBytes(data.Indices.AsSpan()));
        if (data.Clusters.Length > 0)
            device.UploadBufferData(ClusterBuffer, MemoryMarshal.AsBytes(data.Clusters.AsSpan()));
        if (data.Groups.Length > 0)
            device.UploadBufferData(GroupBuffer, MemoryMarshal.AsBytes(data.Groups.AsSpan()));
    }

    public IDevice Device { get; }

    public MeshClusterData Data { get; }

    public IBuffer VertexBuffer { get; }

    public IBuffer IndexBuffer { get; }

    public IBuffer ClusterBuffer { get; }

    public IBuffer GroupBuffer { get; }

    public IBuffer? SkinBuffer { get; }

    public IBuffer DeformedVertexBuffer { get; }

    public int ClusterCount => Data.ClusterCount;

    public int GroupCount => Data.GroupCount;

    public uint TriangleStride { get; }

    public uint IndexStride { get; }

    public uint MaximumClusterTriangles => TriangleStride;

    public int LeafTriangleCount { get; private set; }

    public long ResidentBytes =>
        (long)VertexBuffer.Size + (long)DeformedVertexBuffer.Size + (long)IndexBuffer.Size
        + (long)ClusterBuffer.Size + (long)GroupBuffer.Size
        + (long)(SkinBuffer?.Size ?? 0UL);

    public static MeshClusters? Create(IDevice device, MeshClusterData data)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(data);
        if (data.IsEmpty)
            return null;
        return new MeshClusters(device, data);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        VertexBuffer.Dispose();
        IndexBuffer.Dispose();
        DeformedVertexBuffer.Dispose();
        ClusterBuffer.Dispose();
        GroupBuffer.Dispose();
        SkinBuffer?.Dispose();
    }
}
