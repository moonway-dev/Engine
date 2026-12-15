using Engine.Editor.Documents;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Camera = Engine.Rendering.Camera;

namespace Engine.Editor;

internal sealed partial class EditorSceneHandles(SceneDocument document, Camera camera) : SceneHandles
{
    private readonly record struct Control(Guid Owner, string Id);
    private readonly record struct Handle(Control Key, Vector3 Position, Vector3 Axis, Quaternion Rotation, float Size);
    private readonly Camera _camera = camera;
    private readonly SceneDocument _document = document;
    private Vector2 _size;
    private Vector2 _mouse;
    private Vector2 _grab;
    private Matrix4x4 _projection;
    private float _pixelScale;
    private PickingRay _ray;
    private PickingRay _startRay;
    private Guid _owner;
    private float _distance;
    private Handle? _candidate;
    private Handle? _active;
    private Control? _hover;
    private bool _visited;
    private bool _canPick;
    private bool _moved;

    public override Vector3 RayOrigin => _ray.Origin;
    public override Vector3 RayDirection => _ray.Direction;
    public override bool IsDragging => _active?.Key.Owner == _owner;
    public override bool IsActive(string id) => _active?.Key == new Control(_owner, id);
    internal bool Captured => _active.HasValue;
    internal bool EditingTransform => _active?.Key.Owner == Guid.Empty;

    internal void Begin(Vector2 size, Vector2 mouse, bool canPick)
    {
        _overlay.Clear();
        _depth.Clear();
        _size = size;
        _mouse = mouse;
        _canPick = canPick;
        if (!canPick)
            _hover = null;
        _projection = _camera.ViewProjection;
        _pixelScale = 2f * MathF.Tan(_camera.FieldOfViewY * 0.5f) / size.Y;
        _ray = ScenePicking.CreateRay(_camera, new Vector2(mouse.X / size.X, mouse.Y / size.Y));
        _candidate = null;
        _distance = float.PositiveInfinity;
        _visited = false;
        _moved = false;
        SetOwner(Guid.Empty);
    }

    internal void SetOwner(Guid id)
    {
        _owner = id;
        Color = Color.White;
        DepthTest = false;
    }

    internal bool End(bool clicked, bool down)
    {
        _hover = _candidate?.Key;
        if (_active.HasValue)
        {
            if (!_visited || !down)
            {
                _active = null;
                FinishEdits(_visited);
            }
            return true;
        }
        if (!clicked || !down || _candidate is null)
            return false;
        _active = _candidate;
        _grab = _mouse;
        _startRay = _ray;
        return true;
    }

    internal void Cancel(bool restore = true)
    {
        _overlay.Clear();
        _depth.Clear();
        _active = null;
        _hover = null;
        if (restore)
            FinishEdits(false);
        else
            _edits.Clear();
    }

    private void Pick(Handle handle, float distance, float threshold)
    {
        if (_active.HasValue || !_canPick || !(distance < threshold && distance < _distance))
            return;
        _distance = distance;
        _candidate = handle;
    }

    private bool Project(Vector3 point, out Vector2 screen)
    {
        Vector4 clip = Vector4.Transform(new Vector4(point, 1f), _projection);
        screen = default;
        if (!(clip.W > MathUtil.Epsilon && clip.Z >= 0f && clip.Z <= clip.W))
            return false;
        screen = (new Vector2(clip.X, clip.Y) / clip.W + Vector2.One) * _size * 0.5f;
        return true;
    }

    private float DistanceToEdge(Vector3 start, Vector3 end)
    {
        if (!Project(start, out Vector2 a) || !Project(end, out Vector2 b))
            return float.PositiveInfinity;
        Vector2 edge = b - a;
        float t = Math.Clamp(Vector2.Dot(_mouse - a, edge) / MathF.Max(edge.LengthSquared, 1e-6f), 0f, 1f);
        return Vector2.Distance(_mouse, a + t * edge);
    }

    private Color Highlight(Control key)
    {
        Color previous = Color;
        if ((_active?.Key ?? _hover) == key)
            Color = Color.Yellow;
        return previous;
    }

    private bool Dragging(Control key)
    {
        if (_active?.Key != key)
            return false;
        _visited = true;
        _moved = true;
        return true;
    }

