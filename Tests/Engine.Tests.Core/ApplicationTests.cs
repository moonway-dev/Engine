using Engine.Core;
using Xunit;

namespace Engine.Tests.Core;

public class ApplicationTests
{
    private sealed class RecordingModule(string name, List<string> events) : IUpdatableModule
    {
        private IEngineContext? _context;

        public string Name { get; } = name;
        public int Updates;

        public void Initialize(IEngineContext context)
        {
            _context = context;
            events.Add($"init:{Name}");
        }

        public void Update(in FrameTime frameTime)
        {
            Updates++;
            if (Updates >= 3)
                _context!.RequestExit();
        }

        public void Shutdown() => events.Add($"shutdown:{Name}");
    }

    private sealed class FailingModule : IEngineModule
    {
        public string Name => "Failing";

        public void Initialize(IEngineContext context) => throw new InvalidOperationException("init failure");

        public void Shutdown() { }
    }

    [Fact]
    public void Run_InitializesUpdatesAndShutsDownInOrder()
    {
        List<string> events = [];
        RecordingModule platform = new("Platform", events);
        RecordingModule rhi = new("RHI", events);
        Application application = ApplicationBuilder.Create()
            .AddLoggerSink(new MemoryLogSink())
            .AddModule(platform)
            .AddModule(rhi)
            .Build();
        application.Run();
        Assert.Equal(0, application.Context.ExitCode);
        Assert.Equal(
            new[] { "init:Platform", "init:RHI", "shutdown:RHI", "shutdown:Platform" },
            events);
        Assert.Equal(3, platform.Updates);
        Assert.Equal(3, rhi.Updates);
    }

    [Fact]
    public void Run_ExitDuringStartupDoesNotInitializeOrShutDownLaterModules()
    {
        List<string> events = [];
        Application application = ApplicationBuilder.Create()
            .AddLoggerSink(new MemoryLogSink())
            .AddModule(new RecordingModule("Platform", events))
            .AddModule(new ExitOnStartup(events))
            .AddModule(new RecordingModule("Game", events))
            .Build();

        application.Run();

        Assert.Equal(0, application.Context.ExitCode);
        Assert.Equal(new[] { "init:Platform", "init:Splash", "shutdown:Splash", "shutdown:Platform" }, events);
    }

    private sealed class ExitOnStartup(List<string> events) : IEngineModule
    {
        public string Name => "Splash";

        public void Initialize(IEngineContext context)
        {
            events.Add("init:Splash");
            context.RequestExit();
        }

        public void Shutdown() => events.Add("shutdown:Splash");
    }

    [Fact]
    public void PrepareFrame_RunsBeforeEveryUpdateRegardlessOfRegistrationOrder()
    {
        List<string> events = [];
        Application application = ApplicationBuilder.Create()
            .AddLoggerSink(new MemoryLogSink())
            .AddModule(new FrameUpdateProbe(events))
            .AddModule(new FramePreparationProbe(events))
            .Build();
        application.Run();
        Assert.Equal(new[] { "prepare", "update" }, events);
    }

    private sealed class FramePreparationProbe(List<string> events) : IFramePreparationModule
    {
        public string Name => "Preparation";
        public void Initialize(IEngineContext context) { }
        public void PrepareFrame(in FrameTime frameTime) => events.Add("prepare");
        public void Shutdown() { }
    }

    private sealed class FrameUpdateProbe(List<string> events) : IUpdatableModule
    {
        private IEngineContext? _context;
        public string Name => "FrameUpdate";
        public void Initialize(IEngineContext context) => _context = context;
        public void Update(in FrameTime frameTime)
        {
            events.Add("update");
            _context!.RequestExit();
        }
        public void Shutdown() { }
    }

    [Fact]
    public void Run_ModuleFailure_ExitsWithCodeOne()
    {
        Application application = ApplicationBuilder.Create()
            .AddLoggerSink(new MemoryLogSink())
            .AddModule(new FailingModule())
            .Build();
        application.Run();
        Assert.Equal(1, application.Context.ExitCode);
    }

