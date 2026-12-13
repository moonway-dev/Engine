namespace Engine.Scripting;

public static class Time
{
    internal static Engine.Core.GameClock? Clock { get; set; }

    public static ulong FrameCount => Clock?.FrameIndex ?? 0;
    public static ulong FixedTick { get; internal set; }
    public static bool IsReplaying { get; internal set; }

    public static float TimeScale
    {
        get => Clock?.TimeScale ?? 1f;
        set
        {
            if (!float.IsFinite(value) || value < 0f)
                throw new ArgumentOutOfRangeException(nameof(value));
            if (Clock is { } clock)
                clock.TimeScale = value;
        }
    }

    public static float DeltaTime { get; internal set; } = 1f / 60f;

    public static float UnscaledDeltaTime { get; internal set; } = 1f / 60f;

    public static float TotalTime { get; internal set; }

    public static float FixedDeltaTime { get; internal set; } = 1f / 60f;
}
