using Engine.Scene;
using Engine.Scripting;
using Xunit;
using SceneModel = Engine.Scene.Scene;
using ScriptScene = Engine.Scripting.Scene;

namespace Engine.Tests.Scripting;

public sealed class SceneQueryTests
{
    private interface ITarget { }
    private sealed class Target : ScriptBehaviour, ITarget { }
    private sealed class Marker : Component, ITarget { }

    private static Target Attach(GameObject owner)
    {
        Script script = owner.AddComponent<Script>();
        Target target = new() { Component = script };
        script.Instance = target;
        return target;
    }

    [Fact]
    public void TypeQueriesIncludeAllInstancesAndRespectHierarchy()
    {
        SceneModel scene = new();
        GameObject hidden = scene.CreateObject("Hidden");
        hidden.Active = false;
        Target inactive = Attach(scene.CreateObject("Child", hidden));
        GameObject root = scene.CreateObject("Root");
        root.AddComponent<Script>();
        Target first = Attach(root);
        first.Enabled = false;
        Target second = Attach(root);
        Marker marker = scene.CreateObject("Body", root).AddComponent<Marker>();
        marker.Enabled = false;
        Assert.Same(first, scene.FindFirstObjectByType<ITarget>());
        Assert.Same(inactive, scene.FindFirstObjectByType<ITarget>(true));
        Assert.Same(first, marker.FindAnyObjectByType<Target>());
        Assert.Equal(new ITarget[] { first, second, marker }, scene.FindObjectsByType<ITarget>());
        Assert.Equal(new[] { first, second }, root.GetComponents<Target>());
        Assert.Equal(new[] { root, marker.Owner }, scene.FindObjectsByType<GameObject>());
        Assert.Equal(new[] { root.Transform, marker.Transform }, scene.FindObjectsByType<Transform>());
        Assert.Same(root.Transform, scene.FindFirstObjectByType<Transform>());
        Assert.Same(first, marker.GetComponentInParent<Target>());
        Assert.Same(marker, first.GetComponentInChildren<Marker>());
        Assert.Equal(new ITarget[] { marker, first, second }, marker.GetComponentsInParent<ITarget>());
        Assert.Equal(new ITarget[] { first, second, marker }, root.GetComponentsInChildren<ITarget>(false));
        Assert.Same(marker, Assert.Single(first.GetComponentsInChildren<ITarget>()));
        second.Component.Instance = null;
        Assert.Same(first, Assert.Single(scene.FindObjectsByType<Target>()));
    }

    [Fact]
    public void NamePathAndTagsTrackReparenting()
    {
        SceneModel scene = new();
        GameObject car = scene.CreateObject("Car");
        GameObject body = scene.CreateObject("Body", car);
        GameObject wheel = scene.CreateObject("Wheel", body);
        wheel.Tag = "Front";
        Assert.Same(wheel, scene.Find("/Car/Body/Wheel"));
        Assert.Same(wheel, scene.Find("Wheel"));
        Assert.Same(wheel, scene.FindWithTag("Front"));
        Assert.Same(wheel.Transform, car.Transform.Find("Body/Wheel"));
        Assert.Null(car.Transform.Find("Wheel"));
        Assert.Same(car.Transform, wheel.Transform.Root);
        Assert.True(wheel.Transform.IsChildOf(body.Transform));
        Assert.True(body.Transform.IsChildOf(body.Transform));
        Assert.Equal(1, car.Transform.ChildCount);
        Assert.Same(body.Transform, car.Transform.GetChild(0));
        body.Active = false;
        Assert.Null(scene.FindWithTag("Front"));
        Assert.Same(wheel, scene.FindWithTag("Front", true));
        Assert.Null(scene.Find("Car/Body/Wheel", false));
        wheel.SetParent(car);
        Assert.Null(body.Transform.Find("Wheel"));
        Assert.Same(wheel, car.FindChild("Wheel"));
        Assert.False(wheel.Transform.IsChildOf(body.Transform));
        wheel.Destroy();
        Assert.Null(scene.FindWithTag("Front"));
    }

    [Fact]
    public void StaticQueriesUseActiveSceneAndBehavioursUseOwningScene()
    {
        SceneModel active = new(), other = new();
        Target first = Attach(active.CreateObject("First"));
        Target second = Attach(other.CreateObject("Second"));
        var original = ScriptScene.ActiveSceneProvider;
        try
        {
            ScriptScene.ActiveSceneProvider = () => active;
            Assert.Same(first, ScriptScene.FindFirstObjectByType<Target>());
            Assert.Same(first, Assert.Single(ScriptScene.FindObjectsByType<ITarget>()));
            Assert.Same(second, second.FindFirstObjectByType<Target>());
            Assert.Null(second.Find("First"));
            ScriptScene.ActiveSceneProvider = null;
            Assert.Null(ScriptScene.FindAnyObjectByType<Target>());
            Assert.Empty(ScriptScene.FindObjectsByType<Target>());
        }
        finally
        {
            ScriptScene.ActiveSceneProvider = original;
        }
    }
}
