using System.Diagnostics;

namespace Engine.Core;

public sealed class Application
{
    public const string LogCategory = "Application";

    private readonly IEngineModule[] _modules;
    private readonly List<IUpdatableModule> _updatableModules;
    private readonly List<IFixedUpdateModule> _fixedUpdateModules;
    private readonly List<IFixedPreparationModule> _fixedPreparationModules;
    private readonly List<IFramePreparationModule> _framePreparationModules;
    private readonly Stopwatch _stopwatch = new();
    private Dictionary<string, double> _moduleUpdateMilliseconds = new(StringComparer.Ordinal);
    private Dictionary<string, double> _completedModuleUpdateMilliseconds = new(StringComparer.Ordinal);
    private double _lastRawTime;
    private int _startedModules;

    public IReadOnlyDictionary<string, double> ModuleUpdateMilliseconds => _completedModuleUpdateMilliseconds;

    public IEngineContext Context { get; }

    internal Application(EngineContext context, IEnumerable<IEngineModule> modules)
    {
        Context = context;
        _modules = [.. modules];
        _updatableModules = [.. _modules.OfType<IUpdatableModule>()];
        _fixedUpdateModules = [.. _modules.OfType<IFixedUpdateModule>()];
        _fixedPreparationModules = [.. _modules.OfType<IFixedPreparationModule>()];
        _framePreparationModules = [.. _modules.OfType<IFramePreparationModule>()];
    }

    public void Run()
    {
        ILogger log = Context.Logging.CreateLogger(LogCategory);
        try
        {
            log.Information($"Engine {EngineInfo.EngineVersion} starting ({EngineInfo.RuntimeDescription}, {EngineInfo.OperatingSystem})");
            InitializeModules(log);
            _stopwatch.Restart();
            _lastRawTime = _stopwatch.Elapsed.TotalSeconds;
            RunLoop();
            log.Information($"Engine stopped with exit code {Context.ExitCode}");
        }
        catch (Exception exception)
        {
            log.Critical("Unhandled engine exception, writing crash report", exception);
            string reportPath = CrashReport.Write(
                Path.Combine("Logs", "Crashes"),
                exception,
                $"Frames rendered: {Context.Clock.FrameIndex}");
            log.Error($"Crash report written to {Path.GetFullPath(reportPath)}");
            Context.RequestExit(1);
        }
        finally
        {
            ShutdownModules(log);
            Context.Logging.Flush();
            Context.Logging.Dispose();
        }
    }

    private void InitializeModules(ILogger log)
    {
        _startedModules = 0;
        foreach (IEngineModule module in _modules)
        {
            if (Context.IsExitRequested)
                break;
            log.Debug($"Initializing module '{module.Name}'");
            _startedModules++;
            module.Initialize(Context);
        }
    }

    private void RunLoop()
    {
        while (!Context.IsExitRequested)
        {
            long frameStart = Stopwatch.GetTimestamp();
            double rawTime = _stopwatch.Elapsed.TotalSeconds;
            double rawDelta = rawTime - _lastRawTime;
            _lastRawTime = rawTime;
            FrameProfiler.BeginFrame(rawDelta * 1000.0);
            Context.Clock.Tick(rawDelta);
            _moduleUpdateMilliseconds.Clear();
            long dispatcherStart = Stopwatch.GetTimestamp();
            Context.Dispatcher.Process();
            _moduleUpdateMilliseconds["Main thread dispatcher"] = Stopwatch.GetElapsedTime(dispatcherStart).TotalMilliseconds;
            while (Context.Clock.ConsumeFixedStep())
            {
                FrameTime fixedFrameTime = new(
                    Context.Clock.DeltaTime,
                    Context.Clock.UnscaledDeltaTime,
                    Context.Clock.TotalTime,
                    Context.Clock.FixedDeltaTime,
                    Context.Clock.FrameIndex,
                    FixedTick: Context.Clock.FixedTick);
                foreach (IFixedPreparationModule module in _fixedPreparationModules)
                {
                    long start = Stopwatch.GetTimestamp();
                    module.PrepareFixedStep(fixedFrameTime);
                    _moduleUpdateMilliseconds[module.Name] = _moduleUpdateMilliseconds.GetValueOrDefault(module.Name)
                        + Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
                foreach (IFixedUpdateModule module in _fixedUpdateModules)
                {
                    long start = Stopwatch.GetTimestamp();
                    module.FixedUpdate(fixedFrameTime);
                    _moduleUpdateMilliseconds[module.Name] = _moduleUpdateMilliseconds.GetValueOrDefault(module.Name)
                        + Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }
            }
            FrameTime frameTime = new(
                Context.Clock.DeltaTime,
                Context.Clock.UnscaledDeltaTime,
                Context.Clock.TotalTime,
                Context.Clock.FixedDeltaTime,
                Context.Clock.FrameIndex,
                Context.Clock.FixedInterpolationAlpha,
                Context.Clock.FixedStepsTakenThisFrame,
                Context.Clock.FixedStepsPending,
                Context.Clock.DroppedFixedTimeSecondsThisFrame,
                Context.Clock.FixedTick);
            foreach (IFramePreparationModule module in _framePreparationModules)
            {
                long start = Stopwatch.GetTimestamp();
                module.PrepareFrame(frameTime);
                _moduleUpdateMilliseconds[module.Name] = _moduleUpdateMilliseconds.GetValueOrDefault(module.Name)
                    + Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            foreach (IUpdatableModule module in _updatableModules)
            {
                long start = Stopwatch.GetTimestamp();
                module.Update(frameTime);
                _moduleUpdateMilliseconds[module.Name] = _moduleUpdateMilliseconds.GetValueOrDefault(module.Name)
                    + Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
            (_completedModuleUpdateMilliseconds, _moduleUpdateMilliseconds) = (_moduleUpdateMilliseconds, _completedModuleUpdateMilliseconds);
            FrameProfiler.EndFrame(Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds, Context.Clock.FixedStepsTakenThisFrame, _completedModuleUpdateMilliseconds);
        }
    }

    private void ShutdownModules(ILogger log)
    {
        for (int i = _startedModules - 1; i >= 0; i--)
        {
            try
            {
                log.Debug($"Shutting down module '{_modules[i].Name}'");
                _modules[i].Shutdown();
            }
            catch (Exception exception)
            {
                log.Error($"Module '{_modules[i].Name}' failed to shut down", exception);
            }
        }
    }
}
