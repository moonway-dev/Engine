using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using Engine.Assets;
using Engine.Backends.Null;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class TexturePreparationTests
{
    [Fact]
    public void HeightAndTwoChannelNormalUseDistinctCompressionProfiles()
    {
        WithImage((root, path) =>
        {
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root) { TextureTwoChannelNormals = true };
            Assert.Equal(TextureFormat.BC4Unorm, assets.LoadTexture(path, TextureSemantic.Height).Format);
            Assert.Equal(TextureFormat.BC5Unorm, assets.LoadTexture(path, TextureSemantic.Normal).Format);
            Assert.Equal(TextureFormat.BC7Unorm, assets.LoadTexture(path, TextureSemantic.Roughness).Format);
        });
    }

    [Fact]
    public async Task ChangingNormalProfileReplacesLoadedTextureAndUpdatesRevision()
    {
        string root = Directory.CreateTempSubdirectory("texture-profile-").FullName;
        try
        {
            string path = Path.Combine(root, "normal.bmp");
            WriteImage(path, 8);
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root);
            ITexture original = assets.LoadTexture(path, TextureSemantic.Normal);
            Assert.Equal(TextureFormat.BC7Unorm, original.Format);
            long revision = assets.GetTextureRevision(new Engine.Scene.AssetReference(path));
            assets.TextureTwoChannelNormals = true;
            for (int i = 0; i < 1000 && assets.PendingTextureRequests > 0; i++)
            {
                await Task.Delay(2);
                assets.PumpTextureStreaming();
            }
            Assert.Equal(0, assets.PendingTextureRequests);
            ITexture replacement = assets.GetStreamedTexture(new Engine.Scene.AssetReference(path), TextureSemantic.Normal)!;
            Assert.Equal(TextureFormat.BC5Unorm, replacement.Format);
            Assert.NotSame(original, replacement);
            Assert.True(assets.GetTextureRevision(new Engine.Scene.AssetReference(path)) > revision);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ResidencyBudgetPreventsAllocationsUntilCapacityIsAvailable()
    {
        WithImage((root, path) =>
        {
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root) { TextureMemoryBudgetBytes = 111 };
            Assert.ThrowsAny<InvalidOperationException>(() => assets.LoadTexture(path));
            Assert.Equal(0, assets.TextureMemoryBytes);
            assets.TextureMemoryBudgetBytes = 112;
            Assert.NotNull(assets.LoadTexture(path));
            Assert.Equal(112, assets.TextureMemoryBytes);
            Assert.ThrowsAny<InvalidOperationException>(() => assets.LoadTexture(path, TextureSemantic.Normal));
            Assert.Equal(112, assets.TextureMemoryBytes);
        });
    }

    [Fact]
    public void PreparedCachePreservesSourcesAndSeparatesColorAndData()
    {
        WithImage((root, path) =>
        {
            byte[] original = File.ReadAllBytes(path);
            using NullDevice device = new();
            using (AssetDatabase assets = new(device, root))
            {
                Assert.Equal(TextureFormat.BC7Srgb, assets.LoadTexture(path, TextureSemantic.Albedo).Format);
                Assert.Equal(TextureFormat.BC7Unorm, assets.LoadTexture(path, TextureSemantic.Normal).Format);
                Assert.Equal(2, assets.TextureCacheMisses);
            }
            using (AssetDatabase assets = new(device, root))
            {
                Assert.Equal(4u, assets.LoadTexture(path).MipLevels);
                Assert.Equal(1, assets.TextureCacheHits);
            }
            Assert.Equal(original, File.ReadAllBytes(path));
            string cache = Directory.GetFiles(Path.Combine(root, "Cache", "Textures"), "*-0-1-v1.texture").Single();
            using BinaryReader reader = new(File.OpenRead(cache));
            reader.BaseStream.Position = 20;
            int length = reader.ReadInt32();
            reader.ReadBytes(32);
            ColorRgba32[] decoded = new BcDecoder().DecodeRaw(reader.ReadBytes(length), 8, 8, CompressionFormat.Bc7);
            Assert.All(decoded, pixel =>
            {
                Assert.InRange(pixel.r, (byte)38, (byte)42);
                Assert.InRange(pixel.g, (byte)78, (byte)82);
                Assert.InRange(pixel.b, (byte)118, (byte)122);
            });
        });
    }

    [Fact]
    public void CorruptCacheIsRebuiltAndLosslessOptionKeepsRgba()
    {
        WithImage((root, path) =>
        {
            using NullDevice device = new();
            using (AssetDatabase assets = new(device, root)) assets.LoadTexture(path);
            string cache = Directory.GetFiles(Path.Combine(root, "Cache", "Textures"), "*.texture").Single();
            byte[] bytes = File.ReadAllBytes(cache);
            bytes[^1] ^= 0x80;
            File.WriteAllBytes(cache, bytes);
            using (AssetDatabase assets = new(device, root))
            {
                assets.LoadTexture(path);
                Assert.Equal(1, assets.TextureCacheMisses);
                Assert.Equal(0, assets.TextureCacheHits);
            }
            using (AssetDatabase assets = new(device, root) { TextureCompressionEnabled = false })
                Assert.Equal(TextureFormat.R8G8B8A8Srgb, assets.LoadTexture(path).Format);
        });
    }

    [Fact]
    public async Task CameraDemandUsesHysteresisAndResolverKeepsSelectedMip()
    {
        string root = Directory.CreateTempSubdirectory("texture-demand-").FullName;
        try
        {
            string path = Path.Combine(root, "color.bmp");
            WriteImage(path, 64);
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root) { TextureCompressionEnabled = false };
            Engine.Scene.AssetReference reference = new(path);
            ITexture? texture = null;
            for (int i = 0; i < 1000; i++)
            {
                texture = assets.RequestTexture(reference, TextureSemantic.Albedo);
                if (texture?.Width == 64 && assets.PendingTextureRequests == 0) break;
                await Task.Delay(2);
            }
            Assert.Equal(64u, texture!.Width);
            for (int i = 0; i < 119; i++)
            {
                assets.RequestTextureResidency(texture, 1);
                assets.AdvanceTextureStreaming();
            }
            Assert.Equal(0, assets.PendingTextureRequests);
            assets.RequestTextureResidency(texture, 1);
            assets.AdvanceTextureStreaming();
            Assert.Equal(1, assets.PendingTextureRequests);
            for (int i = 0; i < 1000; i++)
            {
                texture = assets.GetStreamedTexture(reference, TextureSemantic.Albedo);
                if (assets.PendingTextureRequests == 0) break;
                await Task.Delay(2);
            }
            Assert.Equal(64u, texture!.Width);
            Assert.Equal(1u, TextureSampling.View(texture)!.BaseMipLevel);
            Assert.Same(texture, assets.GetStreamedTexture(reference, TextureSemantic.Albedo));
            Assert.Equal(0, assets.PendingTextureRequests);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CompletedUploadDoesNotReadTheSourceOnTheRenderThread()
    {
        string root = Directory.CreateTempSubdirectory("texture-upload-source-").FullName;
        try
        {
            string path = Path.Combine(root, "color.bmp");
            WriteImage(path, 64);
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root) { TextureCompressionEnabled = false };
            Assert.Null(assets.RequestTexture(path, TextureSemantic.Albedo));
            var requests = Assert.IsAssignableFrom<System.Collections.IDictionary>(typeof(AssetDatabase)
                .GetField("_textureRequests", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(assets));
            object request = Assert.Single(requests.Values.Cast<object>());
            Task preparation = Assert.IsAssignableFrom<Task>(request.GetType().GetProperty("Source")!.GetValue(request));
            await preparation.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(2);
            using FileStream locked = new(path, FileMode.Open, FileAccess.Read, FileShare.None);
            assets.PumpTextureStreaming();
            Assert.True(assets.IsTextureReady(new Engine.Scene.AssetReference(path), TextureSemantic.Albedo));
            Assert.Equal(0, assets.PendingTextureRequests);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RequestsPrepareInBackgroundAndExtendInitializedMipViews()
    {
        string root = Directory.CreateTempSubdirectory("texture-streaming-").FullName;
        try
        {
            string path = Path.Combine(root, "color.bmp");
            WriteImage(path, 64);
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root) { TextureCompressionEnabled = false };
            Assert.Null(assets.RequestTexture(path, TextureSemantic.Albedo, 2));
            ITexture? texture = null;
            for (int i = 0; i < 1000; i++)
            {
                texture = assets.RequestTexture(path, TextureSemantic.Albedo, 2);
                if (texture is not null && assets.PendingTextureRequests == 0) break;
                await Task.Delay(2);
            }
            Assert.NotNull(texture);
            Assert.Equal(64u, texture.Width);
            Assert.Equal(7u, texture.MipLevels);
            Assert.Equal(2u, TextureSampling.View(texture)!.BaseMipLevel);
            ITexture original = texture;
            long revision = assets.GetTextureRevision(path);
            for (int i = 0; i < 1000; i++)
            {
                texture = assets.RequestTexture(path, TextureSemantic.Albedo, 0);
                if (texture?.Width == 64 && assets.PendingTextureRequests == 0) break;
                await Task.Delay(2);
            }
            Assert.Equal(64u, texture!.Width);
            Assert.Equal(7u, texture.MipLevels);
            Assert.Same(original, texture);
            Assert.Equal(0u, TextureSampling.View(texture)!.BaseMipLevel);
            Assert.True(assets.GetTextureRevision(path) > revision);
            Assert.True(assets.TextureCacheHits > 0);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AssignedTexturesBecomeReadyWhileCompressionIsBlocked()
    {
        string root = Directory.CreateTempSubdirectory("texture-source-readiness-").FullName;
        try
        {
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root);
            SemaphoreSlim compression = (SemaphoreSlim)typeof(AssetDatabase).GetField("_textureCompressionGate",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(assets)!;
            Engine.Scene.AssetReference[] references = Enumerable.Range(0, 3).Select(index =>
            {
                string path = Path.Combine(root, $"layer-{index}.bmp");
                WriteImage(path, 8);
                return new Engine.Scene.AssetReference(path);
            }).ToArray();
            ITexture[] originals = new ITexture[references.Length];
            await compression.WaitAsync();
            try
            {
                foreach (var reference in references)
                    assets.RequestTexture(reference, TextureSemantic.Albedo);
                for (int i = 0; i < 1000 && references.Any(reference => !assets.IsTextureReady(reference, TextureSemantic.Albedo)); i++)
                {
                    assets.PumpTextureStreaming();
                    await Task.Delay(2);
                }
                Assert.Equal(3, assets.PendingTextureRequests);
                for (int i = 0; i < references.Length; i++)
                {
                    Assert.True(assets.IsTextureReady(references[i], TextureSemantic.Albedo));
                    originals[i] = Assert.IsAssignableFrom<ITexture>(assets.GetStreamedTexture(references[i], TextureSemantic.Albedo));
                    Assert.Equal(TextureFormat.R8G8B8A8Srgb, originals[i].Format);
                    Assert.Equal(8u, originals[i].Width);
                }
            }
            finally { compression.Release(); }
            for (int i = 0; i < 1000 && assets.PendingTextureRequests > 0; i++)
            {
                assets.PumpTextureStreaming();
                await Task.Delay(2);
            }
            Assert.Equal(0, assets.PendingTextureRequests);
            for (int i = 0; i < references.Length; i++)
            {
                ITexture texture = Assert.IsAssignableFrom<ITexture>(assets.GetStreamedTexture(references[i], TextureSemantic.Albedo));
                Assert.Equal(TextureFormat.BC7Srgb, texture.Format);
                Assert.NotSame(originals[i], texture);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DisposingAssetsCancelsBackgroundCompression()
    {
        string root = Directory.CreateTempSubdirectory("texture-cancellation-").FullName;
        try
        {
            string path = Path.Combine(root, "large.bmp");
            WriteImage(path, 1024);
            using NullDevice device = new();
            using AssetDatabase assets = new(device, root);
            assets.RequestTexture(path, TextureSemantic.Albedo);
            for (int i = 0; i < 1000 && assets.TextureCacheMisses == 0; i++)
                await Task.Delay(2);
            Assert.Equal(1, assets.TextureCacheMisses);
            await Task.Delay(50);
            await Task.Run(assets.Dispose).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, assets.PendingTextureRequests);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void WithImage(Action<string, string> action)
    {
        string root = Directory.CreateTempSubdirectory("prepared-texture-").FullName;
        try
        {
            string path = Path.Combine(root, "color.bmp");
            WriteImage(path, 8);
            action(root, path);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void WriteImage(string path, int size)
    {
        using BinaryWriter writer = new(File.Create(path));
        writer.Write((ushort)0x4D42); writer.Write(54 + size * size * 4); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(size); writer.Write(size); writer.Write((ushort)1); writer.Write((ushort)32);
        writer.Write(0); writer.Write(size * size * 4); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        for (int i = 0; i < size * size; i++)
        {
            writer.Write((byte)120); writer.Write((byte)80); writer.Write((byte)40); writer.Write((byte)255);
        }
    }
}
