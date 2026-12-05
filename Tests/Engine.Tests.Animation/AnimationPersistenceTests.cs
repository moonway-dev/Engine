using Engine.Animation;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class AnimationPersistenceTests
{
    private sealed class PoseTarget : Component, ISkinPoseTarget
    {
        public Skeleton? Skeleton { get; set; }

        public int JointCount => Skeleton?.JointCount ?? 0;

        public string ModelKey { get; set; } = "rig";

        public Matrix4x4[]? Pose { get; private set; }

        public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices) => Pose = skinningMatrices.ToArray();
    }

    private static Scene.Scene NewScene()
    {
        ComponentRegistry registry = new();
        registry.Register(() => new AnimationPlayer());
        registry.Register(() => new AnimationTree());
        return new Scene.Scene("Persist", registry);
    }

    [Fact]
    public void MixerSettingsSurviveASceneRoundTrip()
    {
        Scene.Scene scene = NewScene();
        GameObject root = scene.CreateObject("Character");
        AnimationPlayer player = root.AddComponent<AnimationPlayer>();
        player.Model = "Models/rig.glb";
        player.LibraryAsset = "Models/rig.animlib";
        player.Autoplay = "Run";
        player.SpeedScale = 1.5f;
        player.Loop = false;
        player.PlaybackDefaultBlendTime = 0.25f;
        player.Weight = 0.75f;
        player.RootMotionTrack = "bones/Root";
        player.CallbackModeProcess = AnimationCallbackModeProcess.Physics;
        AnimationTree tree = scene.CreateObject("Tree").AddComponent<AnimationTree>();
        tree.Model = "Models/rig.glb";
        tree.LibraryAsset = "Models/rig.animlib";

        string json = SceneSerializer.ToJson(scene);
        Scene.Scene loaded = SceneSerializer.FromJson(json, scene.ComponentRegistry);

        AnimationPlayer loadedPlayer = Assert.IsType<AnimationPlayer>(loaded.FindById(root.Id)!.GetComponent<AnimationPlayer>());
        Assert.Equal("Models/rig.glb", loadedPlayer.Model);
        Assert.Equal("Models/rig.animlib", loadedPlayer.LibraryAsset);
        Assert.Equal("Run", loadedPlayer.Autoplay);
        Assert.Equal(1.5f, loadedPlayer.SpeedScale, 4);
        Assert.False(loadedPlayer.Loop);
        Assert.Equal(0.25f, loadedPlayer.PlaybackDefaultBlendTime, 4);
        Assert.Equal(0.75f, loadedPlayer.Weight, 4);
        Assert.Equal("bones/Root", loadedPlayer.RootMotionTrack);
        Assert.Equal(AnimationCallbackModeProcess.Physics, loadedPlayer.CallbackModeProcess);
        Assert.Equal(string.Empty, loadedPlayer.CurrentAnimation);
        AnimationTree loadedTree = loaded.EnumerateHierarchy()
            .SelectMany(gameObject => gameObject.Components)
            .OfType<AnimationTree>()
            .Single();
        Assert.Equal("Models/rig.animlib", loadedTree.LibraryAsset);
    }

    [Fact]
    public void AutoplayRunsAfterTheLibraryAssetResolves()
    {
        Skeleton skeleton = TestRig.TwoBone();
        AnimationClip clip = TestRig.TranslationClip(skeleton, 0, 2f);
        AnimationModelResolver.SkeletonResolver = name => name == "rig" ? skeleton : null;
        AnimationModelResolver.LibraryResolver = (library, _) => library == "Models/rig.animlib"
            ? new AnimationLibraryData { Library = AnimationLibrary.FromClip(clip, skeleton) }
            : null;
        try
        {
            Scene.Scene scene = NewScene();
            GameObject root = scene.CreateObject("Character");
            PoseTarget target = root.AddComponent<PoseTarget>();
            AnimationPlayer player = root.AddComponent<AnimationPlayer>();
            player.Model = "rig";
            player.LibraryAsset = "Models/rig.animlib";
            player.Autoplay = "Translation";

            player.Advance(0.25f);

            Assert.Equal("Translation", player.CurrentAnimation);
            Assert.True(player.IsPlaying);
            Assert.Equal(new string[] { "Translation" }, player.AnimationNames);
            Assert.NotNull(target.Pose);
            Assert.Equal(0.5f, target.Pose![0].M24, 3);
        }
        finally
        {
            AnimationModelResolver.Reset();
        }
    }
}
