using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public enum RayTracingQualityPreset
{
    Low,
    Medium,
    High,
    Ultra,
}

public enum RayTracingQualityCamera
{
    Scene,
    Game,
}

public enum RayTracingQualityEffect
{
    Shadows,
    Reflections,
    Gi,
}

public readonly record struct RayTracingQualityProfile(float ResolutionScale, uint Samples, uint FarTraceRate)
{
    private static readonly RayTracingQualityProfile[] Profiles =
    [
        new(0.25f, 1, 8),
        new(0.5f, 2, 4),
        new(0.75f, 4, 2),
        new(1f, 8, 1),
    ];

    public static RayTracingQualityProfile FromStage(int stage) => Profiles[Math.Clamp(stage, 0, Profiles.Length - 1)];

    public Size2D LogicalExtent(Size2D allocatedExtent) => new(
        Math.Clamp((int)MathF.Ceiling(allocatedExtent.Width * ResolutionScale), 1, Math.Max(allocatedExtent.Width, 1)),
        Math.Clamp((int)MathF.Ceiling(allocatedExtent.Height * ResolutionScale), 1, Math.Max(allocatedExtent.Height, 1)));
}

public sealed class RayTracingQualityController
{
    private const int OverBudgetFramesToReduce = 10;
    private const int UnderBudgetFramesToRaise = 30;
    private const double FrameBudgetMilliseconds = 1000.0 / 144.0;
    private const double ReduceThreshold = 1.25;
    private const double RaiseThreshold = 0.7;
    private const int RaiseSettleFrames = 90;
    private const int RevertedRaiseCooldownFrames = 300;
    private readonly AdaptationState[,] _states = new AdaptationState[2, 3];
    private readonly double[,] _latestMilliseconds = new double[2, 3];
    private long _lastFrameNumber = -1;

    private struct AdaptationState
    {
        public int Stage;
        public int OverBudgetFrames;
        public int UnderBudgetFrames;
        public int CooldownFrames;
        public int SettleFrames;
        public bool Initialized;
    }

    public bool HasGpuTiming { get; private set; }
    public int StageChangeCount { get; private set; }
    public long LastTimingFrame => _lastFrameNumber;

    public event Action<string>? StageChanged;

    public void ResetTiming()
    {
        HasGpuTiming = false;
        _lastFrameNumber = -1;
        Array.Clear(_latestMilliseconds);
        Array.Clear(_states);
    }

    public void Update(GpuFrameTiming? timing, bool timestampsSupported, bool standalone = false)
    {
        if (!timestampsSupported)
        {
            HasGpuTiming = false;
            return;
        }
        if (timing is null || timing.Incomplete || timing.FrameNumber <= _lastFrameNumber)
            return;

        _lastFrameNumber = timing.FrameNumber;
        HasGpuTiming = true;
        Array.Clear(_latestMilliseconds);
        int found = 0;
        double otherMilliseconds = 0;
        double activeBudget = 0;
        foreach (GpuPassTiming pass in timing.Passes)
        {
            double elapsed = Math.Max(0, pass.Milliseconds);
            if (!TryClassify(pass.Name, out int camera, out int effect))
            {
                otherMilliseconds += elapsed;
                continue;
            }
            if (standalone)
                camera = (int)RayTracingQualityCamera.Game;
            _latestMilliseconds[camera, effect] += elapsed;
            int bit = 1 << (camera * 3 + effect);
            if ((found & bit) == 0)
                activeBudget += Budget((RayTracingQualityCamera)camera, (RayTracingQualityEffect)effect);
            found |= bit;
        }
        if (found == 0)
            return;
        double scale = Math.Clamp((FrameBudgetMilliseconds - otherMilliseconds) / activeBudget, 0.25, 1.0);

        for (int camera = 0; camera < 2; camera++)
        for (int effect = 0; effect < 3; effect++)
        {
            if ((found & (1 << (camera * 3 + effect))) == 0)
                continue;
            ref AdaptationState state = ref _states[camera, effect];
            if (!state.Initialized)
            {
                state.Stage = 3;
                state.Initialized = true;
            }
            if (state.CooldownFrames > 0)
                state.CooldownFrames--;
            if (state.SettleFrames > 0)
                state.SettleFrames--;
            double budget = Budget((RayTracingQualityCamera)camera, (RayTracingQualityEffect)effect) * scale;
            double milliseconds = _latestMilliseconds[camera, effect];
            if (milliseconds > budget * ReduceThreshold)
            {
                state.OverBudgetFrames++;
                state.UnderBudgetFrames = 0;
                if (state.OverBudgetFrames >= OverBudgetFramesToReduce)
                {
                    state.OverBudgetFrames = 0;
                    if (state.Stage > 0)
                    {
                        state.Stage--;
                        if (state.SettleFrames > 0)
                            state.CooldownFrames = RevertedRaiseCooldownFrames;
                        StageChangeCount++;
                        StageChanged?.Invoke($"{(RayTracingQualityCamera)camera} {(RayTracingQualityEffect)effect} stage -> {state.Stage} ({milliseconds:F2} ms > {budget:F2} ms budget)");
                    }
                }
            }
            else if (milliseconds < budget * RaiseThreshold)
            {
                state.UnderBudgetFrames++;
                state.OverBudgetFrames = 0;
                if (state.UnderBudgetFrames >= UnderBudgetFramesToRaise && state.CooldownFrames == 0)
                {
                    state.UnderBudgetFrames = 0;
                    if (state.Stage < 3)
                    {
                        state.Stage++;
                        state.SettleFrames = RaiseSettleFrames;
                        StageChangeCount++;
                        StageChanged?.Invoke($"{(RayTracingQualityCamera)camera} {(RayTracingQualityEffect)effect} stage -> {state.Stage} ({milliseconds:F2} ms < {budget * RaiseThreshold:F2} ms)");
                    }
                }
            }
            else
            {
                state.OverBudgetFrames = 0;
                state.UnderBudgetFrames = 0;
            }
        }
    }

