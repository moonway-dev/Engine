using Engine.Mathematics;

namespace Engine.Rendering;

internal sealed class DecalTrailChunk(int first, Vector3 start)
{
    internal const int Capacity = 128;
    internal const int VerticesPerSegment = 6;
    internal const int VertexCapacity = Capacity * VerticesPerSegment;
    private const float MaxSpan = 16f;
    private const float Lift = 0.002f;
    private Vector3 _min = start;
    private Vector3 _max = start;

    internal int First { get; } = first;
    internal int Count { get; private set; }
    internal int Revision { get; set; }

    internal bool CanAppend(Vector3 a, Vector3 b)
    {
        if (Count == Capacity)
            return false;
        Vector3 size = Vector3.Max(_max, Vector3.Max(a, b)) - Vector3.Min(_min, Vector3.Min(a, b));
        return size.X <= MaxSpan && size.Y <= MaxSpan && size.Z <= MaxSpan;
    }

    internal void Append(Vector3 a, Vector3 b)
    {
        _min = Vector3.Min(_min, Vector3.Min(a, b));
        _max = Vector3.Max(_max, Vector3.Max(a, b));
        Count++;
        Revision++;
    }

    internal bool IsVisible(float halfWidth, in Matrix4x4 viewProjection)
    {
        Vector3 padding = Vector3.One * (halfWidth + Lift);
        return FrustumCulling.IsVisible(_min - padding, _max + padding, viewProjection);
    }

    internal void WriteVertices(DecalTrail trail, int from, Span<ParticleTrailVertex> destination)
    {
        var segments = trail.Segments;
        float width = trail.HalfWidth;
        for (int i = First + from; i < First + Count; i++)
        {
            DecalTrailSegment segment = segments[i];
            Vector3 direction = segment.End - segment.Start;
            Vector3 startSide = Vector3.Cross(segment.StartNormal, direction).Normalized;
            Vector3 endSide = Vector3.Cross(segment.EndNormal, direction).Normalized;
            if (segment.JoinsPrevious)
                startSide = Join(startSide, Side(segments[i - 1], segment.StartNormal));
            if (i + 1 < segments.Count && segments[i + 1].JoinsPrevious)
                endSide = Join(endSide, Side(segments[i + 1], segment.EndNormal));
            Vector3 start = segment.Start + segment.StartNormal * Lift;
            Vector3 end = segment.End + segment.EndNormal * Lift;
            Color tint = new(1f, 1f, 1f, segment.Strength);
            destination[0] = new() { Position = start + startSide * width, Color = tint, Uv = new Vector2(0, 0) };
            destination[1] = new() { Position = start - startSide * width, Color = tint, Uv = new Vector2(1, 0) };
            destination[2] = new() { Position = end - endSide * width, Color = tint, Uv = new Vector2(1, 1) };
            destination[3] = destination[0];
            destination[4] = destination[2];
            destination[5] = new() { Position = end + endSide * width, Color = tint, Uv = new Vector2(0, 1) };
            destination = destination[VerticesPerSegment..];
        }
    }

    private static Vector3 Side(DecalTrailSegment segment, Vector3 normal) => Vector3.Cross(normal, segment.End - segment.Start).Normalized;

    private static Vector3 Join(Vector3 side, Vector3 other)
    {
        Vector3 combined = side + other;
        return combined.LengthSquared > 0.000001f ? combined.Normalized : side;
    }
}
