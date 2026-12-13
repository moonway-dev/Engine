using RecursiveAI.OnePhysics;
using RecursiveAI.OneMath;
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

    internal static Vector3F[] HullPoints(PhysicsMeshData mesh, Vector3 scale)
    {
        var points = Array.ConvertAll(mesh.Vertices, v => new NV(v.X * scale.X, v.Y * scale.Y, v.Z * scale.Z));
        return Array.ConvertAll(ReducePoints(points), p => new Vector3F(p.X, p.Y, p.Z));
    }

    private static PreviewHull Build(PhysicsMeshData mesh, Vector3 scale)
    {
        try
        {
            var hull = ConvexHull3D.Build(HullPoints(mesh, scale));
            var center = hull.MassProperties.Center;
            List<Vector3> segments = [];
            foreach (var edge in hull.Edges)
            {
                var start = hull.Vertices[edge.Origin];
                var end = hull.Vertices[hull.Edges[edge.Next].Origin];
                segments.Add(new Vector3(start.X - center.X, start.Y - center.Y, start.Z - center.Z));
                segments.Add(new Vector3(end.X - center.X, end.Y - center.Y, end.Z - center.Z));
            }
            return new PreviewHull(new Vector3(center.X, center.Y, center.Z), [.. segments]);
        }
        catch (HullBuildException)
        {
            return new PreviewHull(Vector3.Zero, []);
        }
    }
}
