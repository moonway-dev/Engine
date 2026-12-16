using Engine.Assets;
using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainBrushMaskTests
{
    [Fact]
    public void SoftAndHardMasksHaveDistinctProfilesAndRejectOutsideSamples()
    {
        Assert.True(TerrainBrushMask.Soft.Sample(0.5f, 0.5f) > 0.95f);
        Assert.True(TerrainBrushMask.Soft.Sample(0.1f, 0.5f) < TerrainBrushMask.Soft.Sample(0.5f, 0.5f));
        Assert.Equal(1f, TerrainBrushMask.Hard.Sample(0.5f, 0.5f));
        Assert.Equal(0f, TerrainBrushMask.Hard.Sample(0f, 0f));
        Assert.Equal(0f, TerrainBrushMask.Soft.Sample(-0.01f, 0.5f));
        Assert.Equal(0f, TerrainBrushMask.Hard.Sample(1.01f, 0.5f));
    }

    [Fact]
    public void LoadedTextureMaskUsesBrightnessAlphaAndBilinearInterpolation()
    {
        string root = Path.Combine(Path.GetTempPath(), "terrain-brush-mask-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "mask.tga");
            File.WriteAllBytes(path, CreateTga());
            var scene = new Scene.Scene("Terrain brush mask tests");
            using var document = new SceneDocument(new DelegatingSceneHost(scene), scene);
            using var context = new EditorContext(document, root);
            TerrainBrushMask mask = TerrainBrushMask.Load(context, context.Materials.GetReference(path));

            Assert.Equal(0f, mask.Sample(0f, 0f));
            Assert.Equal(0.5f, mask.Sample(0.5f, 0.5f), 2);
            Assert.Equal(0f, mask.Sample(-0.1f, 0.5f));
            Assert.Equal(1f, mask.Sample(0f, 0f, 90f), 4);
            Assert.Equal(0f, mask.Sample(float.NaN, 0.5f));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static byte[] CreateTga()
    {
        byte[] image = new byte[18 + 2 * 2 * 4];
        image[2] = 2;
        image[12] = 2;
        image[14] = 2;
        image[16] = 32;
        image[17] = 0x28;
        byte[] rgba = [0, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 0, 0, 0, 255];
        for (int i = 0; i < 4; i++)
        {
            image[18 + i * 4] = rgba[i * 4 + 2];
            image[18 + i * 4 + 1] = rgba[i * 4 + 1];
            image[18 + i * 4 + 2] = rgba[i * 4];
            image[18 + i * 4 + 3] = rgba[i * 4 + 3];
        }
        return image;
    }
}
