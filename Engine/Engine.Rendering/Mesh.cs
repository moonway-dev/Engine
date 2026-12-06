using System.Runtime.InteropServices;
using Engine.Animation;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct Vertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 UV;
    public Vector4 Tangent;

    public Vector3 TangentDirection
    {
        readonly get => Tangent.XYZ;
        set => Tangent = new Vector4(value, Tangent.W == 0f ? 1f : Tangent.W);
    }

    public static VertexLayoutDescription Layout { get; } = new()
    {
        Stride = (uint)Marshal.SizeOf<Vertex>(),
        Attributes =
        [
            new VertexAttributeDescription { Offset = 0, Format = VertexFormat.Float3 },
            new VertexAttributeDescription { Offset = 12, Format = VertexFormat.Float3 },
            new VertexAttributeDescription { Offset = 24, Format = VertexFormat.Float2 },
            new VertexAttributeDescription { Offset = 32, Format = VertexFormat.Float4 },
        ],
    };
}

[StructLayout(LayoutKind.Sequential)]
public struct SkinnedVertexSource
{
    public Vector4 PositionUv;
    public Vector4 NormalUv;
    public Vector4 Tangent;
    public Vector4 BoneIndices;
    public Vector4 BoneWeights;

    public const int SizeInBytes = 80;
}

