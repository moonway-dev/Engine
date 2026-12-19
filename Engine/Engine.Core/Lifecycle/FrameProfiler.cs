namespace Engine.Core;

public readonly record struct ScriptProfileSample(string Script, string Object, string Method, double Milliseconds, int Calls);

public sealed record FrameProfileSnapshot(
    double CpuMilliseconds,
    double FrameIntervalMilliseconds,
    int FixedSteps,
    IReadOnlyDictionary<string, double> Modules,
    IReadOnlyList<ScriptProfileSample> Scripts);

public static class FrameProfiler
{
    private static readonly Dictionary<(string Script, string Object, string Method), (long Ticks, int Calls)> ScriptSamples = [];
    private static bool _collecting;
    private static FrameProfileSnapshot? _pending;

    public static bool Enabled { get; set; }
    public static bool ProfileScripts { get; set; }
    public static FrameProfileSnapshot? Latest { get; private set; }
    public static bool CollectScripts => _collecting && ProfileScripts;

    public static void BeginFrame(double frameIntervalMilliseconds)
    {
        if (_pending is { } pending)
        {
            Latest = pending with { FrameIntervalMilliseconds = frameIntervalMilliseconds };
            _pending = null;
        }
        _collecting = Enabled;
        if (_collecting)
            ScriptSamples.Clear();
    }

    public static void RecordScript(string script, string owner, string method, long ticks)
    {
        if (!CollectScripts)
            return;
        var key = (script, owner, method);
        var previous = ScriptSamples.GetValueOrDefault(key);
        ScriptSamples[key] = (previous.Ticks + ticks, previous.Calls + 1);
    }

    public static void EndFrame(double cpuMilliseconds, int fixedSteps, IReadOnlyDictionary<string, double> modules)
    {
        if (!_collecting)
            return;
        var scripts = new ScriptProfileSample[ScriptSamples.Count];
        int index = 0;
        foreach (var (key, value) in ScriptSamples)
            scripts[index++] = new ScriptProfileSample(key.Script, key.Object, key.Method, value.Ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, value.Calls);
        _pending = new FrameProfileSnapshot(cpuMilliseconds, 0, fixedSteps, new Dictionary<string, double>(modules), scripts);
        _collecting = false;
    }
}
