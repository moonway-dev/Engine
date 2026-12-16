using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Editor;

internal sealed partial class EditorSceneHandles
{
    private readonly List<SceneHandleVertex> _overlay = [];
    private readonly List<SceneHandleVertex> _depth = [];
    private List<SceneHandleVertex> Vertices => DepthTest ? _depth : _overlay;

    internal void Collect(List<SceneHandleVertex> overlay, List<SceneHandleVertex> depth)
    {
        overlay.AddRange(_overlay);
        depth.AddRange(_depth);
    }

    public override float GetHandleSize(Vector3 position, float pixels = 90f) =>
        MathF.Max(Vector3.Dot(position - _camera.Position, _camera.Forward), _camera.NearPlane) * _pixelScale * pixels;

    private static (Vector3 U, Vector3 V) Basis(Vector3 axis)
    {
        Vector3 u = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX).Normalized;
        return (u, Vector3.Cross(axis, u));
    }

    public override void FilledTriangle(Vector3 a, Vector3 b, Vector3 c, Color colorA, Color colorB, Color colorC)
    {
        var vertices = Vertices;
        vertices.Add(new(a, new Vector4(colorA.ToVector3(), colorA.A)));
        vertices.Add(new(b, new Vector4(colorB.ToVector3(), colorB.A)));
        vertices.Add(new(c, new Vector4(colorC.ToVector3(), colorC.A)));
    }

    private void Triangle(Vector3 a, Vector3 b, Vector3 c, float light = 1f)
    {
        Vector4 color = new(Color.ToVector3() * light, Color.A);
        var vertices = Vertices;
        vertices.Add(new(a, color));
        vertices.Add(new(b, color));
        vertices.Add(new(c, color));
    }

    private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float light = 1f)
    {
        Triangle(a, b, c, light);
        Triangle(a, c, d, light);
    }

    public override void Line(Vector3 start, Vector3 end, float width = 2f)
    {
        Vector3 side = Vector3.Cross(end - start, _camera.Position - start).Normalized;
        if (side.LengthSquared < MathUtil.Epsilon || width <= 0f)
            return;
        Vector3 a = side * GetHandleSize(start, width * 0.5f);
        Vector3 b = side * GetHandleSize(end, width * 0.5f);
        Quad(start - a, start + a, end + b, end - b);
    }

    public override void Circle(Vector3 center, Vector3 normal, float radius, float width = 2f) =>
        Ring(center, normal.Normalized, radius, width, false);

    private float Ring(Vector3 center, Vector3 axis, float radius, float width, bool interactive)
    {
        if (axis.LengthSquared < MathUtil.Epsilon || radius <= 0f)
            return float.PositiveInfinity;
        var (u, v) = Basis(axis);
        float closest = float.PositiveInfinity;
        Vector3 previous = center + u * radius;
        const int segments = 96;
        for (int i = 1; i <= segments; i++)
        {
            var (sin, cos) = MathF.SinCos(i * (MathF.Tau / segments));
            Vector3 next = center + (u * cos + v * sin) * radius;
            Line(previous, next, width);
            if (interactive)
                closest = MathF.Min(closest, DistanceToEdge(previous, next));
            previous = next;
        }
        return closest;
    }

    public override void Arrow(Vector3 start, Vector3 end)
    {
        Vector3 axis = (end - start).Normalized;
        if (axis.LengthSquared < MathUtil.Epsilon)
            return;
        float length = MathF.Min(GetHandleSize(end, 16f), Vector3.Distance(start, end) * 0.35f);
        Vector3 center = end - axis * length;
        Line(start, center, 3f);
        var (u, v) = Basis(axis);
        Vector3 previous = center + u * (length * 0.38f);
        const int sides = 16;
        for (int i = 1; i <= sides; i++)
        {
            var (sin, cos) = MathF.SinCos(i * (MathF.Tau / sides));
            Vector3 offset = u * cos + v * sin;
            Vector3 next = center + offset * (length * 0.38f);
            Triangle(center, previous, next, 0.65f);
            Triangle(previous, next, end, 0.84f + 0.16f * offset.Y);
            previous = next;
        }
    }

    public override void Cube(Vector3 center, Quaternion rotation, float size)
    {
        Vector3 x = rotation.Rotate(Vector3.UnitX) * (size * 0.5f);
        Vector3 y = rotation.Rotate(Vector3.UnitY) * (size * 0.5f);
        Vector3 z = rotation.Rotate(Vector3.UnitZ) * (size * 0.5f);
        Face(center, x, y, z, 0.8f);
        Face(center, y, z, x, 1f);
        Face(center, z, x, y, 0.68f);
    }

    private void Face(Vector3 center, Vector3 normal, Vector3 u, Vector3 v, float light)
    {
        Vector3 side = center + (Vector3.Dot(_camera.Position - center, normal) < 0f ? -normal : normal);
        Quad(side - u - v, side + u - v, side + u + v, side - u + v, light);
    }
}
