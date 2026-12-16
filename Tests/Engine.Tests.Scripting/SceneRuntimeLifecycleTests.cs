using Engine.Scene;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Scripting;

public sealed class SceneRuntimeLifecycleTests
{
    [Fact]
    public void EndRuntimeStopsComponentsInReverseStartOrder()
    {
        List<string> events = [];
        SceneModel scene = new("Lifecycle");
        scene.CreateObject("First").AddComponent(new RuntimeProbe(events, "First"));
        scene.CreateObject("Second").AddComponent(new RuntimeProbe(events, "Second"));

        scene.BeginRuntime();
        scene.EndRuntime();

        Assert.Equal(["start:First", "start:Second", "stop:Second", "stop:First"], events);
    }

    [Fact]
    public void RepeatedBeginAndEndRuntimeInvokeEachLifecycleOnce()
    {
        List<string> events = [];
        SceneModel scene = new("Lifecycle");
        scene.CreateObject("Probe").AddComponent(new RuntimeProbe(events, "Probe"));

        scene.BeginRuntime();
        scene.BeginRuntime();
        scene.EndRuntime();
        scene.EndRuntime();

        Assert.Equal(["start:Probe", "stop:Probe"], events);
    }

    [Fact]
    public void RemovingComponentDuringRuntimeStopsIt()
    {
        List<string> events = [];
        SceneModel scene = new("Lifecycle");
        GameObject owner = scene.CreateObject("Probe");
        RuntimeProbe component = owner.AddComponent(new RuntimeProbe(events, "Probe"));
        scene.BeginRuntime();

        Assert.True(owner.RemoveComponent(component));
        scene.EndRuntime();

        Assert.Equal(["start:Probe", "stop:Probe"], events);
    }

    [Fact]
    public void TransferredDontDestroyObjectIsStoppedByDestinationScene()
    {
        List<string> events = [];
        SceneModel source = new("Source");
        SceneModel destination = new("Destination");
        source.CreateObject("Persistent").AddComponent(new RuntimeProbe(events, "Persistent", persistent: true));

        source.BeginRuntime();
        GameObject persistent = Assert.Single(source.RootObjects);
        source.MoveRootTo(persistent, destination);
        source.EndRuntime();
        destination.BeginRuntime();

        Assert.Equal(["start:Persistent"], events);
        destination.EndRuntime();
        destination.EndRuntime();
        Assert.Equal(["start:Persistent", "stop:Persistent"], events);
    }

    private sealed class RuntimeProbe(List<string> events, string name, bool persistent = false) : Component, ISceneRuntimeComponent
    {
        public void OnPlayStart()
        {
            events.Add($"start:{name}");
            if (persistent)
                Owner.DontDestroyOnLoad();
        }

        protected internal override void OnPlayStop() => events.Add($"stop:{name}");
    }
}
