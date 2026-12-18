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

    [Fact]
    public async Task AdaptiveBudgetReducesColdAllocationsAndRecoversWithoutLosingTheOldTextureOnFailure()
    {
        const ulong MiB = 1024 * 1024;
        string root = Directory.CreateTempSubdirectory("texture-adaptive-").FullName;
        try
        {
            string path = Path.Combine(root, "color.bmp");
            WriteImage(path, 64);
            using BudgetTestDevice device = new();
            device.Budgets = [new(1, GpuMemoryHeapKind.Local, 8192 * MiB, 4200 * MiB)];
            Queue<(ITexture Texture, Action Complete)> retired = new();
            using AssetDatabase assets = new(device, root) { TextureCompressionEnabled = false };
            assets.TextureRetirementWithCompletion = (texture, complete) => retired.Enqueue((texture, complete));
            long tick = Environment.TickCount64 + 30_000;
            assets.UpdateTextureMemoryBudget(tick);
            Assert.Equal(long.MaxValue, assets.TextureMemoryBudgetBytes);
            using ITexture otherTexture = device.CreateTexture(new TextureDescription
            {
                Extent = new Engine.Mathematics.Size2D(32768, 32768),
                Format = TextureFormat.R8G8B8A8UNorm,
                Usage = TextureUsage.Sampled,
            });
            var reference = new Engine.Scene.AssetReference(path);
            assets.RequestTexture(reference, TextureSemantic.Albedo);
            await PumpUntil(assets, () => assets.PendingTextureRequests == 0);
            ITexture original = Assert.IsAssignableFrom<ITexture>(assets.GetStreamedTexture(reference, TextureSemantic.Albedo));
            Assert.Equal(64u, original.Width);
            Assert.True(assets.SharedTextureMemoryBytes > 4096L * 1024 * 1024);
            long originalBytes = assets.TextureMemoryBytes;

            device.Budgets = [new(1, GpuMemoryHeapKind.Local, 8192 * MiB, 8064 * MiB)];
            assets.UpdateTextureMemoryBudget(tick += 250);
            Assert.Equal(1, device.TrimmedHeap);
            device.FailUploads = true;
            for (int frame = 0; frame < 30; frame++)
                assets.AdvanceTextureStreaming();
            await PumpUntil(assets, () => device.FailedUploads > 0);
            Assert.Empty(retired);
            Assert.Same(original, assets.GetStreamedTexture(reference, TextureSemantic.Albedo));
            Assert.Equal(originalBytes, assets.TextureMemoryBytes);

            device.FailUploads = false;
            await PumpUntil(assets, () => retired.Count == 1);
            ITexture compact = Assert.IsAssignableFrom<ITexture>(assets.GetStreamedTexture(reference, TextureSemantic.Albedo));
            Assert.Equal(16u, compact.Width);
            Assert.True(assets.TextureMemoryBytes > originalBytes);
            FinishRetirement(retired);
            Assert.True(assets.TextureMemoryBytes < originalBytes);

            assets.RequestTextureResidency(compact, 64);
            assets.RequestTexture(reference, TextureSemantic.Albedo);
            assets.PumpTextureStreaming();
            Assert.Equal(1, assets.PendingTextureRequests);
            device.Budgets = [new(1, GpuMemoryHeapKind.Local, 8192 * MiB, 4200 * MiB)];
            assets.UpdateTextureMemoryBudget(tick += 250);
            assets.PumpTextureStreaming();
            Assert.Equal(1, assets.PendingTextureRequests);
            assets.UpdateTextureMemoryBudget(tick += 250);
            await PumpUntil(assets, () => assets.PendingTextureRequests == 0);
            Assert.Equal(64u, assets.GetStreamedTexture(reference, TextureSemantic.Albedo)!.Width);
            FinishRetirement(retired);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void BudgetQueryUsesPreferredLocalHeapAndFallsBackAfterMissingSamples()
    {
        WithImage((root, _) =>
        {
            using BudgetTestDevice device = new();
            using AssetDatabase assets = new(device, root);
            device.Budgets = [new(2, GpuMemoryHeapKind.NonLocal, 200_000, 0), new(1, GpuMemoryHeapKind.Local, 100_000, 0)];
            assets.UpdateTextureMemoryBudget(0);
            Assert.Equal(long.MaxValue, assets.TextureMemoryBudgetBytes);
            assets.ApplyTextureSettings(4096, false);
            Assert.Equal(4096, assets.ConfiguredTextureMemoryBudgetMiB);
            Assert.Equal(assets.RecommendedTextureMemoryBudgetBytes, assets.TextureMemoryBudgetBytes);
            assets.ApplyTextureSettings(0, false);
            Assert.Equal(0, assets.ConfiguredTextureMemoryBudgetMiB);
            Assert.Equal(long.MaxValue, assets.TextureMemoryBudgetBytes);
            device.Budgets = [];
            long tick = Environment.TickCount64 + 30_000;
            assets.UpdateTextureMemoryBudget(tick);
            assets.UpdateTextureMemoryBudget(tick + 250);
            Assert.Equal(long.MaxValue, assets.TextureMemoryBudgetBytes);
            assets.UpdateTextureMemoryBudget(tick + 500);
            Assert.Equal(assets.RecommendedTextureMemoryBudgetBytes, assets.TextureMemoryBudgetBytes);
        });
    }

    private static async Task PumpUntil(AssetDatabase assets, Func<bool> condition)
    {
        for (int i = 0; i < 2000 && !condition(); i++)
        {
            assets.PumpTextureStreaming();
            await Task.Delay(2);
        }
        Assert.True(condition());
    }

    private static void FinishRetirement(Queue<(ITexture Texture, Action Complete)> retired)
    {
        var (texture, complete) = retired.Dequeue();
        texture.Dispose();
        complete();
    }

    private sealed class BudgetTestDevice : IDevice
    {
        private readonly NullDevice _device = new();
        public IReadOnlyList<GpuMemoryHeapBudget> Budgets { get; set; } = [];
        public bool FailUploads { get; set; }
        public int FailedUploads { get; private set; }
        public int TrimmedHeap { get; private set; } = -1;
        public string Name => _device.Name;
        public FeatureInfo Features => _device.Features with { DedicatedVideoMemory = 8192UL * 1024 * 1024 };
        public IMemoryAllocator MemoryAllocator => _device.MemoryAllocator;
        public IReadOnlyList<GpuMemoryHeapBudget> QueryGpuMemoryBudget() => Budgets;
        public int? GetTextureMemoryHeapIndex() => 1;
        public void TrimGpuMemory(int heapIndex) => TrimmedHeap = heapIndex;
        public ITexture CreateTexture(in TextureDescription description) => TextureMemoryBudget.Create(this, description, static value => new NullTexture(value));
        public void UploadTextureSubresources(ITexture texture, ReadOnlySpan<TextureSubresourceData> subresources)
        {
            if (FailUploads)
            {
                FailedUploads++;
                throw new OutOfMemoryException();
            }
            _device.UploadTextureSubresources(texture, subresources);
        }
        public IBuffer CreateBuffer(in BufferDescription description) => _device.CreateBuffer(description);
        public ITextureView CreateTextureView(ITexture texture, TextureViewType type) => _device.CreateTextureView(texture, type);
        public ITextureView CreateTextureView(ITexture texture, in TextureViewDescription description) => _device.CreateTextureView(texture, description);
        public ISampler CreateSampler(in SamplerDescription description) => _device.CreateSampler(description);
        public IShaderProgram CreateShaderProgram(in ShaderProgramDescription description) => _device.CreateShaderProgram(description);
        public IGraphicsPipeline CreateGraphicsPipeline(in GraphicsPipelineDescription description) => _device.CreateGraphicsPipeline(description);
        public IComputePipeline CreateComputePipeline(in ComputePipelineDescription description) => _device.CreateComputePipeline(description);
        public ICommandBuffer CreateCommandBuffer() => _device.CreateCommandBuffer();
        public void UploadBufferData(IBuffer buffer, ReadOnlySpan<byte> data, ulong bufferOffset = 0) => _device.UploadBufferData(buffer, data, bufferOffset);
        public void UploadTextureData(ITexture texture, ReadOnlySpan<byte> data) => _device.UploadTextureData(texture, data);
        public void FlushUploads() => _device.FlushUploads();
        public void Submit(ICommandBuffer commandBuffer) => _device.Submit(commandBuffer);
        public void WaitIdle() => _device.WaitIdle();
        public void Dispose() => _device.Dispose();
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
