using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class SkinnedModelImportTests
{
    private static ModelData LoadRigged()
    {
        TempDirectory directory = new();
        try
        {
            string path = directory.Write("rig.glb", GltfFixtures.RiggedGlb());
            ModelData model = ModelImporter.LoadModel(path);
            return model;
        }
        finally
        {
            directory.Dispose();
        }
    }

    [Fact]
    public void ImportsTheSkeletonHierarchyAndInverseBindMatrices()
    {
        ModelData model = LoadRigged();

        Assert.True(model.IsSkinned);
        Skeleton skeleton = model.Skeleton!;
        Assert.Equal(3, skeleton.JointCount);
        Assert.Equal(["Root", "Bone1", "Bone2"], skeleton.JointNames.ToArray());
        Assert.Equal([-1, 0, 1], skeleton.ParentIndices.ToArray());
        Assert.Equal(new Vector3(0f, 1f, 0f), skeleton.RestPose[1].Translation);
        Assert.Equal(new Vector3(0f, 1f, 0f), skeleton.RestPose[2].Translation);

        AnimationPose pose = new(skeleton);
        pose.UpdateModelAndSkinning();
        for (int joint = 0; joint < skeleton.JointCount; joint++)
        {
            Matrix4x4 skin = pose.SkinningMatrices[joint];
            Assert.InRange(MathF.Abs(skin.M11 - 1f), 0f, 1e-4f);
            Assert.InRange(MathF.Abs(skin.M14), 0f, 1e-4f);
            Assert.InRange(MathF.Abs(skin.M24), 0f, 1e-4f);
        }
        Assert.Equal(new Vector3(0f, 2f, 0f), pose.ModelMatrices[2].Translation);
    }

    [Fact]
    public void ImportsSkinWeightsForEveryVertex()
    {
        ModelData model = LoadRigged();

        SkinWeights skin = model.Skin!;
        Assert.Equal(model.Vertices.Length, skin.VertexCount);
        for (int vertex = 0; vertex < skin.VertexCount; vertex++)
        {
            float total = 0f;
            for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
            {
                int index = (vertex * SkinWeights.InfluencesPerVertex) + slot;
                Assert.InRange(skin.JointIndices[index], 0, 2);
                total += skin.Weights[index];
            }
            Assert.InRange(total, 0.999f, 1.001f);
        }
        Assert.Equal(1, skin.JointIndices[0]);
        Assert.Equal(1f, skin.Weights[0]);
        Assert.Equal(2, skin.JointIndices[4]);
        HashSet<(int Joint, float Weight)> third = [];
        for (int slot = 0; slot < SkinWeights.InfluencesPerVertex; slot++)
        {
            int index = 8 + slot;
            if (skin.Weights[index] > 0f)
                third.Add((skin.JointIndices[index], skin.Weights[index]));
        }
        Assert.Contains((1, 0.5f), third);
        Assert.Contains((2, 0.5f), third);
    }

    [Fact]
    public void ImportsAnimationClipsResampledOntoTheSkeleton()
    {
        ModelData model = LoadRigged();

        AnimationClip clip = Assert.Single(model.Clips);
        Assert.Equal("Move", clip.Name);
        Assert.Equal(1f, clip.Duration, 3);
        Assert.Equal(3, clip.Tracks.Length);
        Assert.Null(clip.Tracks[0]);
        Assert.NotNull(clip.Tracks[1]);
        Assert.Null(clip.Tracks[2]);
        Assert.Equal(1, clip.AnimatedJointCount);
        Assert.True(clip.Loops);

        AnimationPose pose = new(model.Skeleton!);
        AnimationSampler.Sample(clip, 0f, pose, loop: false);
        Assert.Equal(new Vector3(0f, 1f, 0f), pose.Translations[1]);
        AnimationSampler.Sample(clip, 0.5f, pose, loop: false);
        Assert.Equal(new Vector3(0f, 2f, 0f), pose.Translations[1]);
        AnimationSampler.Sample(clip, 1f, pose, loop: false);
        Assert.Equal(new Vector3(0f, 3f, 0f), pose.Translations[1]);
        Assert.Equal(new Vector3(0f, 1f, 0f), pose.Translations[2]);
    }

    [Fact]
    public void SkinnedModelRoundTripsThroughTheModelCache()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineSkinnedCacheTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string source = Path.Combine(directory, "rig.glb");
            File.WriteAllBytes(source, GltfFixtures.RiggedGlb());
            string cache = Path.Combine(directory, "Cache");

            ModelData cold = ModelCache.Load(source, cache, out bool first);
            Assert.False(first);
            ModelData warm = ModelCache.Load(source, cache, out bool second);

            Assert.True(second);
            Assert.NotNull(warm.Skeleton);
            Assert.NotNull(warm.Skin);
            Assert.Equal(cold.Skeleton!.JointNames.ToArray(), warm.Skeleton!.JointNames.ToArray());
            Assert.Equal(cold.Skeleton.ParentIndices.ToArray(), warm.Skeleton.ParentIndices.ToArray());
            Assert.Equal(cold.Skeleton.RestPose[2].Translation, warm.Skeleton.RestPose[2].Translation);
            Assert.Equal(cold.Skeleton.InverseBindMatrices[1].M24, warm.Skeleton.InverseBindMatrices[1].M24, 4);
            Assert.Equal(cold.Skin!.JointIndices.ToArray(), warm.Skin!.JointIndices.ToArray());
            Assert.Equal(cold.Skin.Weights.ToArray(), warm.Skin.Weights.ToArray());
            Assert.Equal(cold.Clips.Length, warm.Clips.Length);
            Assert.Equal(cold.Clips[0].Times, warm.Clips[0].Times);
            Assert.Equal(cold.Clips[0].Name, warm.Clips[0].Name);
            Assert.Equal(cold.Clips[0].Tracks[1]!.Translations, warm.Clips[0].Tracks[1]!.Translations);
            Assert.Equal(cold.Clips[0].Tracks[1]!.Rotations, warm.Clips[0].Tracks[1]!.Rotations);
            Assert.Null(warm.Clips[0].Tracks[0]);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void StaticModelsHaveNoSkeletonOrSkin()
    {
        TempDirectory directory = new();
        try
        {
            string path = directory.Write("plain.gltf", GltfFixtures.TextGltf());
            ModelData model = ModelImporter.LoadModel(path);
            Assert.False(model.IsSkinned);
            Assert.Null(model.Skeleton);
            Assert.Null(model.Skin);
            Assert.Empty(model.Clips);
        }
        finally
        {
            directory.Dispose();
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "EngineSkinnedImportTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, byte[] content)
        {
            string target = System.IO.Path.Combine(Path, name);
            File.WriteAllBytes(target, content);
            return target;
        }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
    }
}
