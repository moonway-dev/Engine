using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Camera = Engine.Rendering.Camera;

namespace Engine.Editor;

internal sealed class TransformGizmo(EditorContext context, Camera camera)
{
    private static readonly Color[] AxisColors = [new(0.88f, 0.12f, 0.12f), new(0.12f, 0.72f, 0.17f), new(0.1f, 0.36f, 0.95f)];
    private static readonly string[] Axes = ["X", "Y", "Z"];
    private readonly EditorSceneHandles _handles = new(context.Document, camera);
    private readonly TerrainSculptTool _terrainTool = new(context);
    private GizmoFrame _frame;
    private GameObject? _selection;
    private Vector3 _startPosition;
    private Vector3 _startScale;
    private float _length;

    public bool Captured => _handles.Captured;

    public void CancelDrag()
    {
        _handles.Cancel(_selection is not null && ReferenceEquals(_selection.Scene, context.Document.Scene));
        _terrainTool.Cancel();
        _selection = null;
    }

    public void Collect(List<SceneHandleVertex> overlay, List<SceneHandleVertex> depth)
    {
        if (_selection is not null && ReferenceEquals(_selection, context.Document.SelectedObject))
            _handles.Collect(overlay, depth);
    }

    public bool Update(Vector2 size, Vector2 mouse, bool hovered, bool clicked, bool down, bool cancel)
    {
        GameObject? selected = context.Document.SelectedObject;
        bool consumed = Captured;
        if (selected != _selection || cancel || size.X <= 0f || size.Y <= 0f)
            CancelDrag();
        if (selected is null || size.X <= 0f || size.Y <= 0f)
            return consumed;
        _selection = selected;
        _handles.Begin(size, mouse, hovered && !cancel);
        bool terrainMode = TerrainSculptTool.Enabled && selected.GetComponent<Terrain>() is { Data: not null } && !context.Document.IsPlaying;
        bool shift = ImGuiNET.ImGui.GetCurrentContext() != IntPtr.Zero && ImGuiNET.ImGui.GetIO().KeyShift;
        bool terrainConsumed = _terrainTool.Update(selected.GetComponent<Terrain>(), _handles, hovered, clicked, down, cancel, shift);
        if (!terrainMode)
            DrawTransform(selected.Transform);
        foreach (Component component in selected.Components)
        {
            if (!component.Enabled)
                continue;
            _handles.SetOwner(component.Id);
            try
            {
                if (component is Script { Instance: Engine.Scripting.ScriptBehaviour behaviour })
                    behaviour.OnSceneGUI(_handles);
                else
                    component.OnSceneGUI(_handles);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (_handles.IsDragging)
                    _handles.Cancel();
                context.Error = $"{component.ComponentTypeName}.OnSceneGUI: {exception.GetBaseException().Message}";
            }
        }
        return _handles.End(clicked && !cancel && !terrainMode, down) || terrainConsumed || consumed;
    }

    private void DrawTransform(Transform transform)
    {
        if (!_handles.EditingTransform)
        {
            _frame = new GizmoFrame(context.TransformMode, context.TransformSpace, transform.Rotation);
            _startPosition = transform.Position;
            _startScale = transform.LocalScale;
            _length = _handles.GetHandleSize(_startPosition);
        }
        if (Vector3.Dot(_startPosition - camera.Position, camera.Forward) <= camera.NearPlane)
            return;
        for (int i = 0; i < 3; i++)
        {
            Vector3 axis = _frame.Axis(i);
            _handles.Color = AxisColors[i];
            string id = Axes[i];
            if (_frame.Mode == TransformMode.Rotate)
            {
                Quaternion value = _handles.RotationHandle(id, _startPosition, axis, _frame.Rotation, _length);
                if (_handles.IsActive(id))
                {
                    Quaternion parent = transform.Parent?.Rotation ?? Quaternion.Identity;
                    _handles.SetValue(nameof(Transform.LocalRotation), parent.Inverse * value);
                }
            }
            else if (_frame.Mode == TransformMode.Scale)
            {
                Vector3 value = _handles.Slider(id, _startPosition, axis, _length, HandleCap.Cube);
                if (_handles.IsActive(id))
                {
                    float delta = Vector3.Dot(value - _startPosition, axis) / _length;
                    Vector3 localAxis = i == 0 ? Vector3.UnitX : i == 1 ? Vector3.UnitY : Vector3.UnitZ;
                    _handles.SetValue(nameof(Transform.LocalScale), EditorContext.ClampScale(_startScale + localAxis * delta));
                }
            }
            else
            {
                Vector3 value = _handles.Slider(id, transform.Position, axis, _length);
                if (_handles.IsActive(id))
                {
                    Vector3 local = transform.Parent is { } parent ? Vector3.TransformPoint(value, parent.WorldMatrix.Invert()) : value;
                    _handles.SetValue(nameof(Transform.LocalPosition), local);
                }
            }
        }
    }
}
