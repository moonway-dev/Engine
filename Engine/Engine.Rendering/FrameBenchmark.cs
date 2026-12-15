using System.Diagnostics;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed class FrameBenchmark
{
    public static bool Enabled { get; } = Environment.GetEnvironmentVariable("ENGINE_VEHICLE_BENCH") == "1";
    public static bool BothViews { get; } = Environment.GetEnvironmentVariable("ENGINE_BENCHVIEWS") == "1";
    private readonly List<double> _frames = new(2048);
    private readonly Dictionary<string, double> _cpu = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _gpu = new(StringComparer.Ordinal);
    private readonly long _start = Stopwatch.GetTimestamp();
    private long _previous;
    private long _phaseStart;
    private long _lastGpu = -1;
    private int _gpuFrames;
    private int _phase;
    private ulong _presented;
    private ulong _submitted;
    private GameObject? _vehicle;
    private Vector3 _position;
    private bool _focused = true;
    private readonly string? _capture = Environment.GetEnvironmentVariable("ENGINE_BENCH_CAPTURE");
    private int _captureFrame;

    public void Update(Scene.Scene scene, RendererModule renderer, IRHI rhi, Application application, ILogger log, bool editor, bool focused)
    {
        long now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_start, now).TotalSeconds > 120)
        {
            log.Error($"Benchmark timed out in {scene.Name}, player {_vehicle?.Name}, meshes pending {renderer.LoadingMeshCount}, draws {renderer.GameDrawnObjects}");
            application.Context.RequestExit(1);
            return;
        }
        if (editor)
        {
            renderer.SceneViewVisible = BothViews;
            renderer.GameViewVisible = true;
        }
        if (_vehicle is null && !scene.Loading.IsLoading && scene.Name == "SimpleVehicle")
            _vehicle = scene.FindWithTag("Player");
        if (_vehicle is null || scene.Loading.IsLoading || renderer.LoadingMeshCount != 0 || renderer.GameDrawnObjects == 0 || !renderer.WasDrawnInGame(_vehicle))
        {
            if (_phase > 0)
            {
                log.Error("Benchmark interrupted during measurement");
                application.Context.RequestExit(1);
            }
            _phaseStart = 0;
            return;
        }
        if (_phaseStart == 0)
        {
            if (Environment.GetEnvironmentVariable("ENGINE_BENCH_INTERLEAVED") is { } interleaved)
                renderer.ScreenSpaceGIInterleaved = interleaved == "1";
            _phaseStart = now;
            log.Information($"Benchmark warmup, scene {scene.Name}, car {_vehicle.Name}, backend {rhi.Backend}, AA {renderer.EffectiveAntialiasing}, RT {renderer.RayTracingEnabled}, GI {renderer.GiMode}, VG {renderer.VirtualizedGeometry.Enabled}, interleaved {renderer.ScreenSpaceGIInterleaved}");
        }
        Size2D size = editor ? renderer.GameRenderExtent : renderer.RenderExtent;
        if (size != new Size2D(1920, 1080) || renderer.ActiveUpscaler != TemporalUpscaler.Native || renderer.ActiveFrameGeneration != FrameGenerationMode.Off)
        {
            log.Error($"Invalid benchmark render {size.Width}x{size.Height}, {renderer.ActiveUpscaler}, {renderer.ActiveFrameGeneration}");
            application.Context.RequestExit(1);
            return;
        }
        if (_capture is not null)
        {
            if (Stopwatch.GetElapsedTime(_phaseStart, now).TotalSeconds < 10)
                return;
            Directory.CreateDirectory(_capture);
            if ((_captureFrame < 16 || _captureFrame is >= 56 and <= 63 or 100) && renderer.ResolvedScreenSpaceGI is { } gi && rhi.ReadTexturePixels(gi, ImageLayout.ShaderReadOnlyOptimal) is { } lighting)
                File.WriteAllBytes(Path.Combine(_capture, $"gi-{_captureFrame:D2}.rgba16f"), lighting);
            if ((_captureFrame is 0 or 15 or 100 || _captureFrame is >= 16 and < 96 && _captureFrame % 4 == 0) && (editor ? renderer.GameTexture : renderer.DebugPresentTexture) is { } target &&
                rhi.ReadTexturePixels(target, editor ? ImageLayout.ShaderReadOnlyOptimal : renderer.DebugPresentLayout) is { } color)
                File.WriteAllBytes(Path.Combine(_capture, $"frame-{_captureFrame:D3}.bgra"), color);
            if (_captureFrame == 15)
                Environment.SetEnvironmentVariable("ENGINE_BENCH_DRIVE", "1");
            if (++_captureFrame > 100)
                application.Context.RequestExit();
            return;
        }
        if (_phase != 0)
        {
            _frames.Add(Stopwatch.GetElapsedTime(_previous, now).TotalMilliseconds);
            _focused &= focused;
            foreach ((string name, double ms) in application.ModuleUpdateMilliseconds)
                _cpu[name] = _cpu.GetValueOrDefault(name) + ms;
            Add("Sync", renderer.SceneSyncMilliseconds);
            Add("Wait", renderer.FrameWaitMilliseconds);
            Add("Prepare", renderer.DrawPrepareMilliseconds);
            Add("Upload", renderer.UniformUploadMilliseconds);
            Add("Graph", renderer.GraphExecuteMilliseconds);
            Add("Submit", renderer.FrameSubmitMilliseconds);
            if (rhi.LatestGpuFrameTiming is { Incomplete: false } timing && timing.FrameNumber != _lastGpu)
            {
                _lastGpu = timing.FrameNumber;
                _gpuFrames++;
                foreach (GpuPassTiming pass in timing.Passes)
                    _gpu[pass.Name] = _gpu.GetValueOrDefault(pass.Name) + pass.Milliseconds;
            }
        }
        _previous = now;
        double elapsed = Stopwatch.GetElapsedTime(_phaseStart, now).TotalSeconds;
        if (elapsed < (_phase == 0 ? 10 : 4))
            return;
        if (_phase > 0)
        {
            _frames.Sort();
            ulong submitted = renderer.SubmittedFrameCount - _submitted;
            ulong presented = renderer.PresentedFrameCount - _presented;
            float distance = Vector3.Distance(_position, _vehicle.Transform.Position);
            log.Information(FormattableString.Invariant($"Benchmark phase={_phase} native={size.Width}x{size.Height} focused={_focused} submitted={submitted} presented={presented} fps={presented / elapsed:F2} median={Percentile(0.5):F3} p95={Percentile(0.95):F3} p99={Percentile(0.99):F3} travel={distance:F2} draws={renderer.GameDrawnObjects} triangles={renderer.GameDrawnTriangleCount} shadows={renderer.ShadowDrawnTriangleCount}"));
            log.Information($"Benchmark CPU {Format(_cpu, _frames.Count)}");
            log.Information($"Benchmark GPU ({_gpuFrames}) {Format(_gpu, _gpuFrames)}");
            if (!_focused || presented == 0 || presented != submitted || (rhi.SupportsGpuTimestamps && _gpuFrames == 0)
                || (_phase == 2 && distance < 1f))
            {
                log.Error("Invalid benchmark phase, check focus, frame counters, GPU timings and travel");
                application.Context.RequestExit(1);
                return;
            }
        }
        if (++_phase == 3)
        {
            application.Context.RequestExit();
            return;
        }
        if (_phase == 2)
            Environment.SetEnvironmentVariable("ENGINE_BENCH_DRIVE", "1");
        _focused = true;
        _frames.Clear();
        _gpu.Clear();
        _cpu.Clear();
        _gpuFrames = 0;
        _position = _vehicle.Transform.Position;
        _submitted = renderer.SubmittedFrameCount;
        _presented = renderer.PresentedFrameCount;
        _previous = _phaseStart = Stopwatch.GetTimestamp();
    }

    private void Add(string name, double ms) => _cpu[name] = _cpu.GetValueOrDefault(name) + ms;

    private double Percentile(double fraction) => _frames[(int)((_frames.Count - 1) * fraction)];

    private static string Format(Dictionary<string, double> values, int frames) => string.Join(" ",
        values.OrderByDescending(pair => pair.Value).Select(pair => FormattableString.Invariant($"{pair.Key}={pair.Value / frames:F3}")));
}
