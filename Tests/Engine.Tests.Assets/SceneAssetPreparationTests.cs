using Engine.Assets;
using Engine.Audio;
using Engine.Backends.Null;
using Engine.Editor;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class SceneAssetPreparationTests
{
    [Fact]
    public void PendingResourcesDoNotBlockOtherStagesAndDuplicateRequestsRunOnce()
    {
        using SceneAssetPreparation preparation = new(null);
        bool ready = false;
        int completed = 0;
        preparation.Add("preparing terrain", "terrain", () => ready);
        preparation.Add("preparing audio", "audio", () => { completed++; return true; });
        preparation.Add("preparing audio", "audio", () => throw new InvalidOperationException());
        for (int index = 0; index < 5; index++)
            preparation.Pump();
        Assert.Equal(2, preparation.Total);
        Assert.Equal(1, preparation.Resolved);
        Assert.Equal(1, preparation.Pending);
        Assert.Equal(1, completed);
        ready = true;
        preparation.Pump();
        Assert.Equal(0, preparation.Pending);
    }

    [Fact]
    public void PartialPreparationAdvancesProgressBeforeTheResourceCompletes()
    {
        using SceneAssetPreparation preparation = new(null);
        float progress = 0f;
        preparation.Add("preparing terrain", "terrain", () => progress == 1f, () => progress);
        preparation.Pump();
        Assert.Equal(0f, preparation.Progress);
        progress = 0.5f;
        preparation.Pump();
        Assert.Equal(0.5f, preparation.Progress);
        Assert.Equal(1, preparation.Pending);
        Assert.Equal(0, preparation.Resolved);
        progress = 1f;
        preparation.Pump();
        Assert.Equal(1f, preparation.Progress);
        Assert.Equal(0, preparation.Pending);
    }

    [Fact]
    public void EditorPreparationIncludesAwakeAndPreloadedAudioAndKeepsOtherClipsLazy()
    {
        Scene.Scene scene = new("Audio preparation");
        Add("preload.wav", true, false);
        Add("awake.wav", false, true);
        Add("preload.wav", true, true);
        Add("lazy.wav", false, false);
        Add("disabled.wav", true, true).Enabled = false;
        using AudioModule audio = new();
        using EditorSceneAssetSource source = new(null, scene, audio: audio);
        source.BeginSceneAssets(scene);
        Assert.Equal(2, source.TotalAssets);
        Assert.Equal(2, source.PendingAssets);
        source.PumpSceneAssets();
        Assert.Equal("preparing audio", source.Stage);
        Assert.Equal(0, source.PendingAssets);

        AudioSource Add(string clip, bool preload, bool awake)
        {
            AudioSource source = scene.CreateObject(clip).AddComponent<AudioSource>();
            source.Clip = clip;
            source.Preload = preload;
            source.PlayOnAwake = awake;
            return source;
        }
    }

    [Fact]
    public void PreparationLoadsTexturesUsedByParticlesTrailsDecalsAndMeshMaterials()
    {
        string root = Path.Combine(Path.GetTempPath(), "engine-preparation-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root);
            Scene.Scene scene = new("Effects");
            ParticleSystem particles = scene.CreateObject("Particles").AddComponent<ParticleSystem>();
            particles.Renderer.Material = Material("particles");
            particles.Renderer.TrailMaterial = Material("particle-trail");
            DecalTrail trail = scene.CreateObject("Trail").AddComponent<DecalTrail>();
            trail.MaterialAsset = Material("trail");
            Decal decal = scene.CreateObject("Decal").AddComponent<Decal>();
            decal.MaterialAsset = Material("decal");
            MeshRenderer mesh = scene.CreateObject("Mesh").AddComponent<MeshRenderer>();
            mesh.MaterialAsset = trail.MaterialAsset;
            using SceneAssetPreparation preparation = new(assets);
            preparation.AddObjects(scene.EnumerateHierarchy());
            int total = preparation.Total;
            Assert.True(total >= 32);
            foreach (string name in new[] { "particles", "particle-trail", "trail", "decal" })
                Assert.Equal(0, assets.GetTextureRevision(name + ".png"));
            for (int index = 0; index < 100 && preparation.Pending > 0; index++)
                preparation.Pump();
            Assert.Equal(total, preparation.Total);
            Assert.Equal(total, preparation.Resolved);
            foreach (string name in new[] { "particles", "particle-trail", "trail", "decal" })
                Assert.True(assets.GetTextureRevision(name + ".png") > 0);

            AssetReference Material(string name)
            {
                File.WriteAllBytes(Path.Combine(root, name + ".png"), ImageLoaderTests.CreatePng(1, 1));
                MaterialAsset material = new();
                material.SetOverride("AlbedoTexture", new AssetReference(name + ".png"));
                return assets.Materials.Create(name + ".material", material);
            }
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