    public int GetStage(
        RayTracingQualityCamera camera,
        RayTracingQualityEffect effect,
        RayTracingQualityPreset preset,
        bool adaptiveEnabled,
        bool sceneActive,
        bool gameActive)
    {
        int maximum = Math.Clamp((int)preset, 0, 3);
        if (!adaptiveEnabled)
            return maximum;

        if (!HasGpuTiming)
            return Math.Min(maximum, 2);

        AdaptationState state = _states[(int)camera, (int)effect];
        int stage = state.Initialized ? state.Stage : camera == RayTracingQualityCamera.Game ? 2 : 1;
        stage = Math.Min(maximum, stage);
        return stage;
    }

    public double GetLastMilliseconds(RayTracingQualityCamera camera, RayTracingQualityEffect effect) =>
        _latestMilliseconds[(int)camera, (int)effect];

    private static double Budget(RayTracingQualityCamera camera, RayTracingQualityEffect effect) =>
        camera == RayTracingQualityCamera.Game
            ? effect switch
            {
                RayTracingQualityEffect.Shadows => 2.0,
                RayTracingQualityEffect.Reflections => 3.5,
                _ => 5.5,
            }
            : effect switch
            {
                RayTracingQualityEffect.Shadows => 1.0,
                RayTracingQualityEffect.Reflections => 2.0,
                _ => 2.0,
            };

    private static bool TryClassify(string name, out int camera, out int effect)
    {
        int prefixLength;
        if (name.StartsWith("RtGame", StringComparison.Ordinal))
        {
            camera = (int)RayTracingQualityCamera.Game;
            prefixLength = 6;
        }
        else if (name.StartsWith("RtScene", StringComparison.Ordinal))
        {
            camera = (int)RayTracingQualityCamera.Scene;
            prefixLength = 7;
        }
        else
        {
            camera = -1;
            effect = -1;
            return false;
        }

        ReadOnlySpan<char> pass = name.AsSpan(prefixLength);
        if (pass.Contains("Gi", StringComparison.Ordinal))
            effect = (int)RayTracingQualityEffect.Gi;
        else if (pass.Contains("Reflection", StringComparison.Ordinal)
            || pass.StartsWith("Filter", StringComparison.Ordinal)
            || pass.StartsWith("Composite", StringComparison.Ordinal))
            effect = (int)RayTracingQualityEffect.Reflections;
        else if (pass.StartsWith("Trace", StringComparison.Ordinal)
            || pass.Contains("Shadow", StringComparison.Ordinal))
            effect = (int)RayTracingQualityEffect.Shadows;
        else
            effect = -1;
        return effect >= 0;
    }
}
