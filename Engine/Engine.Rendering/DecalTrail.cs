using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public readonly struct DecalTrailSegment
{
    public DecalTrailSegment(Vector3 start, Vector3 end)
    {
        Start = start;
        End = end;
    }

    public Vector3 Start { get; }
    public Vector3 End { get; }
}

[InspectorTooltip("Stores a sequence of world-space segments for a projected trail.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed class DecalTrail : Component
{
    private readonly List<DecalTrailSegment> _segments = [];
    private bool _hasPreviousPoint;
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

    public void AddPoint(Vector3 worldPosition)
    {
        if (_hasPreviousPoint)
            AddSegment(_previousPoint, worldPosition);
        _previousPoint = worldPosition;
        _hasPreviousPoint = true;
    }

    public void AddSegment(Vector3 worldStart, Vector3 worldEnd)
    {
        _segments.Add(new DecalTrailSegment(worldStart, worldEnd));
        _previousPoint = worldEnd;
        _hasPreviousPoint = true;
    }

    public void Break()
    {
        _hasPreviousPoint = false;
    }

    public void Clear()
    {
        _segments.Clear();
        _hasPreviousPoint = false;
    }

}
