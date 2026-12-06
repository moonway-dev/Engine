using Engine.Mathematics;

namespace Engine.Rendering;

public static class FrustumCulling
{
    internal readonly struct BoxPlanes
    {
        private readonly Matrix4x4 _projection;
        private readonly float _left, _right, _bottom, _top, _near, _far;
        private readonly float _roundoffScale, _roundoffOffset;

        public BoxPlanes(in Matrix4x4 matrix)
        {
            _projection = matrix;
            Vector3 x = new(matrix.M11, matrix.M12, matrix.M13);
            Vector3 y = new(matrix.M21, matrix.M22, matrix.M23);
            Vector3 z = new(matrix.M31, matrix.M32, matrix.M33);
            Vector3 w = new(matrix.M41, matrix.M42, matrix.M43);
            _left = AbsSum(w + x);
            _right = AbsSum(w - x);
            _bottom = AbsSum(w + y);
            _top = AbsSum(w - y);
            _near = AbsSum(z);
            _far = AbsSum(w - z);
            _roundoffScale = 1e-6f * (AbsSum(x) + AbsSum(y) + AbsSum(z) + AbsSum(w));
            _roundoffOffset = 1e-6f * (MathF.Abs(matrix.M14) + MathF.Abs(matrix.M24)
                + MathF.Abs(matrix.M34) + MathF.Abs(matrix.M44));
        }

        public bool IsVisible(Vector3 center, float extent)
        {
            Vector4 point = Vector4.Transform(new Vector4(center, 1f), _projection);
            if (!float.IsFinite(point.X + point.Y + point.Z + point.W))
                return true;
            float tolerance = _roundoffScale * (extent + MathF.Max(MathF.Abs(center.X),
                MathF.Max(MathF.Abs(center.Y), MathF.Abs(center.Z)))) + _roundoffOffset;
            return !(point.W + point.X < -(_left * extent + tolerance)
                || point.W - point.X < -(_right * extent + tolerance)
                || point.W + point.Y < -(_bottom * extent + tolerance)
                || point.W - point.Y < -(_top * extent + tolerance)
                || point.Z < -(_near * extent + tolerance)
                || point.W - point.Z < -(_far * extent + tolerance));
        }

        private static float AbsSum(Vector3 value) => MathF.Abs(value.X) + MathF.Abs(value.Y) + MathF.Abs(value.Z);
    }

    public static bool IsVisible(Vector3 minimum, Vector3 maximum, Matrix4x4 modelViewProjection)
    {
        int outside = 63;
        for (int i = 0; i < 8; i++)
        {
            Vector4 point = Vector4.Transform(new Vector4(
                (i & 1) == 0 ? minimum.X : maximum.X,
                (i & 2) == 0 ? minimum.Y : maximum.Y,
                (i & 4) == 0 ? minimum.Z : maximum.Z, 1f), modelViewProjection);
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z) || !float.IsFinite(point.W))
                return true;
            int mask = 0;
            if (point.X < -point.W) mask |= 1;
            if (point.X > point.W) mask |= 2;
            if (point.Y < -point.W) mask |= 4;
            if (point.Y > point.W) mask |= 8;
            if (point.Z < 0f) mask |= 16;
            if (point.Z > point.W) mask |= 32;
            outside &= mask;
            if (outside == 0)
                return true;
        }
        return outside == 0;
    }
}
