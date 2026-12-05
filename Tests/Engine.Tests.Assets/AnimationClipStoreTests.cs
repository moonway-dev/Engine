using Engine.Animation;
using Engine.Assets;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class AnimationClipStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EngineClipStoreTests", Guid.NewGuid().ToString("N"));

    public AnimationClipStoreTests()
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

    private static AnimationClipAsset Asset()
    {
        return new AnimationClipAsset
        {
            Name = "Hop",
            Times = [0f, 1f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    JointName = "Root",
                    Translations = [Vector3.Zero, new Vector3(0f, 2f, 0f)],
                    Rotations = [Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One],
                },
            ],
            Events = [new AnimationEvent("Land", 1f)],
        };
    }

    [Fact]
    public void CreateWritesJsonAndMetaAndReloads()
    {
        AnimationClipAssetStore store = new(_root);

        AssetReference reference = store.Create(Path.Combine(_root, "Animations", "hop.anim"), Asset());

        Assert.False(reference.IsEmpty);
        Assert.True(File.Exists(Path.Combine(_root, "Animations", "hop.anim")));
        Assert.True(File.Exists(Path.Combine(_root, "Animations", "hop.anim.meta")));
        AnimationClipAsset loaded = store.Load(reference);
        Assert.Equal("Hop", loaded.Name);
        Assert.Equal([0f, 1f], loaded.Times);
        Assert.Equal("Root", loaded.Tracks[0].JointName);
        Assert.Equal(new Vector3(0f, 2f, 0f), loaded.Tracks[0].Translations[1]);
        Assert.Single(loaded.Events);
    }

    [Fact]
    public void CreateRejectsInvalidAndExistingPaths()
    {
        AnimationClipAssetStore store = new(_root);
        AnimationClipAsset broken = Asset();
        broken.Times = [0f, 0f];

        Assert.Throws<InvalidDataException>(() => store.Create(Path.Combine(_root, "broken.anim"), broken));
        store.Create(Path.Combine(_root, "hop.anim"), Asset());
        Assert.Throws<IOException>(() => store.Create(Path.Combine(_root, "hop.anim"), Asset()));
    }

    [Fact]
    public void SavePersistsEditsAndLoadReflectsThem()
    {
        AnimationClipAssetStore store = new(_root);
        AssetReference reference = store.Create(Path.Combine(_root, "hop.anim"), Asset());
        AnimationClipAsset edited = store.Load(reference);
        edited.InsertTime(0.5f);
        edited.SetKey(0, 1, new Vector3(3f, 0f, 0f), Quaternion.Identity, Vector3.One);

        store.Save(reference, edited);

        AnimationClipAsset loaded = store.Load(reference);
        Assert.Equal([0f, 0.5f, 1f], loaded.Times);
        Assert.Equal(new Vector3(3f, 0f, 0f), loaded.Tracks[0].Translations[1]);
    }

    [Fact]
    public void ResolveClipBuildsRuntimeClipForSkeleton()
    {
        AnimationClipAssetStore store = new(_root);
        AssetReference reference = store.Create(Path.Combine(_root, "hop.anim"), Asset());
        Skeleton skeleton = new(
            "Rig",
            ["Root", "Tip"],
            [-1, 0],
            [
                new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
                new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
            ]);

        AnimationClip? clip = store.ResolveClip(reference.Key, skeleton);

        Assert.NotNull(clip);
        Assert.Equal(2, clip!.JointCount);
        AnimationPose pose = new(skeleton);
        AnimationSampler.Sample(clip, 0.5f, pose);
        Assert.Equal(1f, pose.Translations[0].Y, 4);
    }

    [Fact]
    public void ResolveClipReportsBrokenAssets()
    {
        string path = Path.Combine(_root, "bad.anim");
        File.WriteAllText(path, "{ not json");
        AnimationClipAssetStore store = new(_root);
        List<string> diagnostics = [];
        store.Diagnostic += diagnostics.Add;

        Assert.Null(store.ResolveClip(path, null));
        Assert.NotEmpty(diagnostics);
    }

    [Fact]
    public void ModelClipsAreImportedAsAnimAssetsAndResolvedThroughTheDatabase()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Clips"));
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
        Assert.NotEmpty(model!.Clips);

        IReadOnlyList<AssetReference> clips = assets.GetModelClips("Models/rig.glb");

        Assert.Single(clips);
        string clipPath = assets.Catalog.ResolvePath(clips[0]);
        Assert.True(File.Exists(clipPath));
        Assert.EndsWith(".anim", clipPath);
        string relative = Path.GetRelativePath(_root, clipPath).Replace('\\', '/');
        AnimationClip? resolved = assets.GetClip("Models/rig.glb", relative);
        Assert.NotNull(resolved);
        Assert.Equal(model.Clips[0].Duration, resolved!.Duration, 4);
        Assert.Equal(model.Clips[0].JointCount, resolved.JointCount);
    }

    [Fact]
    public void GetClipFallsBackToModelClips()
    {
        NullRHIFactory factory = new();
        using IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Clips"));
        Directory.CreateDirectory(Path.Combine(_root, "Models"));
        File.WriteAllBytes(Path.Combine(_root, "Models", "rig.glb"), GltfFixtures.RiggedGlb());
        using AssetDatabase assets = new(rhi.Device, _root);

        AnimationClip? clip = null;
        for (int attempt = 0; attempt < 400 && clip is null; attempt++)
        {
            clip = assets.GetClip("Models/rig.glb", "Move");
            if (clip is null)
                Thread.Sleep(25);
        }

        Assert.NotNull(clip);
        Assert.Equal("Move", clip!.Name);
        Assert.NotNull(assets.GetClip("Models/rig.glb", string.Empty));
    }
}
