using Engine.Animation;
using Engine.Assets;
using Engine.Backends.Null;
using Engine.Core;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class AnimationLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EngineAnimationLibraryTests", Guid.NewGuid().ToString("N"));

    public AnimationLibraryTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private static AnimationLibraryAsset Asset()
    {
        AnimationGraph graph = new() { Root = "Output" };
        graph.Nodes.Add(new AnimationGraphNode { Name = "Idle", Type = AnimationGraphNodeType.Clip, Animation = "Idle" });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Locomotion",
            Type = AnimationGraphNodeType.BlendSpace1D,
            Parameter = "parameters/speed",
            Value = 0.5f,
            MinSpace = 0f,
            MaxSpace = 1f,
            Points = [new AnimationGraphPoint { Node = "Idle", Position = 0f }],
        });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Machine",
            Type = AnimationGraphNodeType.StateMachine,
            StartState = "Locomotion",
            Points = [new AnimationGraphPoint { Node = "Locomotion" }, new AnimationGraphPoint { Node = "Idle" }],
            Transitions =
            [
                new AnimationGraphTransition
                {
                    From = "Idle",
                    To = "Locomotion",
                    XfadeTime = 0.25f,
                    SwitchMode = AnimationNodeStateMachineSwitchMode.Sync,
                    AdvanceMode = AnimationNodeStateMachineAdvanceMode.Auto,
                },
            ],
        });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Output", Type = AnimationGraphNodeType.Output, In = "Machine" });
        return new AnimationLibraryAsset
        {
            Name = "Character",
            Clips =
            [
                new AnimationClipEntry { Name = "Idle", Clip = "Imported/rig/Idle.anim" },
                new AnimationClipEntry { Name = "Run", Clip = "Imported/rig/Run.anim" },
            ],
            Graph = graph,
        };
    }

    [Fact]
    public void LibraryAssetRoundTripsThroughJson()
    {
        AnimationLibraryAsset asset = Asset();

        string json = System.Text.Json.JsonSerializer.Serialize(asset, AnimationLibraryAsset.JsonOptions);
        AnimationLibraryAsset restored = System.Text.Json.JsonSerializer.Deserialize<AnimationLibraryAsset>(json, AnimationLibraryAsset.JsonOptions)!;

        Assert.Contains("\"StateMachine\"", json);
        Assert.Contains("\"Sync\"", json);
        Assert.Equal(asset.Clips.Select(clip => clip.Name), restored.Clips.Select(clip => clip.Name));
        Assert.Equal(asset.Clips.Select(clip => clip.Clip), restored.Clips.Select(clip => clip.Clip));
        Assert.NotNull(restored.Graph);
        Assert.Equal(asset.Graph!.Root, restored.Graph!.Root);
        Assert.Equal(asset.Graph.Nodes.Count, restored.Graph.Nodes.Count);
        Assert.Equal(string.Empty, restored.Graph.Validate());
        Assert.NotNull(AnimationGraphBuilder.Build(restored.Graph));
    }

    [Fact]
    public void StoreSavesLoadsAndReportsBrokenFiles()
    {
        AnimationLibraryAssetStore store = new(_root);
        AssetReference reference = store.Create("Characters/Hero.animlib", Asset());

        AnimationLibraryAsset loaded = store.Load(reference);
        Assert.Equal("Character", loaded.Name);
        Assert.Equal(2, loaded.Clips.Length);
        Assert.True(store.Exists("Characters/Hero.animlib"));

        loaded.Name = "Renamed";
        store.Save(reference, loaded);
        Assert.Equal("Renamed", store.Load(reference).Name);

        File.WriteAllText(Path.Combine(_root, "Characters", "Broken.animlib"), "{ not json");
        Assert.Null(store.Resolve("Characters/Broken.animlib"));
        Assert.NotEmpty(store.Diagnostics);
    }

    [Fact]
    public void ValidateRejectsDuplicatesMissingPathsAndBrokenGraphs()
    {
        AnimationLibraryAsset duplicate = Asset();
        duplicate.Clips = [.. duplicate.Clips, new AnimationClipEntry { Name = "Idle", Clip = "other.anim" }];
        Assert.Throws<InvalidDataException>(duplicate.Validate);

        AnimationLibraryAsset missingPath = Asset();
        missingPath.Clips[0].Clip = string.Empty;
        Assert.Throws<InvalidDataException>(missingPath.Validate);

        AnimationLibraryAsset brokenGraph = Asset();
        brokenGraph.Graph!.Root = "Nowhere";
        Assert.Throws<InvalidDataException>(brokenGraph.Validate);

        Assert.Throws<InvalidDataException>(() => new AnimationLibraryAsset { Version = 0 }.Validate());
    }

    [Fact]
    public void DatabaseResolvesClipsAndGraphFromTheLibraryAsset()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Library"));
        Directory.CreateDirectory(Path.Combine(_root, "Models"));
        File.WriteAllBytes(Path.Combine(_root, "Models", "rig.glb"), GltfFixtures.RiggedGlb());
        using AssetDatabase assets = new(rhi.Device, _root);

        ModelData? model = null;
        for (int attempt = 0; attempt < 400 && model is null; attempt++)
        {
            model = assets.RequestModel("Models/rig.glb");
            if (model is null)
                Thread.Sleep(25);
        }
        Assert.NotNull(model);

        IReadOnlyList<AssetReference> clips = assets.GetModelClips("Models/rig.glb");
        Assert.NotEmpty(clips);
        string clipPath = Path.GetRelativePath(_root, assets.Catalog.ResolvePath(clips[0])).Replace('\\', '/');

        AnimationGraph graph = new() { Root = "Output" };
        graph.Nodes.Add(new AnimationGraphNode { Name = "Only", Type = AnimationGraphNodeType.Clip, Animation = "Only" });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Output", Type = AnimationGraphNodeType.Output, In = "Only" });
        AnimationLibraryAsset library = new()
        {
            Name = "Rig",
            Clips =
            [
                new AnimationClipEntry { Name = "Only", Clip = clipPath },
                new AnimationClipEntry { Name = "Missing", Clip = "Imported/rig/Nowhere.anim" },
            ],
            Graph = graph,
        };
        assets.Libraries.Create("Models/rig.animlib", library);

        List<string> diagnostics = [];
        assets.Diagnostic += diagnostics.Add;
        AnimationLibraryData? data = assets.GetAnimationLibrary("Models/rig.animlib", "Models/rig.glb");

        Assert.NotNull(data);
        Assert.Equal(new string[] { "Only" }, data!.Library.AnimationNames);
        Assert.NotNull(AnimationGraphBuilder.Build(data.Graph));
        Assert.Equal(model!.Clips[0].Duration, data.Library.GetAnimation("Only")!.ResolvedLength, 4);
        Assert.Contains(diagnostics, message => message.Contains("Missing", StringComparison.Ordinal));
    }

    [Fact]
    public void TreeBuildsItsGraphFromTheLibraryAsset()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Library"));
        Directory.CreateDirectory(Path.Combine(_root, "Models"));
        File.WriteAllBytes(Path.Combine(_root, "Models", "rig.glb"), GltfFixtures.RiggedGlb());
        using AssetDatabase assets = new(rhi.Device, _root);

        ModelData? model = null;
        for (int attempt = 0; attempt < 400 && model is null; attempt++)
        {
            model = assets.RequestModel("Models/rig.glb");
            if (model is null)
                Thread.Sleep(25);
        }
        Assert.NotNull(model);
        string clipPath = Path.GetRelativePath(_root, assets.Catalog.ResolvePath(assets.GetModelClips("Models/rig.glb")[0])).Replace('\\', '/');

        AnimationGraph graph = new() { Root = "Output" };
        graph.Nodes.Add(new AnimationGraphNode { Name = "Idle", Type = AnimationGraphNodeType.Clip, Animation = "Idle" });
        graph.Nodes.Add(new AnimationGraphNode
        {
            Name = "Blend",
            Type = AnimationGraphNodeType.Blend2,
            In = "Idle",
            Blend = "Idle",
            Parameter = "parameters/amount",
            Value = 0f,
        });
        graph.Nodes.Add(new AnimationGraphNode { Name = "Output", Type = AnimationGraphNodeType.Output, In = "Blend" });
        assets.Libraries.Create("Models/rig.animlib", new AnimationLibraryAsset
        {
            Name = "Rig",
            Clips = [new AnimationClipEntry { Name = "Idle", Clip = clipPath }],
            Graph = graph,
        });

        AnimationModelResolver.SkeletonResolver = assets.GetModelSkeleton;
        AnimationModelResolver.LibraryResolver = assets.GetAnimationLibrary;
        try
        {
            Scene.Scene scene = new("Tree");
            GameObject root = scene.CreateObject("Character");
            AnimationTree tree = root.AddComponent<AnimationTree>();
            tree.Model = "Models/rig.glb";
            tree.LibraryAsset = "Models/rig.animlib";

            tree.Advance(0f);

            Assert.Equal(new string[] { "Idle" }, tree.AnimationNames);
            AnimationNodeOutput output = Assert.IsType<AnimationNodeOutput>(tree.TreeRoot);
            Assert.IsType<AnimationNodeBlend2>(output.Child);
        }
        finally
        {
            AnimationModelResolver.Reset();
        }
    }
}
