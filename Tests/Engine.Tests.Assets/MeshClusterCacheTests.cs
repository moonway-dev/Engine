using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class MeshClusterCacheTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "EngineClusterCache", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private string CreateSource(string name = "model.obj", string contents = "v 0 0 0\n")
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, name);
        File.WriteAllText(path, contents);
        return path;
    }

    private static MeshClusterBuildResult BuildSample()
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        const int segments = 40;
        const int rings = 20;
        for (int ring = 0; ring <= rings; ring++)
        for (int segment = 0; segment <= segments; segment++)
        {
            float u = (float)segment / segments;
            float v = (float)ring / rings;
            float phi = v * MathF.PI;
            float theta = u * MathF.Tau;
            Vector3 position = new(
                MathF.Sin(phi) * MathF.Cos(theta),
                MathF.Cos(phi),
                MathF.Sin(phi) * MathF.Sin(theta));
            vertices.Add(new Vertex
            {
                Position = position,
                Normal = position,
                UV = new Vector2(u, v),
                Tangent = new Vector4(1f, 0f, 0f, 1f),
            });
        }
        int stride = segments + 1;
        for (int ring = 0; ring < rings; ring++)
        for (int segment = 0; segment < segments; segment++)
        {
            uint a = (uint)(ring * stride + segment);
            uint b = a + 1;
            uint c = (uint)((ring + 1) * stride + segment);
            uint d = c + 1;
            indices.Add(a); indices.Add(c); indices.Add(b);
            indices.Add(b); indices.Add(c); indices.Add(d);
        }
        return MeshClusterBuilder.Build([.. vertices], [.. indices],
            new MeshClusterOptions(TrianglesPerCluster: 64, ProxyTrianglePercent: 25f));
    }

    [Fact]
    public void RoundTripKeepsEveryStream()
    {
        string source = CreateSource();
        MeshClusterOptions options = new(TrianglesPerCluster: 64, ProxyTrianglePercent: 25f);
        MeshClusterBuildResult built = BuildSample();
        MeshClusterCache.Save(source, "0", options, _directory, built);

        MeshClusterBuildResult? loaded = MeshClusterCache.TryLoad(source, "0", options, _directory);

        Assert.NotNull(loaded);
        Assert.Equal(built.Clusters.Vertices, loaded!.Clusters.Vertices);
        Assert.Equal(built.Clusters.Indices, loaded.Clusters.Indices);
        Assert.Equal(built.Clusters.Clusters, loaded.Clusters.Clusters);
        Assert.Equal(built.Clusters.Groups, loaded.Clusters.Groups);
        Assert.Equal(built.Clusters.Levels, loaded.Clusters.Levels);
        Assert.Equal(built.Clusters.SourceTriangleCount, loaded.Clusters.SourceTriangleCount);
        Assert.Equal(built.Clusters.Skin is null, loaded.Clusters.Skin is null);
        Assert.NotNull(loaded.Proxy);
        Assert.Equal(built.Proxy!.Indices, loaded.Proxy!.Indices);
        Assert.Equal(built.Proxy.Vertices, loaded.Proxy.Vertices);
    }

    [Fact]
    public void RoundTripKeepsSkinWeights()
    {
        string source = CreateSource("skinned.obj", "v 0 0 0\nv 0 0 0\n");
        List<Vertex> vertices = [];
        List<uint> indices = [];
        for (int index = 0; index < 400; index++)
        {
            float angle = index * MathF.Tau / 20f;
            vertices.Add(new Vertex
            {
                Position = new Vector3(MathF.Cos(angle), index * 0.01f, MathF.Sin(angle)),
                Normal = Vector3.Up,
                UV = new Vector2(index % 20 / 20f, index / 400f),
                Tangent = new Vector4(1f, 0f, 0f, 1f),
            });
        }
        for (int index = 0; index < 340; index++)
        {
            uint a = (uint)index;
            indices.Add(a); indices.Add(a + 1); indices.Add(a + 21);
            indices.Add(a + 1); indices.Add(a + 22); indices.Add(a + 21);
        }
        MeshClusterOptions options = new(TrianglesPerCluster: 32, ClustersPerGroup: 4);
        MeshClusterBuildResult built = MeshClusterBuilder.Build([.. vertices], [.. indices], options, default,
            SkinWeights.BindSingle(vertices.Count, 2));
        Assert.True(built.Clusters.IsSkinned);
        MeshClusterCache.Save(source, string.Empty, options, _directory, built, default, skinned: true);

        MeshClusterBuildResult? loaded = MeshClusterCache.TryLoad(source, string.Empty, options, _directory,
            default, skinned: true);

        Assert.NotNull(loaded);
        Assert.True(loaded!.Clusters.IsSkinned);
        Assert.Equal(built.Clusters.Skin!.JointIndices.ToArray(), loaded.Clusters.Skin!.JointIndices.ToArray());
        Assert.Equal(built.Clusters.Skin.Weights.ToArray(), loaded.Clusters.Skin.Weights.ToArray());
    }

    [Fact]
    public void ChangedOptionsMissTheCache()
    {
        string source = CreateSource();
        MeshClusterOptions options = new(TrianglesPerCluster: 64);
        MeshClusterCache.Save(source, "0", options, _directory, BuildSample());

        Assert.Null(MeshClusterCache.TryLoad(source, "0", options with { TrianglesPerCluster = 32 }, _directory));
        Assert.Null(MeshClusterCache.TryLoad(source, "1", options, _directory));
        Assert.NotNull(MeshClusterCache.TryLoad(source, "0", options, _directory));
    }

    [Fact]
    public void ChangedSourceMissesTheCache()
    {
        string source = CreateSource();
        MeshClusterOptions options = new(TrianglesPerCluster: 64);
        MeshClusterCache.Save(source, "0", options, _directory, BuildSample());

        Thread.Sleep(20);
        File.WriteAllText(source, "v 1 1 1\n");

        Assert.Null(MeshClusterCache.TryLoad(source, "0", options, _directory));
    }

    [Fact]
    public void CorruptedFileIsRejected()
    {
        string source = CreateSource();
        MeshClusterOptions options = new(TrianglesPerCluster: 64);
        MeshClusterCache.Save(source, "0", options, _directory, BuildSample());
        string[] cached = Directory.GetFiles(_directory, "*.clusters");
        Assert.Single(cached);
        byte[] bytes = File.ReadAllBytes(cached[0]);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(cached[0], bytes);

        Assert.Null(MeshClusterCache.TryLoad(source, "0", options, _directory));
    }

    [Fact]
    public void MissingSourceIsRejected()
    {
        Assert.Null(MeshClusterCache.TryLoad(Path.Combine(_directory, "missing.obj"), "0",
            new MeshClusterOptions(), _directory));
    }
}
