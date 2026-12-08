using Engine.Editor.Documents;
using Engine.Scene;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Rendering;

public sealed class HierarchyGroupingTests
{
    [Fact]
    public void GroupsLiveRootsOnlyDuringPlayAndTracksSceneChanges()
    {
        SceneModel editScene = new("Editor");
        GameObject editRoot = editScene.CreateObject("Edit root");
        editRoot.DontDestroyOnLoad();
        DelegatingSceneHost host = new(editScene);
        using SceneDocument document = new(host, editScene);
        Assert.False(document.IsPlaying);
        Assert.Equal(new[] { editRoot }, document.GetHierarchyRoots().SceneRoots);
        Assert.Empty(document.GetHierarchyRoots().PersistentRoots);

        SceneModel playScene = new("First");
        GameObject ordinary = playScene.CreateObject("Ordinary");
        GameObject persistent = playScene.CreateObject("Persistent");
        persistent.DontDestroyOnLoad();
        GameObject child = playScene.CreateObject("Child", ordinary);
        document.EnterPlayMode(playScene);
        Assert.True(document.IsPlaying);
        Assert.Equal(new[] { ordinary }, document.GetHierarchyRoots().SceneRoots);
        Assert.Equal(new[] { persistent }, document.GetHierarchyRoots().PersistentRoots);

        child.SetParent(null);
        Assert.Equal(new[] { ordinary, child }, document.GetHierarchyRoots().SceneRoots);
        playScene.Remove(persistent);
        Assert.Empty(document.GetHierarchyRoots().PersistentRoots);

        SceneModel next = new("Next");
        GameObject nextPersistent = next.CreateObject("Next persistent");
        nextPersistent.DontDestroyOnLoad();
        document.ReplacePlayScene(next);
        Assert.True(document.IsPlaying);
        Assert.Equal("Next", document.Scene.Name);
        Assert.Equal(new[] { nextPersistent }, document.GetHierarchyRoots().PersistentRoots);

        document.ExitPlayMode(editScene);
        Assert.False(document.IsPlaying);
        Assert.Equal(new[] { editRoot }, document.GetHierarchyRoots().SceneRoots);
        Assert.Empty(document.GetHierarchyRoots().PersistentRoots);
    }

    [Fact]
    public void ExternalSceneReplacementEndsPlayGrouping()
    {
        SceneModel editScene = new();
        DelegatingSceneHost host = new(editScene);
        using SceneDocument document = new(host, editScene);
        document.EnterPlayMode(new SceneModel("Play"));
        SceneModel replacement = new("Replacement");
        GameObject root = replacement.CreateObject();
        root.DontDestroyOnLoad();
        host.SetActiveScene(replacement);
        Assert.False(document.IsPlaying);
        Assert.Equal(new[] { root }, document.GetHierarchyRoots().SceneRoots);
        Assert.Empty(document.GetHierarchyRoots().PersistentRoots);
    }
}