public static class MeshTangents
{
    public static void Generate(Span<Vertex> vertices, ReadOnlySpan<uint> indices, CancellationToken cancellationToken = default)
    {
        if (indices.Length % 3 != 0)
            throw new ArgumentException("Triangle index count must be divisible by three.", nameof(indices));

        cancellationToken.ThrowIfCancellationRequested();
        Vector3[] tangents = new Vector3[vertices.Length];
        Vector3[] bitangents = new Vector3[vertices.Length];
        for (int triangle = 0; triangle < indices.Length; triangle += 3)
        {
            if ((triangle & 16383) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            int index0 = CheckedIndex(indices[triangle], vertices.Length);
            int index1 = CheckedIndex(indices[triangle + 1], vertices.Length);
            int index2 = CheckedIndex(indices[triangle + 2], vertices.Length);
            Vertex vertex0 = vertices[index0];
            Vertex vertex1 = vertices[index1];
            Vertex vertex2 = vertices[index2];
            Vector3 edge1 = vertex1.Position - vertex0.Position;
            Vector3 edge2 = vertex2.Position - vertex0.Position;
            Vector2 uvEdge1 = vertex1.UV - vertex0.UV;
            Vector2 uvEdge2 = vertex2.UV - vertex0.UV;
            float determinant = uvEdge1.X * uvEdge2.Y - uvEdge1.Y * uvEdge2.X;
            if (!float.IsFinite(determinant) || MathF.Abs(determinant) <= MathUtil.Epsilon)
                continue;

            float inverseDeterminant = 1f / determinant;
            Vector3 tangent = (edge1 * uvEdge2.Y - edge2 * uvEdge1.Y) * inverseDeterminant;
            Vector3 bitangent = (edge2 * uvEdge1.X - edge1 * uvEdge2.X) * inverseDeterminant;
            if (!IsFinite(tangent) || !IsFinite(bitangent))
                continue;

            tangents[index0] += tangent;
            tangents[index1] += tangent;
            tangents[index2] += tangent;
            bitangents[index0] += bitangent;
            bitangents[index1] += bitangent;
            bitangents[index2] += bitangent;
        }

        for (int index = 0; index < vertices.Length; index++)
        {
            if ((index & 16383) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            Vertex vertex = vertices[index];
            Vector3 normal = IsFinite(vertex.Normal) && vertex.Normal.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon
                ? vertex.Normal.Normalized
                : Vector3.Up;
            Vector3 tangent = tangents[index] - normal * Vector3.Dot(normal, tangents[index]);
            if (!IsFinite(tangent) || tangent.LengthSquared <= MathUtil.Epsilon * MathUtil.Epsilon)
                tangent = CreateFallbackTangent(normal);
            else
                tangent = tangent.Normalized;

            Vector3 bitangent = bitangents[index];
            float handedness = IsFinite(bitangent) && bitangent.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon
                && Vector3.Dot(Vector3.Cross(normal, tangent), bitangent) < 0f
                    ? -1f
                    : 1f;
            vertex.Normal = normal;
            vertex.Tangent = new Vector4(tangent, handedness);
            vertices[index] = vertex;
        }
    }

    private static int CheckedIndex(uint index, int vertexCount)
    {
        if (index >= (uint)vertexCount)
            throw new ArgumentOutOfRangeException(nameof(index), index, "Mesh index is outside the vertex array.");
        return (int)index;
    }

    private static Vector3 CreateFallbackTangent(Vector3 normal)
    {
        Vector3 axis = MathF.Abs(normal.Y) < 0.999f ? Vector3.Up : Vector3.Right;
        Vector3 tangent = Vector3.Cross(axis, normal);
        if (tangent.LengthSquared <= MathUtil.Epsilon * MathUtil.Epsilon)
            tangent = Vector3.Cross(Vector3.Forward, normal);
        return tangent.Normalized;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

}

public sealed class Mesh : IDisposable
{
    internal const uint DeformedVertexStride = 16;

    internal static Vector3[] BuildHullPoints(Vertex[] vertices)
    {
        if (vertices.Length == 0)
            return [];
        List<int> selected = [];
        for (int x = -1; x <= 1; x++)
        {
            for (int y = -1; y <= 1; y++)
            {
                for (int z = -1; z <= 1; z++)
                {
                    if (x == 0 && y == 0 && z == 0)
                        continue;
                    int best = 0;
                    float bestDot = float.NegativeInfinity;
                    for (int index = 0; index < vertices.Length; index++)
                    {
                        Vector3 position = vertices[index].Position;
                        float dot = position.X * x + position.Y * y + position.Z * z;
                        if (dot > bestDot)
                        {
                            bestDot = dot;
                            best = index;
                        }
                    }
                    if (!selected.Contains(best))
                        selected.Add(best);
                }
            }
        }
        Vector3[] points = new Vector3[selected.Count];
        for (int index = 0; index < selected.Count; index++)
            points[index] = vertices[selected[index]].Position;
        return points;
    }

    private readonly IDevice _device;
    private readonly List<(Mesh Mesh, float Error)> _lods = [];
    private float[]? _lodErrors;
    private bool _disposed;
    private bool _resourcesDisposed;
    private int _rayTracingReferences;
    internal Vertex[]? RayTracingVertices { get; }
    internal uint[]? RayTracingIndices { get; }
    private Vector3[]? _hullPoints;

    public ReadOnlySpan<Vector3> HullPoints => _hullPoints ?? [];

    public static void BuildPlanarHull(ReadOnlySpan<Vector3> points, Vector3 viewDirection, List<Vector2> destination)
    {
        destination.Clear();
        if (points.Length == 0)
            return;
        Vector3 view = viewDirection.LengthSquared > MathUtil.Epsilon ? viewDirection.Normalized : Vector3.Down;
        Vector3 axisU;
        Vector3 axisV;
        if (MathF.Abs(view.Y) > 0.999f)
        {
            axisU = new Vector3(1f, 0f, 0f);
            axisV = new Vector3(0f, 0f, 1f);
        }
        else
        {
            Vector3 helper = MathF.Abs(view.Z) < 0.999f ? new Vector3(0f, 0f, 1f) : new Vector3(1f, 0f, 0f);
            axisU = Vector3.Cross(view, helper).Normalized;
            axisV = Vector3.Cross(view, axisU).Normalized;
        }
        foreach (Vector3 point in points)
            destination.Add(new Vector2(Vector3.Dot(point, axisU), Vector3.Dot(point, axisV)));
        ConvexHull(destination);
    }

    private static void ConvexHull(List<Vector2> points)
    {
        points.Sort(static (left, right) => left.X != right.X ? left.X.CompareTo(right.X) : left.Y.CompareTo(right.Y));
        List<Vector2> hull = new(points.Count * 2);
        for (int index = 0; index < points.Count; index++)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], points[index]) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(points[index]);
        }
        int lowerSize = hull.Count + 1;
        for (int index = points.Count - 2; index >= 0; index--)
        {
            while (hull.Count >= lowerSize && Cross(hull[^2], hull[^1], points[index]) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(points[index]);
        }
        hull.RemoveAt(hull.Count - 1);
        points.Clear();
        points.AddRange(hull);
    }

    private static float Cross(Vector2 origin, Vector2 a, Vector2 b) =>
        (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);

    public PhysicsMeshData? GetPhysicsData()
    {
        if (RayTracingVertices is not { } vertices || RayTracingIndices is not { } indices)
            return null;
        Vector3[] positions = new Vector3[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            positions[i] = vertices[i].Position;
        return new PhysicsMeshData(positions, indices);
    }

    internal IDisposable RetainForRayTracing()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _rayTracingReferences++;
        return new MeshReference(this);
    }

    private sealed class MeshReference(Mesh mesh) : IDisposable
    {
        private Mesh? _mesh = mesh;

        public void Dispose()
        {
            if (_mesh is null)
                return;
            _mesh._rayTracingReferences--;
            if (_mesh._disposed && _mesh._rayTracingReferences == 0)
                _mesh.DisposeResources();
            _mesh = null;
        }
    }

    private void DisposeResources()
    {
        if (_resourcesDisposed)
            return;
        _resourcesDisposed = true;
        VertexBuffer.Dispose();
        IndexBuffer.Dispose();
        SkinningSourceBuffer?.Dispose();
    }

    public int LodCount => _lods.Count + 1;

    public ReadOnlySpan<float> LodErrors => _lodErrors ??= BuildLodErrors();

    private float[] BuildLodErrors()
    {
        float[] errors = new float[_lods.Count + 1];
        for (int index = 0; index < _lods.Count; index++)
            errors[index + 1] = _lods[index].Error;
        return errors;
    }

    public float GetLodError(int level) => level == 0 ? 0 : _lods[level - 1].Error;

    public Mesh GetLod(int level) => level == 0 ? this : _lods[level - 1].Mesh;

    public void AddLod(Vertex[] vertices, uint[] indices, float error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        float previousError = _lods.Count == 0 ? 0 : _lods[^1].Error;
        uint previousCount = _lods.Count == 0 ? IndexCount : _lods[^1].Mesh.IndexCount;
        if (!float.IsFinite(error) || error < previousError || indices.Length >= previousCount)
            throw new ArgumentException("LOD must reduce geometry with a finite nondecreasing error.");
        Mesh level = new(_device, vertices, indices, "LOD");
        _lods.Add((level, error));
        _lodErrors = null;
    }

    public void AddLod(Vertex[] vertices, uint[] indices, Engine.Animation.SkinWeights? skin, float error)
    {
        if (skin is null)
        {
            AddLod(vertices, indices, error);
            return;
        }
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsSkinned)
            throw new InvalidOperationException("Only a skinned mesh can receive skinned LOD levels.");
        if (skin.VertexCount != vertices.Length)
            throw new ArgumentException("Skin weights must cover every LOD vertex.", nameof(skin));
        float previousError = _lods.Count == 0 ? 0 : _lods[^1].Error;
        uint previousCount = _lods.Count == 0 ? IndexCount : _lods[^1].Mesh.IndexCount;
        if (!float.IsFinite(error) || error < previousError || indices.Length >= previousCount)
            throw new ArgumentException("LOD must reduce geometry with a finite nondecreasing error.");
        Mesh level = new(_device, vertices, indices, PackSkinningSource(vertices, skin), "LOD");
        _lods.Add((level, error));
        _lodErrors = null;
    }

