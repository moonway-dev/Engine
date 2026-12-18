using Engine.Mathematics;

namespace Engine.Rendering;

public static class AdaptiveDetail
{
    public static float PixelsPerUnit(Camera camera, Size2D extent)
    {
        if (extent.Height <= 0 || !float.IsFinite(camera.FieldOfViewY) || camera.FieldOfViewY <= 0f)
            return 0f;
        float height = 2f * MathF.Tan(camera.FieldOfViewY * 0.5f);
        return height <= MathUtil.Epsilon ? 0f : extent.Height / height;
    }

    public static float MaximumScale(in Matrix4x4 model)
    {
        Vector3 x = Vector3.TransformDirection(Vector3.UnitX, model);
        Vector3 y = Vector3.TransformDirection(Vector3.UnitY, model);
        Vector3 z = Vector3.TransformDirection(Vector3.UnitZ, model);
        float xy = MathF.Abs(Vector3.Dot(x, y));
        float xz = MathF.Abs(Vector3.Dot(x, z));
        float yz = MathF.Abs(Vector3.Dot(y, z));
        return MathF.Sqrt(MathF.Max(x.LengthSquared + xy + xz,
            MathF.Max(y.LengthSquared + xy + yz, z.LengthSquared + xz + yz)));
    }

    public static float ProjectedError(float error, float projectionScale, Vector3 center, float radius,
        Vector3 cameraPosition, Vector3 cameraForward, float nearPlane)
    {
        float depth = MathF.Max(Vector3.Dot(center - cameraPosition, cameraForward) - radius, MathF.Max(nearPlane, 0.0001f));
        return error * projectionScale / depth;
    }
}
