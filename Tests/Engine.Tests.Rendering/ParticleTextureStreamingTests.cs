using System.Reflection;
using Engine.Assets;
using Engine.Backends.Null;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class ParticleTextureStreamingTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly MethodInfo Resolve = typeof(RendererModule).GetMethod("ResolveAlbedo", Flags)!;
    private static readonly FieldInfo Textures = typeof(RendererModule).GetField("_particleFrameTextures", Flags)!;

    private static RendererModule CreateRenderer()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Samples", "Editor", "Shaders")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return new RendererModule(new RhiModule(new NullRHIFactory()), Path.Combine(directory.FullName, "Samples", "Editor", "Shaders"));
    }

    [Fact]
    public void AssignedTextureIsNotReplacedWithWhiteWhileLoading()
    {
        RendererModule renderer = CreateRenderer();
        using NullDevice device = new();
        using MaterialDefaultTextures defaults = MaterialDefaultTextures.Create(device);
        typeof(RendererModule).GetField("_defaultMaterialTextures", Flags)!.SetValue(renderer, defaults);
        renderer.TextureResolver = (_, _) => null;
        ResolvedMaterial material = new(new MaterialProperties { AlbedoTexture = new AssetReference("smoke.png") }, 1);
        Assert.Null(Resolve.Invoke(renderer, [material]));
        Assert.Same(defaults.WhiteSrgb, Resolve.Invoke(renderer, [new ResolvedMaterial(new MaterialProperties(), 1)]));
    }

    [Fact]
    public async Task ActiveCamaroSmokeKeepsAlphaTextureResidentAcrossFrames()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "Projects", "SimpleVehicle", "Materials", "Smoke.mat")))
            repository = repository.Parent;
        Assert.NotNull(repository);
        string source = Path.Combine(repository.FullName, "Projects", "SimpleVehicle", "Textures", "Effects", "smoke_soft.png");
        ImageData image = ImageLoader.Load(source);
        Assert.Contains(Enumerable.Range(0, image.Width * image.Height), i => image.Pixels[i * 4 + 3] == 0);
        Assert.Contains(Enumerable.Range(0, image.Width * image.Height), i => image.Pixels[i * 4 + 3] > 0);
        string root = Directory.CreateTempSubdirectory("particle-smoke-streaming-").FullName;
        try
        {
            File.Copy(source, Path.Combine(root, "smoke.png"));
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root) { TextureCompressionEnabled = false };
            RendererModule renderer = CreateRenderer();
            renderer.TextureResolver = (reference, _) => assets.GetStreamedTexture(reference, TextureSemantic.Albedo);
            renderer.TextureResidencyRequested = assets.RequestTextureResidency;
            ResolvedMaterial material = new(new MaterialProperties { AlbedoTexture = new AssetReference("smoke.png") }, 1);
            ITexture? texture = null;
            for (int i = 0; i < 1000 && texture is null; i++)
            {
                ((Dictionary<AssetReference, ITexture?>)Textures.GetValue(renderer)!).Clear();
                texture = (ITexture?)Resolve.Invoke(renderer, [material]);
                await Task.Delay(2);
            }
            Assert.NotNull(texture);
            for (int frame = 0; frame < 600; frame++)
            {
                assets.AdvanceTextureStreaming();
                ((Dictionary<AssetReference, ITexture?>)Textures.GetValue(renderer)!).Clear();
                ITexture current = Assert.IsAssignableFrom<ITexture>(Resolve.Invoke(renderer, [material]));
                Assert.Same(texture, current);
                Assert.Equal((uint)image.Width, current.Width);
                Assert.Equal((uint)image.Height, current.Height);
            }
            Assert.Equal(0, assets.PendingTextureRequests);
        }
        finally { Directory.Delete(root, true); }
    }
}
