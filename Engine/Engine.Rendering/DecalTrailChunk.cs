using Engine.Mathematics;

namespace Engine.Rendering;

internal sealed class DecalTrailChunk(int first, Vector3 start)
{
    internal const int Capacity = 128;
    internal const int VerticesPerSegment = 6;
    internal const int VertexCapacity = Capacity * VerticesPerSegment;
    private const float MaxSpan = 16f;
    private static readonly Vector3 Lift = Vector3.Up * 0.015f;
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
        Vector3 padding = new(halfWidth, 0f, halfWidth);
        return FrustumCulling.IsVisible(_min + Lift - padding, _max + Lift + padding, viewProjection);
    }

    internal void WriteVertices(DecalTrail trail, int from, Span<ParticleTrailVertex> destination)
    {
        var segments = trail.Segments;
        float width = trail.HalfWidth;
        for (int i = First + from; i < First + Count; i++)
        {
            DecalTrailSegment segment = segments[i];
            Vector3 side = Side(segment);
            Vector3 startSide = segment.JoinsPrevious ? Join(side, Side(segments[i - 1])) : side;
            Vector3 endSide = i + 1 < segments.Count && segments[i + 1].JoinsPrevious ? Join(side, Side(segments[i + 1])) : side;
            Color tint = new(1f, 1f, 1f, segment.Strength);
            destination[0] = new() { Position = segment.Start + startSide * width + Lift, Color = tint, Uv = new Vector2(0, 0) };
            destination[1] = new() { Position = segment.Start - startSide * width + Lift, Color = tint, Uv = new Vector2(1, 0) };
            destination[2] = new() { Position = segment.End - endSide * width + Lift, Color = tint, Uv = new Vector2(1, 1) };
            destination[3] = destination[0];
            destination[4] = destination[2];
            destination[5] = new() { Position = segment.End + endSide * width + Lift, Color = tint, Uv = new Vector2(0, 1) };
            destination = destination[VerticesPerSegment..];
        }
    }

    private static Vector3 Side(DecalTrailSegment segment) => Vector3.Cross(Vector3.Up, segment.End - segment.Start).Normalized;

    private static Vector3 Join(Vector3 side, Vector3 other)
    {
        Vector3 combined = side + other;
        return combined.LengthSquared > 0.000001f ? combined.Normalized : side;
    }
}
