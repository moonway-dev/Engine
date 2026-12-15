using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public readonly struct DecalTrailSegment
{
    public DecalTrailSegment(Vector3 start, Vector3 end) : this(start, end, 1f, false) { }

    internal DecalTrailSegment(Vector3 start, Vector3 end, float strength, bool joinsPrevious)
    {
        Start = start;
        End = end;
        Strength = strength;
        JoinsPrevious = joinsPrevious;
    }

    public Vector3 Start { get; }
    public Vector3 End { get; }
    public float Strength { get; }
    internal bool JoinsPrevious { get; }
}

[InspectorTooltip("Stores a sequence of world-space segments for a projected trail.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed class DecalTrail : Component
{
    private readonly List<DecalTrailSegment> _segments = [];
    private readonly List<DecalTrailChunk> _chunks = [];
    private bool _hasPreviousPoint;
    private bool _canJoin;
    private Vector3 _previousPoint;

    [InspectorGroup("Trail")]
    [InspectorAssetDrop("Material")]
    public AssetReference MaterialAsset { get; set; }

    [InspectorGroup("Trail")]
    [InspectorColor]
    public Color Color { get; set; } = Color.White;

    [InspectorGroup("Trail")]
    [InspectorRange(0.001f, 10f)]
    public float Width { get; set; } = 0.2f;

    [InspectorGroup("Trail")]
    [InspectorRange(0f, 1f)]
    public float Opacity { get; set; } = 1f;

    [SceneIgnore]
    [InspectorHidden]
    public IReadOnlyList<DecalTrailSegment> Segments => _segments;

    internal IReadOnlyList<DecalTrailChunk> Chunks => _chunks;
    internal float HalfWidth => MathF.Max(0.001f, Width) * 0.5f;

    public void AddPoint(Vector3 worldPosition) => AddPoint(worldPosition, 1f);

    public void AddPoint(Vector3 worldPosition, float strength)
    {
        if (_hasPreviousPoint)
            AddSegment(_previousPoint, worldPosition, strength);
        else
        {
            _previousPoint = worldPosition;
            _hasPreviousPoint = true;
        }
    }

    public void AddSegment(Vector3 worldStart, Vector3 worldEnd) => AddSegment(worldStart, worldEnd, 1f);

    public void AddSegment(Vector3 worldStart, Vector3 worldEnd, float strength)
    {
        Vector3 delta = worldEnd - worldStart;
        if (!float.IsFinite(delta.LengthSquared) || !float.IsFinite(strength))
        {
            Break();
            return;
        }
        if (delta.LengthSquared < 0.000001f || Vector3.Cross(Vector3.Up, delta).LengthSquared < 1e-12f)
            return;

        bool join = _canJoin && Vector3.DistanceSquared(_previousPoint, worldStart) < 0.000001f;
        if (_chunks.Count == 0 || !_chunks[^1].CanAppend(worldStart, worldEnd))
        {
            if (join)
                _chunks[^1].Revision++;
            _chunks.Add(new DecalTrailChunk(_segments.Count, worldStart));
        }
        _segments.Add(new DecalTrailSegment(worldStart, worldEnd, Math.Clamp(strength, 0f, 1f), join));
        _chunks[^1].Append(worldStart, worldEnd);
        _previousPoint = worldEnd;
        _hasPreviousPoint = true;
        _canJoin = true;
    }

    public void Break()
    {
        _hasPreviousPoint = false;
        _canJoin = false;
    }

    public void Clear()
    {
        _segments.Clear();
        _chunks.Clear();
        Break();
    }
}
