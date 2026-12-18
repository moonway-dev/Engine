using System.Globalization;
using System.Text.Json;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using StbImageSharp;
using Xunit;
using Xunit.Abstractions;

namespace Engine.Tests.Scripting;

public sealed class DeLoreanMaterialTests(ITestOutputHelper output)
{
    [Fact]
    public void SurfaceAtlasesPreserveGeometryAndSampleTheCorrectSourceUvs()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle"))) directory = directory.Parent;
        string project = Path.Combine(directory!.FullName, "Projects", "SimpleVehicle");
        string textures = Path.Combine(project, "Textures", "DeLorean");
        AssetCatalog catalog = new(project);
        ModelData original = ModelImporter.LoadModel(Path.Combine(project, "Models", "DeLorean.fbx"));
        ModelData derived = ModelImporter.LoadModel(Path.Combine(project, "Models", "DeLoreanSurfaces.glb"));
        foreach (var job in new[]
        {
            (Primary: 4, Secondary: 31, Name: "GrilleDetails", Albedo: "BTTF_TimeMachine1_1985_Grille1ADetails_DiffuseAOSO.png", Packed: "BTTF_TimeMachine1_1985_SwatchA_MaterialOpacity.png", Emission: ""),
            (Primary: 15, Secondary: 32, Name: "Interior", Albedo: "InteriorA_DiffuseAOSO.png", Packed: "BTTF_TimeMachine1_1985_InteriorA_MaterialOpacity.png", Emission: "BTTF_TimeMachine1_1985_InteriorA_Emissive.png"),
            (Primary: 16, Secondary: 33, Name: "Lights", Albedo: "BTTF_TimeMachine1_1985_LightA_Diffuse.png", Packed: "BTTF_TimeMachine1_1985_LightA_Material.png", Emission: "BTTF_TimeMachine1_1985_LightA_Emissive.png"),
        })
        {
            var primary = original.ExtractPart(original.Parts[job.Primary].Id);
            var secondary = original.ExtractPart(original.Parts[job.Secondary].Id);
            var target = derived.ExtractPart(derived.Parts.Single(part => part.Name == job.Name).Id);
            Assert.Equal(primary.Indices.Length, target.Indices.Length);
            Dictionary<string, int> triangles = Enumerable.Range(0, primary.Indices.Length / 3).ToDictionary(triangle => Key(primary, triangle));
            string materialPath = Path.Combine(project, "Materials", "DeLorean", $"DeLorean_{job.Primary:00}.mat");
            MaterialAsset material = JsonSerializer.Deserialize<MaterialAsset>(File.ReadAllText(materialPath), MaterialSchema.JsonOptions)!;
            Assert.False(material.Overrides[nameof(MaterialProperties.LegacyEmission)].GetBoolean());
            Dictionary<string, ImageResult> atlases = material.Overrides.Where(pair => pair.Key.EndsWith("Texture", StringComparison.Ordinal))
                .ToDictionary(pair => pair.Key, pair => Load(catalog.ResolvePath(new AssetReference(pair.Value.GetString()!))!));
            ImageResult albedo = Load(Path.Combine(textures, job.Albedo));
            ImageResult packed = Load(Path.Combine(textures, job.Packed));
            ImageResult? swatch = job.Primary == 4 ? Load(Path.Combine(textures, "BTTF_TimeMachine1_1985_SwatchA_Diffuse.png")) : null;
            ImageResult? emission = job.Emission.Length > 0 ? Load(Path.Combine(textures, job.Emission)) : null;
            string normalStem = job.Primary == 4 ? "BTTF_TimeMachine1_1985_Grille1ADetails" : "BTTF_TimeMachine1_1985_InteriorA";
            ImageResult? normal = atlases.ContainsKey(nameof(MaterialProperties.NormalTexture)) ? Load(Path.Combine(textures, normalStem + "_Normal.png")) : null;
            Dictionary<string, double> errors = [];
            int tested = 0;
            for (int triangle = 0; triangle < target.Indices.Length / 3; triangle++)
            {
                Assert.True(triangles.TryGetValue(Key(target, triangle), out int sourceTriangle));
                Vector2[] uv = Enumerable.Range(0, 3).Select(j => target.Vertices[target.Indices[triangle * 3 + j]].UV).ToArray();
                Assert.All(uv, value =>
                {
                    Assert.InRange(value.X, 0f, 1f);
                    Assert.InRange(value.Y, 0f, 1f);
                });
                float pixelArea = MathF.Abs((uv[1].X - uv[0].X) * (uv[2].Y - uv[0].Y) - (uv[1].Y - uv[0].Y) * (uv[2].X - uv[0].X)) * 2048f * 2048f * 0.5f;
                if (pixelArea < 32f || triangle % 3 != 0) continue;
                Vector2 targetUv = (uv[0] + uv[1] + uv[2]) / 3f;
                Vector2 primaryUv = CenterUv(primary, sourceTriangle);
                Vector2 secondaryUv = CenterUv(secondary, sourceTriangle);
                float[] expectedAlbedo = Sample(albedo, primaryUv);
                if (swatch is not null)
                {
                    float[] color = Sample(swatch, secondaryUv);
                    for (int channel = 0; channel < 3; channel++) expectedAlbedo[channel] *= color[channel] / 255f;
                }
                Accumulate(nameof(MaterialProperties.AlbedoTexture), expectedAlbedo);
                float[] expectedPacked = Sample(packed, swatch is not null ? secondaryUv : primaryUv);
                Accumulate(nameof(MaterialProperties.MetallicTexture), [expectedPacked[0], expectedPacked[0], expectedPacked[0], 255f]);
                float roughness = 255f - expectedPacked[1];
                Accumulate(nameof(MaterialProperties.RoughnessTexture), [roughness, roughness, roughness, 255f]);
                if (emission is not null) Accumulate(nameof(MaterialProperties.EmissionTexture), Sample(emission, secondaryUv));
                if (normal is not null)
                {
                    Vector3 expectedNormal = WorldNormal(primary, sourceTriangle, Sample(normal, primaryUv));
                    Vector3 actualNormal = WorldNormal(target, triangle, Sample(atlases[nameof(MaterialProperties.NormalTexture)], targetUv));
                    errors[nameof(MaterialProperties.NormalTexture)] = errors.GetValueOrDefault(nameof(MaterialProperties.NormalTexture))
                        + (1d - Math.Clamp(Vector3.Dot(expectedNormal, actualNormal), -1f, 1f)) * 255d;
                }
                tested++;

                void Accumulate(string slot, float[] expected)
                {
                    float[] actual = Sample(atlases[slot], targetUv);
                    errors[slot] = errors.GetValueOrDefault(slot) + Enumerable.Range(0, 3).Average(channel => Math.Abs(actual[channel] - expected[channel]));
                }
            }
            Assert.True(tested > 100, $"Insufficient UV samples for {job.Name}: {tested}");
            foreach (var error in errors)
            {
                double mean = error.Value / tested;
                output.WriteLine($"{job.Name} {error.Key}: {tested} triangle samples, mean error={mean:F3}/255");
                Assert.InRange(mean, 0d, 4d);
            }
        }
    }

    [Fact]
    public void RoughnessMapsInvertThePackedGreenChannelInLinearSpace()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle"))) directory = directory.Parent;
        string textures = Path.Combine(directory!.FullName, "Projects", "SimpleVehicle", "Textures", "DeLorean");
        int checkedMaps = 0;
        foreach (string path in Directory.EnumerateFiles(textures, "*_Roughness.png"))
        {
            string sourcePath = path.Replace("_Roughness.png", ".png", StringComparison.Ordinal);
            if (!File.Exists(sourcePath)) continue;
            ImageResult source = Load(sourcePath);
            ImageResult roughness = Load(path);
            Assert.Equal(source.Width, roughness.Width);
            Assert.Equal(source.Height, roughness.Height);
            for (int pixel = 0; pixel < source.Width * source.Height; pixel += 17)
            {
                byte expected = (byte)(255 - source.Data[pixel * 4 + 1]);
                Assert.Equal(expected, roughness.Data[pixel * 4]);
                Assert.Equal(expected, roughness.Data[pixel * 4 + 1]);
                Assert.Equal(expected, roughness.Data[pixel * 4 + 2]);
            }
            checkedMaps++;
        }
        Assert.InRange(checkedMaps, 20, 30);
        output.WriteLine($"Validated {checkedMaps} packed-green roughness conversions.");
    }

    private static Vector3 WorldNormal((Vertex[] Vertices, uint[] Indices) model, int triangle, float[] encoded)
    {
        Vertex[] vertices = Enumerable.Range(0, 3).Select(j => model.Vertices[model.Indices[triangle * 3 + j]]).ToArray();
        Vector3 normal = (vertices[0].Normal + vertices[1].Normal + vertices[2].Normal).Normalized;
        Vector3 tangent = new(vertices.Sum(vertex => vertex.Tangent.X), vertices.Sum(vertex => vertex.Tangent.Y), vertices.Sum(vertex => vertex.Tangent.Z));
        tangent = (tangent - normal * Vector3.Dot(normal, tangent)).Normalized;
        Vector3 bitangent = Vector3.Cross(normal, tangent) * MathF.Sign(vertices.Sum(vertex => vertex.Tangent.W));
        return (tangent * (encoded[0] / 127.5f - 1f) + bitangent * (encoded[1] / 127.5f - 1f) + normal * (encoded[2] / 127.5f - 1f)).Normalized;
    }

    private static ImageResult Load(string path) => ImageResult.FromMemory(File.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha);

    private static Vector2 CenterUv((Vertex[] Vertices, uint[] Indices) model, int triangle) =>
        (model.Vertices[model.Indices[triangle * 3]].UV + model.Vertices[model.Indices[triangle * 3 + 1]].UV + model.Vertices[model.Indices[triangle * 3 + 2]].UV) / 3f;

    private static string Key((Vertex[] Vertices, uint[] Indices) model, int triangle) => string.Join("|", Enumerable.Range(0, 3).Select(j =>
    {
        var vertex = model.Vertices[model.Indices[triangle * 3 + j]];
        return string.Join(",", new[] { vertex.Position.X, vertex.Position.Y, vertex.Position.Z, vertex.Normal.X, vertex.Normal.Y, vertex.Normal.Z }
            .Select(value => MathF.Round(value * 100000f).ToString(CultureInfo.InvariantCulture)));
    }).Order(StringComparer.Ordinal));

    private static float[] Sample(ImageResult image, Vector2 uv)
    {
        float x = (uv.X - MathF.Floor(uv.X)) * image.Width - 0.5f;
        float y = (uv.Y - MathF.Floor(uv.Y)) * image.Height - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        float[] sample = new float[4];
        for (int channel = 0; channel < 4; channel++)
        {
            float Read(int px, int py) => image.Data[(((py % image.Height + image.Height) % image.Height) * image.Width + (px % image.Width + image.Width) % image.Width) * 4 + channel];
            sample[channel] = (Read(x0, y0) * (1f - fx) + Read(x0 + 1, y0) * fx) * (1f - fy)
                + (Read(x0, y0 + 1) * (1f - fx) + Read(x0 + 1, y0 + 1) * fx) * fy;
        }
        return sample;
    }
}