    [Fact]
    public void FixedUpdate_ReceivesStepsAtFixedRate()
    {
        List<int> fixedSteps = [];
        Application application = ApplicationBuilder.Create()
            .AddLoggerSink(new MemoryLogSink())
            .AddModule(new FixedProbe(fixedSteps))
            .AddModule(new OneTickExit())
            .Build();
        application.Run();
        Assert.NotEmpty(fixedSteps);
        Assert.All(fixedSteps, step => Assert.Equal(1, step));
    }

    [Fact]
    public void FixedLoopProvidesOrderedPreparationAndUniqueTicksAcrossMultipleStepsInAFrame()
    {
        List<(string Phase, ulong Frame, ulong Tick)> events = [];
        var application = ApplicationBuilder.Create()
            .AddLoggerSink(new MemoryLogSink())
            .AddModule(new FixedClockConfiguration())
            .AddModule(new FixedStepProbe("prepare-a", events))
            .AddModule(new FixedUpdateProbe("fixed-a", events))
            .AddModule(new FixedStepProbe("prepare-b", events))
            .AddModule(new FixedUpdateProbe("fixed-b", events))
            .AddModule(new MultiStepExit())
            .Build();

        application.Run();

        var fixedEvents = events.Where(item => item.Phase.StartsWith("fixed", StringComparison.Ordinal)).ToArray();
        Assert.True(fixedEvents.Length >= 8);
        Assert.Contains(fixedEvents.GroupBy(item => item.Frame), group => group.Count() >= 4);
        Assert.Equal(Enumerable.Range(1, fixedEvents.Length / 2).SelectMany(tick => new[] { (ulong)tick, (ulong)tick }),
            fixedEvents.Select(item => item.Tick));
        foreach (var group in events.GroupBy(item => item.Tick))
            Assert.Equal(new[] { "prepare-a", "prepare-b", "fixed-a", "fixed-b" }, group.Select(item => item.Phase));
    }

    private sealed class FixedClockConfiguration : IEngineModule
    {
        public string Name => "FixedClockConfiguration";
        public void Initialize(IEngineContext context)
        {
            context.Clock.FixedDeltaTime = 0.005f;
            context.Clock.MaxFixedStepsPerFrame = 32;
        }
        public void Shutdown() { }
    }

    private sealed class FixedStepProbe(string name, List<(string Phase, ulong Frame, ulong Tick)> events) : IFixedPreparationModule
    {
        public string Name { get; } = name;
        public void Initialize(IEngineContext context) { }
        public void PrepareFixedStep(in FrameTime frameTime) => events.Add((Name, frameTime.FrameIndex, frameTime.FixedTick));
        public void Shutdown() { }
    }

    private sealed class FixedUpdateProbe(string name, List<(string Phase, ulong Frame, ulong Tick)> events) : IFixedUpdateModule
    {
        public string Name { get; } = name;
        public void Initialize(IEngineContext context) { }
        public void FixedUpdate(in FrameTime frameTime) => events.Add((Name, frameTime.FrameIndex, frameTime.FixedTick));
        public void Shutdown() { }
    }

    private sealed class MultiStepExit : IUpdatableModule
    {
        private IEngineContext? _context;
        private bool _delayed;
        public string Name => "MultiStepExit";
        public void Initialize(IEngineContext context) => _context = context;
        public void Update(in FrameTime frameTime)
        {
            if (!_delayed)
            {
                _delayed = true;
                Thread.Sleep(100);
            }
            if (_context!.Clock.FixedTick >= 8)
                _context.RequestExit();
        }
        public void Shutdown() { }
    }

    private sealed class FixedProbe(List<int> steps) : IFixedUpdateModule
    {
        public string Name => "FixedProbe";
        public void Initialize(IEngineContext context) { }
        public void FixedUpdate(in FrameTime frameTime) => steps.Add(1);
        public void Shutdown() { }
    }

    private sealed class OneTickExit : IUpdatableModule
    {
        private IEngineContext? _context;

        public string Name => "OneTickExit";
        public void Initialize(IEngineContext context) => _context = context;
        public void Update(in FrameTime frameTime)
        {
            if (frameTime.TotalTime >= 0.05f)
                _context!.RequestExit();
        }
        public void Shutdown() { }
    }
}
