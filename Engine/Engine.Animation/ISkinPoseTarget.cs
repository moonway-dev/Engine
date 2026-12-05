using Engine.Mathematics;

namespace Engine.Animation;

public interface ISkinPoseTarget
{
    Skeleton? Skeleton { get; set; }

    int JointCount { get; }

    string ModelKey { get; }

    void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices);
}

public sealed class AnimationLibraryLayerData
{
    public required string Name { get; init; }

    public bool Enabled { get; init; } = true;

    public float Weight { get; init; } = 1f;

    public AnimationLayerBlendMode BlendMode { get; init; }

    public IReadOnlyList<string> MaskJoints { get; init; } = [];

    public AnimationGraph? Graph { get; init; }
}

public sealed class AnimationLibraryData
{
    public required AnimationLibrary Library { get; init; }

    public AnimationGraph? Graph { get; init; }

    public IReadOnlyList<AnimationLibraryLayerData> Layers { get; init; } = [];
}

public static class AnimationModelResolver
{
    public static Func<string, Skeleton?>? SkeletonResolver { get; set; }

    public static Func<string, string, AnimationClip?>? ClipResolver { get; set; }

    public static Func<string, string, AnimationLibraryData?>? LibraryResolver { get; set; }

    public static void Reset()
    {
        SkeletonResolver = null;
        ClipResolver = null;
        LibraryResolver = null;
    }
}
