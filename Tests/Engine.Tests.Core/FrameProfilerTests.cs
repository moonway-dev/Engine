using Engine.Core;
using Xunit;

namespace Engine.Tests.Core;

public class FrameProfilerTests
{
    [Fact]
    public void Capture_AggregatesCallbacksAndKeepsCompletedFrameIndependent()
    {
        try
        {
            FrameProfiler.Enabled = true;
            FrameProfiler.ProfileScripts = true;
            FrameProfiler.BeginFrame(16);
            FrameProfiler.RecordScript("Mover", "Player", "OnUpdate", System.Diagnostics.Stopwatch.Frequency / 1000);
            FrameProfiler.RecordScript("Mover", "Player", "OnUpdate", System.Diagnostics.Stopwatch.Frequency / 1000);
            var modules = new Dictionary<string, double> { ["Scripting"] = 3 };
            FrameProfiler.EndFrame(5, 2, modules);
            FrameProfiler.BeginFrame(16);
            FrameProfileSnapshot snapshot = Assert.IsType<FrameProfileSnapshot>(FrameProfiler.Latest);
            modules["Scripting"] = 99;
            Assert.Equal(3, snapshot.Modules["Scripting"]);
            Assert.Equal(2, snapshot.FixedSteps);
            ScriptProfileSample sample = Assert.Single(snapshot.Scripts);
            Assert.Equal(2, sample.Calls);
            Assert.InRange(sample.Milliseconds, 1.99, 2.01);
            FrameProfiler.EndFrame(1, 0, modules);
            FrameProfiler.BeginFrame(2);
            Assert.Single(snapshot.Scripts);
            Assert.Empty(FrameProfiler.Latest!.Scripts);
        }
        finally
        {
            FrameProfiler.Enabled = false;
            FrameProfiler.ProfileScripts = false;
        }
    }
}