    public IBuffer VertexBuffer { get; }

    public IBuffer IndexBuffer { get; }

    public IBuffer? SkinningSourceBuffer { get; }

    public bool IsSkinned => SkinningSourceBuffer is not null;

    public int VertexGeneration { get; private set; }

    internal void MarkVertexBufferWritten() =>
        VertexGeneration = VertexGeneration == int.MaxValue ? 1 : VertexGeneration + 1;

    public uint IndexCount { get; }

    public int TriangleCount => checked((int)(IndexCount / 3));

    public int VertexCount { get; }

    public Vector3 BoundsMin { get; }

    public Vector3 BoundsMax { get; }

    public Mesh(IDevice device, Vertex[] vertices, uint[] indices, string debugName)
        : this(device, vertices, indices, null, debugName)
    {
    }

    public Mesh(IDevice device, Vertex[] vertices, uint[] indices, SkinnedVertexSource[]? skinningSource, string debugName)
    {
        _device = device;
        if (skinningSource is not null && skinningSource.Length != vertices.Length)
            throw new ArgumentException("Skinning source count must match the vertex count.", nameof(skinningSource));
        if (device.Features.SupportsAccelerationStructures)
        {
            RayTracingVertices = (Vertex[])vertices.Clone();
            RayTracingIndices = (uint[])indices.Clone();
        }
        IndexCount = (uint)indices.Length;
        VertexCount = vertices.Length;
        if (vertices.Length > 0)
        {
            Vector3 minimum = vertices[0].Position;
            Vector3 maximum = vertices[0].Position;
            foreach (Vertex vertex in vertices)
            {
                minimum = Vector3.Min(minimum, vertex.Position);
                maximum = Vector3.Max(maximum, vertex.Position);
            }
            BoundsMin = minimum;
            BoundsMax = maximum;
            _hullPoints = BuildHullPoints(vertices);
        }
        VertexBuffer = device.CreateBuffer(new BufferDescription
        {
            Size = checked((ulong)vertices.Length * (ulong)Marshal.SizeOf<Vertex>()),
            Usage = BufferUsage.Vertex | BufferUsage.TransferDestination
                | (skinningSource is not null ? BufferUsage.Storage : BufferUsage.None)
                | (device.Features.SupportsAccelerationStructures ? BufferUsage.DeviceAddress | BufferUsage.AccelerationStructureBuildInput | BufferUsage.Storage : BufferUsage.None),
            ElementStride = skinningSource is not null ? DeformedVertexStride : 0u,
            Memory = MemoryUsage.GpuOnly,
        });
        try
        {
            IndexBuffer = device.CreateBuffer(new BufferDescription
            {
                Size = checked((ulong)indices.Length * sizeof(uint)),
                Usage = BufferUsage.Index | BufferUsage.TransferDestination
                    | (device.Features.SupportsAccelerationStructures ? BufferUsage.DeviceAddress | BufferUsage.AccelerationStructureBuildInput | BufferUsage.Storage : BufferUsage.None),
                Memory = MemoryUsage.GpuOnly,
            });
            try
            {
                if (skinningSource is not null)
                {
                    SkinningSourceBuffer = device.CreateBuffer(new BufferDescription
                    {
                        Size = checked((ulong)skinningSource.Length * SkinnedVertexSource.SizeInBytes),
                        Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
                        ElementStride = (uint)SkinnedVertexSource.SizeInBytes,
                        Memory = MemoryUsage.GpuOnly,
                    });
                }
                device.UploadBufferData(VertexBuffer, MemoryMarshal.AsBytes(vertices.AsSpan()));
                device.UploadBufferData(IndexBuffer, MemoryMarshal.AsBytes(indices.AsSpan()));
                if (SkinningSourceBuffer is not null)
                    device.UploadBufferData(SkinningSourceBuffer, MemoryMarshal.AsBytes(skinningSource.AsSpan()));
            }
            catch
            {
                SkinningSourceBuffer?.Dispose();
                IndexBuffer.Dispose();
                throw;
            }
        }
        catch
        {
            VertexBuffer.Dispose();
            throw;
        }
    }

