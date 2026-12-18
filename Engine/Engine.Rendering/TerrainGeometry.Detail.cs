using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

internal sealed class TerrainDetailGeometry : IDisposable
{
    internal readonly record struct Selection(Mesh Mesh, IBuffer Offsets, float Morph);
    public required Mesh[] Levels;
    public required IBuffer[] Offsets;
    public required float[] Errors;

    public Selection Select(Camera camera, Size2D extent, in Matrix4x4 model, float maximumPixels)
    {
        float scale = AdaptiveDetail.MaximumScale(model);
        Vector3 center = Vector3.TransformPoint((Levels[0].BoundsMin + Levels[0].BoundsMax) * 0.5f, model);
        float radius = (Levels[0].BoundsMax - Levels[0].BoundsMin).Length * 0.5f * scale;
        float projection = scale * AdaptiveDetail.PixelsPerUnit(camera, extent);
        float budget = float.IsFinite(maximumPixels) ? MathF.Max(maximumPixels, 0.1f) : 1f;
        int level = 0;
        float pixels = 0f;
        while (level + 1 < Levels.Length)
        {
            pixels = AdaptiveDetail.ProjectedError(Errors[level + 1], projection, center, radius,
                camera.Position, camera.Forward, camera.NearPlane);
            if (pixels > budget)
                break;
            level++;
        }
        float morph = level + 1 < Levels.Length ? Math.Clamp(2f - pixels / budget, 0f, 1f) : 0f;
        return new(Levels[level], Offsets[level], morph);
    }

    public void Dispose()
    {
        for (int i = 1; i < Levels.Length; i++)
            Levels[i].Dispose();
        foreach (IBuffer buffer in Offsets)
            buffer.Dispose();
    }
}

public static partial class TerrainGeometry
{
    internal static TerrainDetailGeometry BuildDetail(IDevice device, Terrain terrain, int chunkX, int chunkZ, Mesh full, Vertex[] fullVertices)
    {
        TerrainData data = terrain.Data!;
        int span = Math.Clamp(terrain.ChunkResolution, 2, 1024);
        int startX = chunkX * span, startZ = chunkZ * span;
        int endX = Math.Min(startX + span, data.Width - 1), endZ = Math.Min(startZ + span, data.Depth - 1);
        int count = Math.Min(Math.Clamp(terrain.LodCount, 1, 11), 1 + (int)MathF.Ceiling(MathF.Log2(Math.Max(endX - startX, endZ - startZ))));
        Mesh[] levels = new Mesh[count];
        float[] errors = new float[count];
        IBuffer[] offsets = new IBuffer[count];
        levels[0] = full;
        try
        {
            SetDetailMorph(terrain, chunkX, chunkZ, fullVertices);
            offsets[0] = CreateOffsets(device, fullVertices, count > 1);
            for (int level = 1; level < count; level++)
            {
                BuildDetailLevel(terrain, startX, startZ, endX, endZ, level, level + 1 < count, out Vertex[] vertices, out uint[] indices);
                offsets[level] = CreateOffsets(device, vertices, level + 1 < count);
                levels[level] = new Mesh(device, vertices, indices, $"{full.DebugName} detail {level}", rayTracing: false);
                float error = 0f;
                for (int z = startZ; z <= endZ; z++)
                for (int x = startX; x <= endX; x++)
                    error = MathF.Max(error, MathF.Abs(data.GetHeight(x, z) - DetailHeight(data, startX, startZ, endX, endZ, level, x, z)) * MathF.Abs(terrain.HeightScale));
                errors[level] = MathF.Max(error, errors[level - 1] * 2f);
            }
            return new TerrainDetailGeometry { Levels = levels, Offsets = offsets, Errors = errors };
        }
        catch
        {
            for (int i = 1; i < levels.Length; i++)
                levels[i]?.Dispose();
            foreach (IBuffer? buffer in offsets)
                buffer?.Dispose();
            throw;
        }
    }

