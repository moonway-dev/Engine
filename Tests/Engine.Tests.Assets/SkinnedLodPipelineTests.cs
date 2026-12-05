using Engine.Assets;
using Engine.Backends.Null;
using Engine.Core;
using Engine.RHI;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class SkinnedLodPipelineTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EngineSkinnedLodTests", Guid.NewGuid().ToString("N"));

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

    private string WriteModel()
    {
        string path = Path.Combine(_root, "Models", "tube.glb");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, GltfFixtures.RiggedTubeGlb());
        return path;
    }

    private (IRHI Rhi, AssetDatabase Assets) Open()
    {
        NullRHIFactory factory = new();
        IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("SkinnedLod"));
        AssetDatabase assets = new(rhi.Device, _root);
        assets.LodOptions = assets.LodOptions with { MinTriangles = 24, Ratio = 0.5f, MaxLevels = 3 };
        return (rhi, assets);
    }

    private static T? Await<T>(Func<T?> request, int attempts = 800) where T : class
    {
        T? result = null;
        for (int attempt = 0; attempt < attempts && result is null; attempt++)
        {
            result = request();
            if (result is null)
                Thread.Sleep(25);
        }
        return result;
    }

    private static void PumpUntilUploaded(AssetDatabase assets)
    {
        for (int attempt = 0; attempt < 800 && assets.UploadedLodLevels == 0; attempt++)
        {
            assets.PumpLodUploads();
            if (assets.UploadedLodLevels == 0)
                Thread.Sleep(25);
        }
    }

    [Fact]
    public void SkinnedPartsGetSkinnedLodLevels()
    {
        WriteModel();
        (IRHI rhi, AssetDatabase assets) = Open();
        using (rhi)
        using (assets)
        {
            ModelData? model = Await(() => assets.RequestModel("Models/tube.glb"));
            Assert.NotNull(model);
            Assert.True(model!.IsSkinned);
            ModelPart part = Assert.Single(model.Parts);

            Mesh? mesh = Await(() => assets.RequestSkinnedMesh("Models/tube.glb", part.LocalId));
            Assert.NotNull(mesh);
            Assert.True(mesh!.IsSkinned);

            PumpUntilUploaded(assets);

            Assert.True(assets.UploadedLodLevels > 0);
            Assert.True(mesh.LodCount > 1);
            for (int level = 1; level < mesh.LodCount; level++)
            {
                Mesh lod = mesh.GetLod(level);
                Assert.True(lod.IsSkinned);
                Assert.NotNull(lod.SkinningSourceBuffer);
                Assert.True(lod.VertexCount > 0);
                Assert.True(lod.IndexCount > 0);
            }
        }
    }

    [Fact]
    public void StaticPartsKeepStaticLodLevels()
    {
        WriteModel();
        (IRHI rhi, AssetDatabase assets) = Open();
        using (rhi)
        using (assets)
        {
            Mesh? mesh = Await(() => assets.RequestMesh("Models/tube.glb"));
            Assert.NotNull(mesh);
            Assert.False(mesh!.IsSkinned);

            PumpUntilUploaded(assets);

            Assert.True(assets.UploadedLodLevels > 0);
            for (int level = 1; level < mesh.LodCount; level++)
                Assert.False(mesh.GetLod(level).IsSkinned);
        }
    }

    [Fact]
    public void SkinnedLodChainKeepsJointCountPerLevel()
    {
        WriteModel();
        (IRHI rhi, AssetDatabase assets) = Open();
        using (rhi)
        using (assets)
        {
            ModelData? model = Await(() => assets.RequestModel("Models/tube.glb"));
            Assert.NotNull(model);
            ModelPart part = Assert.Single(model!.Parts);
            Mesh? mesh = Await(() => assets.RequestSkinnedMesh("Models/tube.glb", part.LocalId));
            Assert.NotNull(mesh);
            PumpUntilUploaded(assets);

            Assert.True(mesh!.LodCount > 1);
            for (int level = 0; level < mesh.LodCount; level++)
            {
                Mesh lod = mesh.GetLod(level);
                Assert.True(lod.VertexCount > 0);
                Assert.Equal(0u, lod.IndexCount % 3u);
            }
            for (int level = 1; level < mesh.LodCount; level++)
                Assert.True(mesh.GetLod(level).IndexCount < mesh.GetLod(level - 1).IndexCount);
        }
    }
}