    public static SkinnedVertexSource[] PackSkinningSource(Vertex[] vertices, SkinWeights skin, ReadOnlySpan<int> sourceIndices = default)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(skin);
        if (sourceIndices.IsEmpty && skin.VertexCount != vertices.Length)
            throw new ArgumentException("Skin weights must cover every vertex.", nameof(skin));
        if (!sourceIndices.IsEmpty && sourceIndices.Length != vertices.Length)
            throw new ArgumentException("Source index map must cover every vertex.", nameof(sourceIndices));
        SkinnedVertexSource[] sources = new SkinnedVertexSource[vertices.Length];
        ReadOnlySpan<ushort> jointIndices = skin.JointIndices;
        ReadOnlySpan<float> weights = skin.Weights;
        for (int index = 0; index < vertices.Length; index++)
        {
            Vertex vertex = vertices[index];
            int source = sourceIndices.IsEmpty ? index : sourceIndices[index];
            if (source < 0 || source >= skin.VertexCount)
                throw new ArgumentOutOfRangeException(nameof(sourceIndices), "Source index is outside the skin weights.");
            int offset = source * SkinWeights.InfluencesPerVertex;
            sources[index] = new SkinnedVertexSource
            {
                PositionUv = new Vector4(vertex.Position, vertex.UV.X),
                NormalUv = new Vector4(vertex.Normal, vertex.UV.Y),
                Tangent = vertex.Tangent,
                BoneIndices = new Vector4(jointIndices[offset], jointIndices[offset + 1], jointIndices[offset + 2], jointIndices[offset + 3]),
                BoneWeights = new Vector4(weights[offset], weights[offset + 1], weights[offset + 2], weights[offset + 3]),
            };
        }
        return sources;
    }

    public static unsafe byte[] BytesOf<T>(T[] array) where T : unmanaged
    {
        byte[] bytes = new byte[array.Length * sizeof(T)];
        fixed (T* source = array)
            fixed (byte* destination = bytes)
                Buffer.MemoryCopy(source, destination, bytes.Length, bytes.Length);
        return bytes;
    }

    public void Draw(ICommandBuffer commandBuffer)
    {
        commandBuffer.BindVertexBuffer(0, VertexBuffer);
        commandBuffer.BindIndexBuffer(IndexBuffer, IndexType.UInt32);
        commandBuffer.DrawIndexed(IndexCount);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var level in _lods)
            level.Mesh.Dispose();
        _lods.Clear();
        if (_rayTracingReferences == 0)
            DisposeResources();
    }
}