    private static IBuffer CreateOffsets(IDevice device, Vertex[] vertices, bool morph)
    {
        float[] values = new float[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            values[i] = morph ? vertices[i].Tangent.W : 0f;
            vertices[i].Tangent.W = 1f;
        }
        IBuffer buffer = device.CreateBuffer(new BufferDescription
        {
            Size = checked((ulong)values.Length * sizeof(float)),
            Usage = BufferUsage.Storage | BufferUsage.TransferDestination,
            Memory = MemoryUsage.GpuOnly,
            ElementStride = sizeof(float),
        });
        try
        {
            device.UploadBufferData(buffer, System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()));
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    internal static void SetDetailMorph(Terrain terrain, int chunkX, int chunkZ, Vertex[] vertices)
    {
        TerrainData data = terrain.Data!;
        int span = Math.Clamp(terrain.ChunkResolution, 2, 1024);
        int x0 = chunkX * span, z0 = chunkZ * span;
        int x1 = Math.Min(x0 + span, data.Width - 1), z1 = Math.Min(z0 + span, data.Depth - 1);
        for (int i = 0; i < vertices.Length; i++)
        {
            float x = MathF.Round(vertices[i].Position.X * (data.Width - 1) / terrain.SizeX);
            float z = MathF.Round(vertices[i].Position.Z * (data.Depth - 1) / terrain.SizeZ);
            vertices[i].Tangent.W = DetailHeight(data, x0, z0, x1, z1, 1, x, z) * terrain.HeightScale - vertices[i].Position.Y;
        }
    }

    internal static void BuildDetailLevel(Terrain terrain, int startX, int startZ, int endX, int endZ,
        int level, bool morph, out Vertex[] vertices, out uint[] indices)
    {
        TerrainData data = terrain.Data!;
        int step = 1 << level;
        List<Vertex> points = [];
        List<uint> triangles = [];
        Span<Vector2> perimeter = stackalloc Vector2[4100];
        for (int z = startZ; z < endZ; z += step)
        for (int x = startX; x < endX; x += step)
        {
            int right = Math.Min(x + step, endX), front = Math.Min(z + step, endZ);
            int n = CellPerimeter(x, z, right, front, startX, startZ, endX, endZ, perimeter);
            uint center = (uint)points.Count;
            Add((x + right) * 0.5f, (z + front) * 0.5f,
                (data.GetHeight(right, z) + data.GetHeight(x, front)) * 0.5f);
            for (int i = 0; i < n; i++)
                Add(perimeter[i].X, perimeter[i].Y, Height(data, perimeter[i].X, perimeter[i].Y));
            for (uint i = 0; i < n; i++)
            {
                triangles.Add(center);
                triangles.Add(center + 1 + i);
                triangles.Add(center + 1 + (i + 1) % (uint)n);
            }
        }
        vertices = points.ToArray();
        indices = triangles.ToArray();

        void Add(float x, float z, float height)
        {
            float sx = terrain.SizeX / (data.Width - 1), sz = terrain.SizeZ / (data.Depth - 1);
            float left = x - 1, right = x + 1;
            float back = z - 1, front = z + 1;
            float dx = (terrain.SampleHeightWithNeighbors(right, z, true) - terrain.SampleHeightWithNeighbors(left, z, true)) * terrain.HeightScale / MathF.Max((right - left) * sx, 1e-6f);
            float dz = (terrain.SampleHeightWithNeighbors(x, front, true) - terrain.SampleHeightWithNeighbors(x, back, true)) * terrain.HeightScale / MathF.Max((front - back) * sz, 1e-6f);
            float delta = morph ? (DetailHeight(data, startX, startZ, endX, endZ, level + 1, x, z) - height) * terrain.HeightScale : 0f;
            points.Add(new Vertex
            {
                Position = new Vector3(x * sx, height * terrain.HeightScale, z * sz),
                Normal = new Vector3(-dx, 1, -dz).Normalized,
                UV = new Vector2(((x - startX) / (endX - startX) * 127f + 0.5f) / 128f,
                    ((z - startZ) / (endZ - startZ) * 127f + 0.5f) / 128f),
                Tangent = new Vector4(1, dx, 0, delta),
            });
        }
    }

    internal static float DetailHeight(TerrainData data, int startX, int startZ, int endX, int endZ, int level, float x, float z)
    {
        int step = 1 << level;
        int x0 = Math.Min(startX + Math.Max(0, (int)(x - startX)) / step * step, endX - 1);
        int z0 = Math.Min(startZ + Math.Max(0, (int)(z - startZ)) / step * step, endZ - 1);
        x0 = startX + (x0 - startX) / step * step;
        z0 = startZ + (z0 - startZ) / step * step;
        int x1 = Math.Min(x0 + step, endX), z1 = Math.Min(z0 + step, endZ);
        float centerX = (x0 + x1) * 0.5f, centerZ = (z0 + z1) * 0.5f;
        float centerHeight = (data.GetHeight(x1, z0) + data.GetHeight(x0, z1)) * 0.5f;
        float dx = (x - centerX) / ((x1 - x0) * 0.5f);
        float dz = (z - centerZ) / ((z1 - z0) * 0.5f);
        float reach = MathF.Max(MathF.Abs(dx), MathF.Abs(dz));
        if (reach < 1e-6f)
            return centerHeight;
        float edgeX = Math.Clamp(centerX + (x - centerX) / reach, x0, x1);
        float edgeZ = Math.Clamp(centerZ + (z - centerZ) / reach, z0, z1);
        float edgeHeight;
        if (MathF.Abs(dx) > MathF.Abs(dz))
        {
            int edge = dx < 0 ? x0 : x1;
            edgeHeight = edge == startX || edge == endX ? Height(data, edge, edgeZ)
                : float.Lerp(data.GetHeight(edge, z0), data.GetHeight(edge, z1), (edgeZ - z0) / (z1 - z0));
        }
        else
        {
            int edge = dz < 0 ? z0 : z1;
            edgeHeight = edge == startZ || edge == endZ ? Height(data, edgeX, edge)
                : float.Lerp(data.GetHeight(x0, edge), data.GetHeight(x1, edge), (edgeX - x0) / (x1 - x0));
        }
        return float.Lerp(centerHeight, edgeHeight, reach);
    }

    private static int CellPerimeter(int x0, int z0, int x1, int z1, int startX, int startZ, int endX, int endZ, Span<Vector2> points)
    {
        int count = 0;
        int leftStep = x0 == startX ? 1 : z1 - z0;
        int frontStep = z1 == endZ ? 1 : x1 - x0;
        int rightStep = x1 == endX ? 1 : z1 - z0;
        int backStep = z0 == startZ ? 1 : x1 - x0;
        for (int z = z0; z < z1; z += leftStep) points[count++] = new Vector2(x0, z);
        for (int x = x0; x < x1; x += frontStep) points[count++] = new Vector2(x, z1);
        for (int z = z1; z > z0; z -= rightStep) points[count++] = new Vector2(x1, z);
        for (int x = x1; x > x0; x -= backStep) points[count++] = new Vector2(x, z0);
        return count;
    }

    private static float Height(TerrainData data, float x, float z) => data.SampleHeight(x / (data.Width - 1), z / (data.Depth - 1));
}
