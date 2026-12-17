using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class TerrainSurfaceBakerTests
{
    private const int TextureSize = 128;
    [Fact]
    public void ConstantAndCheckerFastPathsMatchFullSurfaceBaking()
    {
        Terrain terrain = CreateTerrain(5, 5, 25f, 17f, 2);
        TerrainLayerSource[] layers = DefaultLayers();
        Compare(layers);
        layers[0] = Source(new MaterialProperties
        {
            AlbedoColor = new(0.2f, 0.4f, 0.7f), Metallic = 0.3f, Roughness = 0.6f,
            EmissionColor = new(0.1f, 0.2f, 0.3f), EmissiveIntensity = 0.4f,
        }, null);
        layers[1] = Source(new MaterialProperties(), Image(255, 0, 0));
        Compare(layers);

        void Compare(TerrainLayerSource[] sources)
        {
            TerrainSurfaceSnapshot snapshot = TerrainSurfaceBaker.Capture(terrain, terrain.Data!, 1, 1, 2);
            var full = typeof(TerrainSurfaceBaker).GetMethod("Bake", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            byte[][] expected = (byte[][])full.Invoke(null, [snapshot, sources, TextureSize])!;
            byte[][] actual = TerrainSurfaceBaker.Bake(snapshot, sources);
            for (int slot = 0; slot < TerrainSurfaceBaker.Slots; slot++)
                Assert.Equal(expected[slot], actual[slot]);
        }
    }

    [Fact]
    public void MissingMaterialsBakeDefaultCheckerPattern()
    {
        Terrain terrain = CreateTerrain(5, 5, 16, 16, 4);
        byte[][] baked = Bake(terrain, DefaultLayers());

        AssertPixel(baked[0], 0, 0, 0.97f, 0.97f, 0.97f);
        AssertPixel(baked[0], TextureSize / 2, 0, 0.78f, 0.78f, 0.78f);
        AssertPixel(baked[0], TextureSize / 2, TextureSize / 2, 0.97f, 0.97f, 0.97f);
        AssertPixel(baked[2], 0, 0, 0.8f, 0.8f, 0.8f);
        AssertPixel(baked[3], 0, 0, 0.5f, 0.5f, 1f);
    }

    [Fact]
    public void PaintedWeightsBlendTwoDistinctTexturedMaterials()
    {
        Terrain terrain = CreateTerrain(3, 3, 2, 2, 2);
        terrain.Data!.SetLayerWeights(1, 1, (0f, 0.5f, 0.5f, 0f));
        TerrainLayerSource[] layers = DefaultLayers();
        layers[1] = Source(new MaterialProperties { AlbedoColor = Vector3.One }, Image(255, 0, 0));
        layers[2] = Source(new MaterialProperties { AlbedoColor = Vector3.One }, Image(0, 0, 255));

        byte[][] baked = Bake(terrain, layers);
        AssertPixel(baked[0], TextureSize / 2, TextureSize / 2, 0.5f, 0f, 0.5f);
    }

    [Fact]
    public void ChunkSeamUsesContinuousTextureCoordinates()
    {
        Terrain terrain = CreateTerrain(8, 3, 7, 2, 2);
        TerrainLayerSource[] layers = DefaultLayers();
        layers[0] = Source(new MaterialProperties { AlbedoColor = Vector3.One, UvScale = new Vector2(3f, 1f), UvOffset = new Vector2(0.17f, 0f) },
            new TerrainImage([
                255, 0, 0, 255, 0, 255, 0, 255,
                0, 0, 255, 255, 255, 255, 0, 255,
            ], 2, 2));

        byte[][] left = TerrainSurfaceBaker.Bake(terrain, terrain.Data!, 0, 0, 2, layers);
        byte[][] right = TerrainSurfaceBaker.Bake(terrain, terrain.Data!, 1, 0, 2, layers);

        Assert.Equal(Pixel(left[0], TextureSize - 1, TextureSize / 2),
            Pixel(right[0], 0, TextureSize / 2));
    }

    [Fact]
    public void SnapshotKeepsOriginalWeightsAndCoordinatesWhileTerrainChanges()
    {
        Terrain terrain = CreateTerrain(9, 5, 8, 4, 4);
        TerrainLayerSource[] layers = DefaultLayers();
        layers[0] = Source(new MaterialProperties { AlbedoColor = new(1f, 0f, 0f) }, null);
        layers[1] = Source(new MaterialProperties { AlbedoColor = new(0f, 0f, 1f) }, null);
        TerrainSurfaceSnapshot snapshot = TerrainSurfaceBaker.Capture(terrain, terrain.Data!, 1, 0, 4);
        terrain.Data!.SetPaint(8, 4, 1f);
        terrain.SizeX = 100f;
        byte[][] baked = TerrainSurfaceBaker.Bake(snapshot, layers);
        AssertPixel(baked[0], TextureSize - 1, TextureSize - 1, 1f, 0f, 0f);
        Assert.Equal(4, snapshot.StartX);
        Assert.Equal(8f, snapshot.SizeX);
    }

    [Fact]
    public void BakerCombinesMetallicRoughnessAndNormalMaps()
    {
        Terrain terrain = CreateTerrain(2, 2, 1, 1, 1);
        TerrainLayerSource[] layers = DefaultLayers();
        layers[0] = Source(new MaterialProperties
        {
            AlbedoColor = Vector3.One,
            Metallic = 0.8f,
            MetallicChannel = TextureChannel.B,
            Roughness = 0.6f,
            RoughnessChannel = TextureChannel.G,
        }, Image(0, 0, 128), metallic: Image(255, 64, 128), roughness: Image(255, 64, 255), normal: Image(255, 128, 128));

        byte[][] baked = Bake(terrain, layers);
        AssertPixel(baked[1], 64, 64, 0.4f, 0.4f, 0.4f);
        AssertPixel(baked[2], 64, 64, 0.15f, 0.15f, 0.15f);
        AssertPixel(baked[3], 64, 64, 1f, 0.5f, 0.5f);
    }

    [Fact]
    public void MaterialUvScaleSamplesGradientAtFractionalWorldPosition()
    {
        Terrain terrain = CreateTerrain(2, 2, 3f, 1f, 1);
        TerrainLayerSource[] layers = DefaultLayers();
        layers[0] = Source(new MaterialProperties
        {
            AlbedoColor = Vector3.One,
            UvScale = new Vector2(0.3f, 1f),
        }, new TerrainImage([
            0, 0, 0, 255,
            85, 85, 85, 255,
            170, 170, 170, 255,
            255, 255, 255, 255,
        ], 4, 1));

        byte[][] baked = Bake(terrain, layers);

        AssertPixel(baked[0], TextureSize / 2, TextureSize / 2, 110.5f / 255f, 110.5f / 255f, 110.5f / 255f);
    }

    private static Terrain CreateTerrain(int width, int depth, float sizeX, float sizeZ, int resolution)
    {
        var scene = new Scene.Scene("Terrain surface baker tests");
        Terrain terrain = scene.CreateObject("Terrain").AddComponent<Terrain>();
        terrain.Data = new TerrainData(width, depth);
        terrain.Width = width;
        terrain.Depth = depth;
        terrain.SizeX = sizeX;
        terrain.SizeZ = sizeZ;
        terrain.ChunkResolution = resolution;
        terrain.TextureResolution = TextureSize;
        return terrain;
    }

    private static TerrainLayerSource[] DefaultLayers() => Enumerable.Range(0, TerrainData.LayerCount)
        .Select(_ => new TerrainLayerSource(null, null, null, null, null, null, null)).ToArray();

    private static byte[][] Bake(Terrain terrain, TerrainLayerSource[] layers) =>
        TerrainSurfaceBaker.Bake(terrain, terrain.Data!, 0, 0, terrain.ChunkResolution, layers);

    private static TerrainLayerSource Source(MaterialProperties properties, TerrainImage? albedo, TerrainImage? metallic = null,
        TerrainImage? roughness = null, TerrainImage? normal = null) =>
        new(properties, albedo, metallic, roughness, normal, null, null);

    private static TerrainImage Image(byte r, byte g, byte b) => new([r, g, b, 255], 1, 1);

    private static byte[] Pixel(byte[] image, int x, int y)
    {
        int index = (y * TextureSize + x) * 4;
        return image[index..(index + 4)];
    }

    private static void AssertPixel(byte[] image, int x, int y, float r, float g, float b)
    {
        byte[] actual = Pixel(image, x, y);
        Assert.InRange(Math.Abs(actual[0] / 255f - r), 0f, 0.02f);
        Assert.InRange(Math.Abs(actual[1] / 255f - g), 0f, 0.02f);
        Assert.InRange(Math.Abs(actual[2] / 255f - b), 0f, 0.02f);
    }
}
