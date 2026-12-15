using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;
using Camera = Engine.Rendering.Camera;

namespace Engine.Tests.Rendering;

public sealed class SceneHandleInteractionTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;
    private readonly Camera _camera = new() { AspectRatio = 1f };
    private readonly EditorContext _context;
    private readonly GameObject _object;
    private readonly TransformGizmo _gizmo;

    public SceneHandleInteractionTests()
    {
        Scene.Scene scene = new("Handles");
        _context = new EditorContext(new SceneDocument(new DelegatingSceneHost(scene), scene), _directory);
        _object = scene.CreateObject("Test");
        _context.Document.Select(_object);
        _gizmo = new TransformGizmo(_context, _camera);
    }

    public void Dispose()
    {
        _context.Dispose();
        Directory.Delete(_directory, true);
    }

    private bool Update(float x, float y, bool click = false, bool down = true, bool cancel = false) =>
        _gizmo.Update(new Vector2(1000f), new Vector2(x, y), true, click, down, cancel);

    private sealed class Brush : Component
    {
        public float Radius { get; set; } = 1f;

        public override void OnSceneGUI(SceneHandles handles)
        {
            Vector3 center = Transform.Position;
            handles.Color = Color.Cyan;
            handles.DepthTest = true;
            handles.Circle(center, Vector3.UnitZ, Radius);
            handles.DepthTest = false;
            Vector3 edge = handles.Slider(nameof(Radius), center + Vector3.UnitX * Radius, Vector3.UnitX);
            handles.SetValue(nameof(Radius), MathF.Max(0.01f, edge.X - center.X));
        }
    }

    [Fact]
    public void BrushUsesWorldGeometryAndOneUndoForEntireGesture()
    {
        Brush brush = _object.AddComponent<Brush>();
        Assert.True(Update(720f, 500f, click: true));
        Update(745f, 500f);
        Update(785f, 500f);
        Assert.True(Update(800f, 500f, down: false));
        Assert.Null(_context.Error);
        float result = brush.Radius;
        Assert.InRange(result, 1.44f, 1.48f);
        Assert.Equal(Vector3.Zero, _object.Transform.Position);
        Assert.Equal(1, _context.Document.History.UndoCount);
        Assert.True(_context.Document.Undo());
        Assert.Equal(1f, brush.Radius);
        Assert.True(_context.Document.Redo());
        Assert.Equal(result, brush.Radius);
        List<SceneHandleVertex> overlay = [], depth = [];
        _gizmo.Collect(overlay, depth);
        Assert.NotEmpty(overlay);
        Assert.NotEmpty(depth);
        Assert.Equal(0, overlay.Count % 3);
        Assert.Equal(0, depth.Count % 3);
        Assert.All(depth, vertex => Assert.Equal(Color.Cyan.ToVector4(), vertex.Color));
    }

    [Fact]
    public void EscapeRestoresOriginalPositionEvenAfterLeavingViewport()
    {
        Assert.False(Update(100f, 100f, click: true));
        Assert.True(Update(560f, 500f, click: true));
        Assert.True(_gizmo.Update(new Vector2(1000f), new Vector2(1050f, 500f), false, false, true, false));
        Assert.True(_object.Transform.Position.X > 1f);
        Update(580f, 500f, cancel: true);
        Assert.Equal(Vector3.Zero, _object.Transform.LocalPosition);
        Assert.False(_gizmo.Captured);
        Assert.False(_context.Document.History.CanUndo);
    }

    [Theory]
    [InlineData(TransformMode.Translate)]
    [InlineData(TransformMode.Scale)]
    [InlineData(TransformMode.Rotate)]
    public void TransformDragEditsAndUndoesLocalValue(TransformMode mode)
    {
        _context.TransformMode = mode;
        GameObject parent = _object.Scene.CreateObject("Parent");
        parent.Transform.LocalScale = new Vector3(2f);
        _object.SetParent(parent);
        Matrix4x4 before = _object.Transform.WorldMatrix;
        if (mode == TransformMode.Rotate)
        {
            Assert.True(Update(564f, 436f, click: true));
            Update(436f, 436f, down: false);
            Assert.True(_object.Transform.Rotation.Rotate(Vector3.UnitX).Y > 0.9f);
        }
        else
        {
            Assert.True(Update(555f, 500f, click: true));
            Update(600f, 500f, down: false);
            if (mode == TransformMode.Translate)
                Assert.InRange(_object.Transform.LocalPosition.X, 0.12f, 0.14f);
            else
                Assert.InRange(_object.Transform.LocalScale.X, 1.49f, 1.51f);
        }
        Assert.True(_context.Document.Undo());
        Assert.Equal(before, _object.Transform.WorldMatrix);
    }

    [Fact]
    public void NavigationBlocksTransformShortcutsAndHighlightUntilRelease()
    {
        bool navigating = EditorOverlay.IsNavigating(true, false, false, true);
        Assert.True(navigating);
        Assert.True(EditorOverlay.IsNavigating(true, false, navigating, false));
        Assert.True(EditorOverlay.IsNavigating(true, true, false, false));
        Assert.False(EditorOverlay.IsNavigating(true, false, false, false));
        Editor.Input.EditorHotkeyService keys = new();
        EditorOverlay.RegisterTransformHotkeys(keys, _context, () => !navigating);
        _context.TransformMode = TransformMode.Rotate;
        foreach (var key in new[] { Platform.KeyCode.W, Platform.KeyCode.E, Platform.KeyCode.R })
            Assert.False(keys.TryHandle(key, Platform.KeyModifiers.None));
        Assert.Equal(TransformMode.Rotate, _context.TransformMode);
        navigating = EditorOverlay.IsNavigating(false, true, navigating, true);
        Assert.False(navigating);
        Assert.True(keys.TryHandle(Platform.KeyCode.W, Platform.KeyModifiers.None));
        Assert.Equal(TransformMode.Translate, _context.TransformMode);
        List<SceneHandleVertex> vertices = [];
        Update(555f, 500f);
        Update(555f, 500f);
        _gizmo.Collect(vertices, []);
        Assert.Contains(vertices, vertex => vertex.Color == Color.Yellow.ToVector4());
        vertices.Clear();
        Update(555f, 500f, click: true, cancel: true);
        _gizmo.Collect(vertices, []);
        Assert.NotEmpty(vertices);
        Assert.DoesNotContain(vertices, vertex => vertex.Color == Color.Yellow.ToVector4());
        Assert.False(_gizmo.Captured);
    }

    [Fact]
    public void PlaneDragUsesRayAndMaintainsGrabOffset()
    {
        EditorSceneHandles handles = new(_context.Document, _camera);
        handles.Begin(new Vector2(1000f), new Vector2(503f, 501f), true);
        handles.PlaneHandle("plane", Vector3.Zero, Vector3.UnitZ);
        Assert.True(handles.End(true, true));
        handles.Begin(new Vector2(1000f), new Vector2(603f, 401f), true);
        Vector3 moved = handles.PlaneHandle("plane", Vector3.Zero, Vector3.UnitZ);
        Assert.InRange(moved.X, 0.57f, 0.58f);
        Assert.InRange(moved.Y, 0.57f, 0.58f);
        Assert.Equal(0f, moved.Z);
        Assert.True(handles.End(false, false));
    }
}
