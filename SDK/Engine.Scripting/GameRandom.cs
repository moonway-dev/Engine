using Engine.Mathematics;

namespace Engine.Scripting;

public static class GameRandom
{
    public static float Value => Random.Shared.NextSingle();
    public static int Range(int minimumInclusive, int maximumExclusive) => Random.Shared.Next(minimumInclusive, maximumExclusive);

    public static float Range(float minimum, float maximum)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximum, minimum);
        return minimum + (maximum - minimum) * Value;
    }

    public static Vector2 InsideUnitCircle()
    {
        float angle = Range(0f, MathF.Tau);
        float radius = MathF.Sqrt(Value);
        return new Vector2(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius);
    }

    public static Vector3 OnUnitSphere()
    {
        float z = Range(-1f, 1f);
        float angle = Range(0f, MathF.Tau);
        float radius = MathF.Sqrt(MathF.Max(0f, 1f - z * z));
        return new Vector3(MathF.Cos(angle) * radius, MathF.Sin(angle) * radius, z);
    }
}