    public override Vector3 Slider(string id, Vector3 position, Vector3 direction, float size = 0f, HandleCap cap = HandleCap.Arrow)
    {
        Vector3 axis = direction.Normalized;
        if (axis.LengthSquared < MathUtil.Epsilon)
            return position;
        Control key = new(_owner, id);
        if (size <= 0f)
            size = GetHandleSize(position);
        if (Dragging(key))
        {
            Handle handle = _active!.Value;
            axis = handle.Axis;
            size = handle.Size;
            Vector3 normal = _startRay.Direction - axis * Vector3.Dot(_startRay.Direction, axis);
            if (TryGetPlanePoint(handle.Position, normal, out Vector3 current) && TryStartPoint(handle.Position, normal, out Vector3 start))
                position = handle.Position + axis * Vector3.Dot(current - start, axis);
        }
        Vector3 end = position + axis * size;
        if (!Project(position, out Vector2 origin) || !Project(end, out Vector2 endpoint) || Vector2.DistanceSquared(origin, endpoint) < 36f)
            return position;
        Pick(new(key, position, axis, default, size), DistanceToEdge(position, end), 11f);
        Color previous = Highlight(key);
        if (cap == HandleCap.Arrow)
            Arrow(position, end);
        else
        {
            Line(position, end, 3f);
            Cube(end, Quaternion.Identity, GetHandleSize(end, 10f));
        }
        Color = previous;
        return position;
    }

    private bool TryStartPoint(Vector3 center, Vector3 axis, out Vector3 point)
    {
        float denominator = Vector3.Dot(_startRay.Direction, axis);
        point = default;
        if (MathF.Abs(denominator) < 1e-5f)
            return false;
        float distance = Vector3.Dot(center - _startRay.Origin, axis) / denominator;
        point = _startRay.Origin + _startRay.Direction * distance;
        return distance >= 0f;
    }

    public override Vector3 PlaneHandle(string id, Vector3 position, Vector3 normal, float size = 0f)
    {
        Control key = new(_owner, id);
        Vector3 axis = normal.Normalized;
        if (axis.LengthSquared < MathUtil.Epsilon)
            return position;
        if (size <= 0f)
            size = GetHandleSize(position, 14f);
        if (Dragging(key))
        {
            Handle handle = _active!.Value;
            axis = handle.Axis;
            size = handle.Size;
            if (TryGetPlanePoint(handle.Position, axis, out Vector3 current) && TryStartPoint(handle.Position, axis, out Vector3 start))
                position = handle.Position + (current - start);
        }
        var (u, v) = Basis(axis);
        if (TryGetPlanePoint(position, axis, out Vector3 hit))
        {
            float edge = MathF.Max(MathF.Abs(Vector3.Dot(hit - position, u)), MathF.Abs(Vector3.Dot(hit - position, v)));
            if (edge <= size * 0.5f)
                Pick(new(key, position, axis, default, size), 0f, 1f);
        }
        Color previous = Highlight(key);
        u *= size * 0.5f;
        v *= size * 0.5f;
        Quad(position - u - v, position + u - v, position + u + v, position - u + v);
        Color = previous;
        return position;
    }

    public override Quaternion RotationHandle(string id, Vector3 center, Vector3 axis, Quaternion rotation, float radius = 0f)
    {
        Control key = new(_owner, id);
        axis = axis.Normalized;
        if (radius <= 0f)
            radius = GetHandleSize(center);
        bool dragging = Dragging(key);
        if (dragging)
        {
            Handle handle = _active!.Value;
            center = handle.Position;
            axis = handle.Axis;
            radius = handle.Size;
            float angle = 0f;
            if (TryGetPlanePoint(center, axis, out Vector3 point) && TryStartPoint(center, axis, out Vector3 start))
            {
                Vector3 from = start - center;
                Vector3 to = point - center;
                angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to));
            }
            else if (Project(center, out Vector2 origin))
            {
                Vector2 from = _grab - origin;
                Vector2 to = _mouse - origin;
                angle = MathF.Atan2(Vector2.Cross(from, to), Vector2.Dot(from, to));
            }
            rotation = Quaternion.FromAxisAngle(axis, angle) * handle.Rotation;
        }
        Color previous = Highlight(key);
        float distance = Ring(center, axis, radius, dragging ? 3.5f : 2.5f, _canPick && !_active.HasValue);
        Pick(new(key, center, axis, rotation, radius), distance, 8f);
        Color = previous;
        return rotation;
    }
}
