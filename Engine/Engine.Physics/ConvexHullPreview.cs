using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Engine.Mathematics;
using Engine.Scene;
using NV = System.Numerics.Vector3;

namespace Engine.Physics;

internal static class ConvexHullPreview
{
    private const int MaxCachedHulls = 16;

    private static readonly Dictionary<(PhysicsMeshData Mesh, Vector3 Scale), PreviewHull> Cache = [];

    internal readonly record struct PreviewHull(Vector3 Center, Vector3[] EdgeSegments);

    public static PreviewHull Get(PhysicsMeshData mesh, Vector3 scale)
    {
        if (Cache.TryGetValue((mesh, scale), out PreviewHull cached))
            return cached;
        PreviewHull preview = Build(mesh, scale);
        if (Cache.Count >= MaxCachedHulls)
            Cache.Clear();
        Cache[(mesh, scale)] = preview;
        return preview;
    }

    internal static NV[] ReducePoints(NV[] points)
    {
        const int targetPoints = 128;
        if (points.Length <= targetPoints)
            return points;
        NV minimum = points[0];
        NV maximum = points[0];
        foreach (NV point in points)
        {
            minimum = NV.Min(minimum, point);
            maximum = NV.Max(maximum, point);
        }
        NV extent = maximum - minimum;
        float size = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
        if (!float.IsFinite(size) || size <= 0f)
            return points;
        NV center = (minimum + maximum) * 0.5f;
        float cell = MathF.Max(size / 32f, 1e-4f);
        NV[] reduced = Reduce(points, minimum, center, cell);
        while (reduced.Length > targetPoints && cell < size)
        {
            cell *= 1.5f;
            reduced = Reduce(points, minimum, center, cell);
        }
        return reduced;
    }

    private static NV[] Reduce(NV[] points, NV minimum, NV center, float cell)
    {
        Dictionary<(int X, int Y, int Z), NV> buckets = [];
        foreach (NV point in points)
        {
            var key = (
                (int)MathF.Floor((point.X - minimum.X) / cell),
                (int)MathF.Floor((point.Y - minimum.Y) / cell),
                (int)MathF.Floor((point.Z - minimum.Z) / cell));
            if (!buckets.TryGetValue(key, out NV existing)
                || NV.DistanceSquared(point, center) > NV.DistanceSquared(existing, center))
                buckets[key] = point;
        }
        return buckets.Count >= points.Length ? points : [.. buckets.Values];
    }

    private static PreviewHull Build(PhysicsMeshData mesh, Vector3 scale)
    {
        try
        {
            NV[] points = new NV[mesh.Vertices.Length];
            for (int index = 0; index < points.Length; index++)
                points[index] = new NV(
                    mesh.Vertices[index].X * scale.X,
                    mesh.Vertices[index].Y * scale.Y,
                    mesh.Vertices[index].Z * scale.Z);
            points = ReducePoints(points);
            BufferPool pool = new();
            try
            {
                ConvexHullHelper.CreateShape(points.AsSpan(), pool, out NV hullCenter, out ConvexHull hull);
                List<Vector3> segments = [];
                int faceCount = hull.FaceToVertexIndicesStart.Length;
                for (int face = 0; face < faceCount; face++)
                {
                    hull.GetVertexIndicesForFace(face, out Buffer<HullVertexIndex> vertices);
                    for (int index = 0; index < vertices.Length; index++)
                    {
                        hull.GetPoint(vertices[index], out NV start);
                        hull.GetPoint(vertices[(index + 1) % vertices.Length], out NV end);
                        segments.Add(new Vector3(start.X, start.Y, start.Z));
                        segments.Add(new Vector3(end.X, end.Y, end.Z));
                    }
                }
                return new PreviewHull(new Vector3(hullCenter.X, hullCenter.Y, hullCenter.Z), [.. segments]);
            }
            finally
            {
                pool.Clear();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new PreviewHull(Vector3.Zero, []);
        }
    }
}