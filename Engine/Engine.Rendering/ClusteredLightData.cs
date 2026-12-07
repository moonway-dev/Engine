using System.Runtime.InteropServices;
using Engine.Mathematics;

namespace Engine.Rendering;

[StructLayout(LayoutKind.Sequential)]
public struct GpuLight
{
    public Vector4 PositionRange;
    public Vector4 DirectionOuterCos;
    public Vector4 ColorIntensity;
    public Vector4 Parameters;

    public static int SizeInBytes => Marshal.SizeOf<GpuLight>();

    public static GpuLight FromLight(Light light, int shadowIndex = -1)
    {
        ArgumentNullException.ThrowIfNull(light);
        bool directional = light.Type == LightType.Directional;
        float outerAngle = float.IsFinite(light.OuterConeAngle) ? Math.Clamp(light.OuterConeAngle, 0.01f, 89f) : 30f;
        float innerAngle = float.IsFinite(light.InnerConeAngle) ? Math.Clamp(light.InnerConeAngle, 0f, outerAngle) : MathF.Min(20f, outerAngle);
        return new GpuLight
        {
            PositionRange = new Vector4(directional ? Vector3.Zero : light.DirectionOrPosition, light.Range),
            DirectionOuterCos = new Vector4(directional ? light.DirectionOrPosition : light.Direction.Normalized, MathF.Cos(outerAngle * MathUtil.DegToRad)),
            ColorIntensity = new Vector4(light.Color, light.Intensity),
            Parameters = new Vector4(MathF.Cos(innerAngle * MathUtil.DegToRad), (float)light.Type, shadowIndex, 0f),
        };
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct ClusteredLightConstants
{
    public const int TileSize = 32;
    public const int SliceCount = 16;
    public const int ListCapacity = 32;
    public const int SizeInBytes = 128;

    public Vector4 CameraPositionNear;
    public Vector4 CameraForwardFar;
    public Vector4 ExtentAndTileCounts;
    public Vector4 Counts;
    public Matrix4x4 ViewProjection;
}
