using Engine.Mathematics;

namespace Engine.Scene;

public enum HandleCap
{
    Arrow,
    Cube,
}

public abstract class SceneHandles
{
    public Color Color { get; set; } = Color.White;
    public bool DepthTest { get; set; }
    public abstract Vector3 RayOrigin { get; }
    public abstract Vector3 RayDirection { get; }
    public abstract bool IsDragging { get; }
    public abstract bool IsActive(string id);
    public abstract float GetHandleSize(Vector3 position, float pixels = 90f);
    public abstract void Line(Vector3 start, Vector3 end, float width = 2f);
    public virtual void FilledTriangle(Vector3 a, Vector3 b, Vector3 c, Color colorA, Color colorB, Color colorC) { }
    public abstract void Circle(Vector3 center, Vector3 normal, float radius, float width = 2f);
    public abstract void Arrow(Vector3 start, Vector3 end);
    public abstract void Cube(Vector3 center, Quaternion rotation, float size);
    public abstract Vector3 Slider(string id, Vector3 position, Vector3 direction, float size = 0f, HandleCap cap = HandleCap.Arrow);
    public abstract Vector3 PlaneHandle(string id, Vector3 position, Vector3 normal, float size = 0f);
    public abstract Quaternion RotationHandle(string id, Vector3 center, Vector3 axis, Quaternion rotation, float radius = 0f);
    public abstract void SetValue<T>(string member, T value) where T : struct;

    public bool TryGetPlanePoint(Vector3 center, Vector3 normal, out Vector3 point)
    {
        float denominator = Vector3.Dot(RayDirection, normal);
        if (MathF.Abs(denominator) > MathUtil.Epsilon)
        {
            float distance = Vector3.Dot(center - RayOrigin, normal) / denominator;
            if (distance >= 0f)
            {
                point = RayOrigin + RayDirection * distance;
                return true;
            }
        }
        point = default;
        return false;
    }
}
