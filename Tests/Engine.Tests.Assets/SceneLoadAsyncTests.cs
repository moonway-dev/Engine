using Engine.Core;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class SceneLoadAsyncTests : IDisposable
{
    private readonly string _root;

    public SceneLoadAsyncTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-scene-load-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        WriteScene("""
            { "objects": [ { "name": "Root", "components": [
                { "type": "MeshRenderer", "properties": { "ResourceKey": "Models/mesh.obj" } } ] } ] }
            """);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string ScenePath => Path.Combine(_root, "Scenes", "Main.scene");

    private void WriteScene(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath)!);
        File.WriteAllText(ScenePath, json);
    }

    [Fact]
    public void LoadAsyncCompletesOnlyAfterEveryAssetRequestIsSatisfied()
    {
        StubAssetSource assets = new(pending: 3);
        MainThreadDispatcher dispatcher = new();
        List<SceneLoadProgress> reported = [];
        Task<SceneModel> task = SceneManager.LoadAsync(ScenePath, assets, dispatcher, log: null, progress: new Relay(reported.Add));

        for (int index = 0; index < 200 && !task.IsCompleted; index++)
        {
            if (assets.PendingAssets > 0)
                Assert.False(task.IsCompleted);
            Pump(dispatcher);
        }

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Equal(0, assets.PendingAssets);
        Assert.Equal(3, assets.PumpCount);
        Assert.Equal("Root", Assert.Single(task.Result.RootObjects).Name);
        Assert.True(reported.Count > 0);
        Assert.Equal(1f, reported[^1].Value, 3);
        Assert.Equal("scene ready", reported[^1].Stage);
    }

    [Fact]
    public void LoadAsyncReportsProgressInOrder()
    {
        StubAssetSource assets = new(pending: 2);
        MainThreadDispatcher dispatcher = new();
        List<SceneLoadProgress> reported = [];
        Task<SceneModel> task = SceneManager.LoadAsync(ScenePath, assets, dispatcher, log: null, progress: new Relay(reported.Add));

        for (int index = 0; index < 200 && !task.IsCompleted; index++)
            Pump(dispatcher);

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Contains(reported, progress => progress.Stage == "scene parsed");
        Assert.Contains(reported, progress => progress.Stage == "scene restored");
        for (int index = 1; index < reported.Count; index++)
            Assert.True(reported[index].Value >= reported[index - 1].Value);
    }

    [Fact]
    public void LoadAsyncIsCancelledWhileAssetsAreStillPending()
    {
        StubAssetSource assets = new(pending: 5);
        MainThreadDispatcher dispatcher = new();
        using CancellationTokenSource cancellation = new();
        Task<SceneModel> task = SceneManager.LoadAsync(ScenePath, assets, dispatcher, cancellationToken: cancellation.Token);

        for (int index = 0; index < 200 && assets.TotalAssets == 0; index++)
            Pump(dispatcher);
        Assert.True(assets.TotalAssets > 0);
        Assert.True(assets.PendingAssets > 0);

        cancellation.Cancel();
        for (int index = 0; index < 200 && !task.IsCompleted; index++)
            Pump(dispatcher);

        Assert.True(task.IsCanceled);
        Assert.Equal(false, assets.Completed);
        Assert.Equal(1, assets.EndCount);
    }

    [Fact]
    public void LoadAsyncReportsPreparationStagesAndEndsSourceAfterAllRequests()
    {
        StubAssetSource assets = new(pending: 4);
        MainThreadDispatcher dispatcher = new();
        List<SceneLoadProgress> reported = [];
        Task<SceneModel> task = SceneManager.LoadAsync(ScenePath, assets, dispatcher, progress: new Relay(reported.Add));
        for (int index = 0; index < 200 && !task.IsCompleted; index++)
            Pump(dispatcher);
        Assert.True(task.IsCompletedSuccessfully);
        Assert.Contains(reported, progress => progress.Stage == "preparing terrain" && progress.Value < 1f);
        Assert.Contains(reported, progress => progress.Stage == "preparing audio" && progress.Value < 1f);
        Assert.Equal(true, assets.Completed);
        Assert.Equal(1, assets.EndCount);
        Assert.Equal(1f, reported[^1].Value);
    }

    [Fact]
    public void SourceFailureReleasesPreparationWithoutReportingReady()
    {
        StubAssetSource assets = new(pending: 3, fail: true);
        MainThreadDispatcher dispatcher = new();
        List<SceneLoadProgress> reported = [];
        Task<SceneModel> task = SceneManager.LoadAsync(ScenePath, assets, dispatcher, progress: new Relay(reported.Add));
        for (int index = 0; index < 200 && !task.IsCompleted; index++)
            Pump(dispatcher);
        Assert.True(task.IsFaulted);
        Assert.IsType<InvalidOperationException>(task.Exception!.GetBaseException());
        Assert.Equal(false, assets.Completed);
        Assert.Equal(1, assets.EndCount);
        Assert.DoesNotContain(reported, progress => progress.Value == 1f || progress.Stage == "scene ready");
    }

    [Fact]
    public void UnknownComponentsAreReportedButDoNotPreventTheLoad()
    {
        WriteScene("""
            { "objects": [ { "name": "Ghost", "components": [ { "type": "NotAComponent" } ] } ] }
            """);
        StubAssetSource assets = new(pending: 0);
        MainThreadDispatcher dispatcher = new();
        Task<SceneModel> task = SceneManager.LoadAsync(ScenePath, assets, dispatcher);

        for (int index = 0; index < 200 && !task.IsCompleted; index++)
            Pump(dispatcher);

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Equal("Ghost", Assert.Single(task.Result.RootObjects).Name);
        Assert.NotEmpty(task.Result.Diagnostics);
    }

    [Fact]
    public async Task MissingSceneFailsWithoutAssetsBeingRequested()
    {
        StubAssetSource assets = new(pending: 1);
        MainThreadDispatcher dispatcher = new();
        Task<SceneModel> task = SceneManager.LoadAsync(Path.Combine(_root, "Scenes", "Missing.scene"), assets, dispatcher);

        await Assert.ThrowsAnyAsync<Exception>(() => task);
        Assert.Equal(0, assets.BeginCount);
    }

    private static void Pump(MainThreadDispatcher dispatcher)
    {
        dispatcher.Process();
        Thread.Sleep(20);
    }

    private sealed class Relay(Action<SceneLoadProgress> handler) : IProgress<SceneLoadProgress>
    {
        public void Report(SceneLoadProgress value) => handler(value);
    }

    private sealed class StubAssetSource(int pending, bool fail = false) : ISceneAssetSource
    {
        private int _pending;

        public int BeginCount { get; private set; }

        public int PumpCount { get; private set; }

        public int EndCount { get; private set; }

        public bool? Completed { get; private set; }

        public string Stage => _pending > 2 ? "preparing terrain" : "preparing audio";

        public void EndSceneAssets(bool completed)
        {
            EndCount++;
            Completed = completed;
        }

        public int TotalAssets { get; private set; }

        public int ResolvedAssets => Math.Max(0, TotalAssets - PendingAssets);

        public int PendingAssets => _pending;

        public void BeginSceneAssets(SceneModel scene)
        {
            BeginCount++;
            _pending = pending;
            TotalAssets = pending;
        }

        public void PumpSceneAssets()
        {
            PumpCount++;
            if (fail)
                throw new InvalidOperationException("Preparation failed.");
            if (_pending > 0)
                _pending--;
        }
    }
}
