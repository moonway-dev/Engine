using System.Diagnostics;
using System.Security.Cryptography;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Assets;

public sealed partial class AssetDatabase
{
    internal sealed record PreparedTexture(int Width, int Height, TextureFormat Format, byte[][] Mips)
    {
        public string SourceHash { get; init; } = string.Empty;
        public FileStamp SourceStamp { get; init; }
    }
    private sealed record TextureRequest(Task<PreparedTexture> Source, Task<PreparedTexture> Preparation, int FirstMip, bool PressureReduction);
    private readonly Dictionary<(string Path, TextureSemantic Semantic), TextureRequest> _textureRequests = [];
    private readonly Dictionary<(string Path, TextureSemantic Semantic), int> _textureFirstMip = [];
    private readonly Dictionary<(string Path, TextureSemantic Semantic), Exception> _textureFailures = [];
    private readonly SemaphoreSlim _texturePreparationGate = new(2, 2);
    private readonly SemaphoreSlim _textureCompressionGate = new(1, 1);
    private long _texturePumpTick;
    private bool _textureTwoChannelNormals;
    public bool TextureTwoChannelNormals
    {
        get => _textureTwoChannelNormals;
        set
        {
            if (_textureTwoChannelNormals == value) return;
            _textureTwoChannelNormals = value;
            foreach (var key in _textures.Keys.Where(key => key.Semantic == TextureSemantic.Normal).ToArray())
            {
                _textureRequests.Remove(key);
                _textureFailures.Remove(key);
                int mip = _textureFirstMip.GetValueOrDefault(key);
                _textureFirstMip[key] = -1;
                RequestTexture(key.Path, key.Semantic, mip);
            }
        }
    }
    public long SharedTextureMemoryBytes => TextureMemoryBudget.For(_device).Bytes;
    public long RecommendedTextureMemoryBudgetBytes => TextureMemoryBudget.RecommendedLimit(_device.Features.DedicatedVideoMemory);
    public void ApplyTextureSettings(int budgetMiB, bool twoChannelNormals)
    {
        if (budgetMiB <= 0)
        {
            TextureMemoryBudget.For(_device).UseAutomaticLimit();
            UpdateTextureMemoryBudget(Environment.TickCount64);
        }
        else
            TextureMemoryBudgetBytes = (long)budgetMiB * 1024 * 1024;
        TextureTwoChannelNormals = twoChannelNormals;
    }
    public bool TextureCompressionEnabled { get; set; } = true;
    public bool InPlaceTextureStreaming { get; set; } = true;
    public int TextureUploadBudgetBytes { get; set; } = 8 * 1024 * 1024;
    public long TextureMemoryBudgetBytes
    {
        get => TextureMemoryBudget.For(_device).Limit;
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            TextureMemoryBudget.For(_device).Limit = value;
        }
    }
    public long TextureMemoryBytes => Interlocked.Read(ref _textureMemoryBytes);
    public double TextureUploadBudgetMilliseconds { get; set; } = 2;
    public int PendingTextureRequests => _textureRequests.Count;
    public int TextureCacheHits => _textureCacheHitCount;
    public int TextureCacheMisses => _textureCacheMissCount;

    private readonly Dictionary<ITexture, ((string Path, TextureSemantic Semantic) Key, int Width, int Height)> _streamedTextures = [];
    private readonly Dictionary<(string Path, TextureSemantic Semantic), int> _textureMipLimits = [];
    private readonly Dictionary<(string Path, TextureSemantic Semantic), int> _textureDemands = [];
    private readonly Dictionary<(string Path, TextureSemantic Semantic), (int Mip, int Frames)> _textureDemandHistory = [];
    private sealed class TextureBudgetExceededException() : InvalidOperationException("The texture memory budget cannot accommodate this allocation.");

    private readonly Dictionary<ITexture, int> _inPlaceTextures = [];
    private long _textureMemoryBytes;
    private readonly Dictionary<ITexture, long> _textureAllocations = [];
    public Action<ITexture>? TextureRetirement { get; set; }
    public Action<ITexture, Action>? TextureRetirementWithCompletion { get; set; }

    private void ReleaseTextureAllocation(ITexture texture)
    {
        TextureSampling.Release(texture);
        _inPlaceTextures.Remove(texture);
        if (_textureAllocations.Remove(texture, out long bytes))
            Interlocked.Add(ref _textureMemoryBytes, -bytes);
    }

    private void DisposeTextureAllocation(ITexture texture)
    {
        texture.Dispose();
        ReleaseTextureAllocation(texture);
    }

    private bool CanAllocateTexture(long bytes) => bytes <= Math.Max(0, TextureMemoryBudgetBytes) - SharedTextureMemoryBytes;
    public void RequestTextureResidency(ITexture texture, float pixels)
    {
        if (!_streamedTextures.TryGetValue(texture, out var source))
            return;
        _textureLastDemand[source.Key] = _textureDemandFrame;
        float ratio = Math.Max(source.Width, source.Height) / MathF.Max(pixels, 1);
        int mip = Math.Clamp((int)MathF.Floor(MathF.Log2(MathF.Max(ratio, 1))), 0, _textureMipLimits.GetValueOrDefault(source.Key, 10));
        if (!_textureDemands.TryGetValue(source.Key, out int previous) || mip < previous)
            _textureDemands[source.Key] = mip;
    }

    public void AdvanceTextureStreaming()
    {
        _textureDemandFrame++;
        UpdateTextureMemoryBudget(Environment.TickCount64);
        QueueTexturePressureReduction();
        foreach (var key in _textureFirstMip.Keys)
            if (!_textureDemands.ContainsKey(key))
                _textureDemands[key] = Math.Min(_textureMipLimits.GetValueOrDefault(key, 10), _textureFirstMip[key] + 1);
        foreach (var (key, requested) in _textureDemands.ToArray())
        {
            int current = _textureFirstMip.GetValueOrDefault(key);
            int mip = Math.Clamp(requested, Math.Max(0, current - 1), current + 1);
            var history = _textureDemandHistory.GetValueOrDefault(key);
            history = history.Mip == mip ? (mip, history.Frames + 1) : (mip, 1);
            _textureDemandHistory[key] = history;
            if (mip == current || history.Frames < (mip > current ? 120 : 8))
                continue;
            RequestTexture(key.Path, key.Semantic, mip);
            _textureDemandHistory[key] = (mip, 0);
        }
        _textureDemands.Clear();
        PumpTextureStreaming();
    }

    private void RetireTexture(ITexture texture)
    {
        _streamedTextures.Remove(texture);
        TextureSampling.Invalidate();
        if (TextureRetirementWithCompletion is { } retireWithCompletion)
            retireWithCompletion(texture, () => ReleaseTextureAllocation(texture));
        else if (TextureRetirement is { } retire)
            retire(texture);
        else
            _retiredTextures.Add(texture);
    }

    public ITexture? GetStreamedTexture(AssetReference reference, TextureSemantic semantic)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PumpTextureStreaming();
        string path = NormalizeAssetPath(reference.Key);
        return _textures.TryGetValue((path, semantic), out ITexture? texture)
            ? texture : RequestTexture(path, semantic);
    }

    public ITexture? RequestTexture(AssetReference reference, TextureSemantic semantic, int firstMip = 0) =>
        RequestTexture(reference.Key, semantic, firstMip);

    public ITexture? RequestTexture(string reference, TextureSemantic semantic, int firstMip = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (firstMip < 0 || firstMip > 30)
            throw new ArgumentOutOfRangeException(nameof(firstMip));
        PumpTextureStreaming();
        string path = NormalizeAssetPath(reference);
        var key = (path, semantic);
        _textures.TryGetValue(key, out ITexture? current);
        if (_textureFailures.TryGetValue(key, out Exception? failure))
            throw new InvalidDataException($"Cannot prepare texture '{path}'.", failure);
        if (current is not null && _textureFirstMip.GetValueOrDefault(key) == firstMip)
            return current;
        QueueTextureRequest(key, firstMip, false);
        return current;
    }

    private void QueueTextureRequest((string Path, TextureSemantic Semantic) key, int firstMip, bool pressureReduction)
    {
        if (_textureFailures.ContainsKey(key))
            return;
        if (_textureRequests.TryGetValue(key, out TextureRequest? pending))
        {
            if (pressureReduction || !pending.PressureReduction)
                _textureRequests[key] = pending with { FirstMip = firstMip, PressureReduction = pressureReduction };
            return;
        }
        var (path, semantic) = key;
        bool compression = TextureCompressionEnabled && _device.Features.SupportsBcCompression;
        CancellationToken token = _importCancellation.Token;
        Task<PreparedTexture> source = Task.Run(async () =>
        {
            await _texturePreparationGate.WaitAsync(token).ConfigureAwait(false);
            try { return PrepareTexture(path, semantic, false); }
            finally { _texturePreparationGate.Release(); }
        }, token);
        Task<PreparedTexture> prepared = compression ? PrepareCompressedTexture(source, path, semantic, token) : source;
        _textureRequests.Add(key, new(source, prepared, firstMip, pressureReduction));
    }

    private async Task<PreparedTexture> PrepareCompressedTexture(Task<PreparedTexture> source, string path,
        TextureSemantic semantic, CancellationToken token)
    {
        PreparedTexture decoded = await source.ConfigureAwait(false);
        await _textureCompressionGate.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => PrepareTexture(path, semantic, true, decoded), token).ConfigureAwait(false); }
        finally { _textureCompressionGate.Release(); }
    }

    public bool IsTextureReady(AssetReference reference, TextureSemantic semantic)
    {
        string path = NormalizeAssetPath(reference.Key);
        return _textures.ContainsKey((path, semantic));
    }

    public void PumpTextureStreaming()
    {
        if (_disposed)
            return;
        long tick = Environment.TickCount64;
        UpdateTextureMemoryBudget(tick);
        if (_textureRequests.Count == 0 || tick == _texturePumpTick)
            return;
        _texturePumpTick = tick;
        long started = Stopwatch.GetTimestamp();
        long uploaded = 0;
        foreach (var (key, request) in _textureRequests
            .OrderByDescending(entry => entry.Value.PressureReduction)
            .ThenByDescending(entry => _textureLastDemand.GetValueOrDefault(entry.Key)).ToArray())
        {
            if (request.PressureReduction && (!HasAdaptiveTextureBudget || !_texturePressure.IsPressured ||
                _textureDemandFrame - _textureLastDemand.GetValueOrDefault(key) < TextureMipColdFrames))
            {
                if (request.Preparation.IsCompleted)
                {
                    _ = request.Preparation.Exception;
                    _textureRequests.Remove(key);
                }
                continue;
            }
            if (!request.Source.IsCompleted)
                continue;
            if (!request.Source.IsCompletedSuccessfully)
            {
                Exception failure = request.Source.Exception?.GetBaseException() ?? new OperationCanceledException();
                _textureRequests.Remove(key);
                _ = request.Preparation.Exception;
                Diagnostic?.Invoke($"Texture '{key.Path}': {failure.Message}");
                if (!(request.PressureReduction && _textures.ContainsKey(key)))
                    _textureFailures[key] = failure;
                continue;
            }
            bool complete = request.Preparation.IsCompleted;
            if (request.PressureReduction && !complete)
                continue;
            if (complete && !request.Preparation.IsCompletedSuccessfully)
                Diagnostic?.Invoke($"Texture compression '{key.Path}': {request.Preparation.Exception?.GetBaseException().Message}");
            PreparedTexture prepared = request.Preparation.IsCompletedSuccessfully ? request.Preparation.Result : request.Source.Result;
            int maximum = prepared.Mips.Length - 1;
            bool inPlace = !HasAdaptiveTextureBudget && InPlaceTextureStreaming && _device.ShaderTarget.BytecodeKind != ShaderBytecodeKind.Dxbc;
            if (prepared.Format.IsCompressed())
            {
                while (maximum > 0 && (Math.Max(1, prepared.Width >> maximum) < 4 || Math.Max(1, prepared.Height >> maximum) < 4)) maximum--;
                if (!inPlace && _device.ShaderTarget.BytecodeKind is ShaderBytecodeKind.Dxbc or ShaderBytecodeKind.Dxil)
                {
                    for (int mip = 1; mip <= maximum; mip++)
                    {
                        if (((prepared.Width >> mip) & 3) == 0 && ((prepared.Height >> mip) & 3) == 0)
                            continue;
                        maximum = mip - 1;
                        break;
                    }
                }
            }
            int desired = Math.Min(request.FirstMip, maximum);
            _textureMipLimits[key] = maximum;
            int first = desired;
            _textures.TryGetValue(key, out ITexture? resident);
            int current = Math.Clamp(_textureFirstMip.GetValueOrDefault(key), 0, maximum);
            bool sameFormat = resident?.Format == prepared.Format;
            if (!request.PressureReduction && sameFormat && _textureFirstMip.GetValueOrDefault(key) == request.FirstMip)
            {
                if (complete)
                    _textureRequests.Remove(key);
                continue;
            }
            if (resident is not null && sameFormat && !request.PressureReduction && !HasAdaptiveTextureBudget &&
                _inPlaceTextures.TryGetValue(resident, out int loaded))
            {
                long updateBytes = prepared.Mips.Skip(first).Take(Math.Max(0, loaded - first)).Sum(mip => (long)mip.Length);
                if (uploaded > 0 && uploaded + updateBytes > Math.Max(1, TextureUploadBudgetBytes))
                    break;
                if (first < loaded)
                {
                    TextureSubresourceData[] updates = Enumerable.Range(first, loaded - first).Select(mip =>
                        new TextureSubresourceData { MipLevel = (uint)mip, ArrayLayer = 0, Data = prepared.Mips[mip] }).ToArray();
                    _device.UploadTextureSubresources(resident, updates);
                    _inPlaceTextures[resident] = first;
                }
                TextureSampling.SetFirstMip(_device, resident, (uint)first);
                _textureFirstMip[key] = request.FirstMip;
                _textureRevisions[key.Path] = ++_textureRevision;
                if (complete) _textureRequests.Remove(key);
                uploaded += updateBytes;
                continue;
            }
            long bytes = prepared.Mips.Skip(first).Sum(mip => (long)mip.Length);
            long allocationBytes = inPlace ? prepared.Mips.Sum(mip => (long)mip.Length) : bytes;
            long residentBytes = resident is null ? 0 : _textureAllocations.GetValueOrDefault(resident);
            bool reduction = HasAdaptiveTextureBudget && resident is not null && !inPlace && allocationBytes < residentBytes &&
                (request.PressureReduction || desired > current);
            if (request.PressureReduction && !reduction)
            {
                _textureRequests.Remove(key);
                continue;
            }
            if (HasAdaptiveTextureBudget && resident is null)
            {
                while (first < maximum && !CanStreamTexture(allocationBytes, false, true))
                {
                    bytes -= prepared.Mips[first++].Length;
                    allocationBytes = bytes;
                }
            }
            if (!CanStreamTexture(allocationBytes, reduction, resident is null))
                continue;
            if (HasAdaptiveTextureBudget && tick < _textureAllocationRetryTick)
                break;
            if (uploaded > 0 && uploaded + bytes > Math.Max(1, TextureUploadBudgetBytes))
                break;
            ITexture texture;
            try
            {
                texture = UploadPreparedTexture(prepared, first, inPlace, completeUpload: reduction);
            }
            catch (Exception exception) when (HasAdaptiveTextureBudget &&
                (exception is TextureBudgetExceededException || _device.IsGpuMemoryAllocationFailure(exception)))
            {
                _texturePressure.ReportPressure();
                _textureAllocationRetryTick = tick + TextureBudgetSampleInterval;
                break;
            }
            if (_textures.TryGetValue(key, out ITexture? previous))
                RetireTexture(previous);
            _textures[key] = texture;
            _streamedTextures[texture] = (key, prepared.Width, prepared.Height);
            _textureFirstMip[key] = desired == first ? request.FirstMip : first;
            _textureRevisions[key.Path] = ++_textureRevision;
            if (!_textureFiles.ContainsKey(key.Path))
            {
                _textureFiles.Add(key.Path, new TextureFileState(prepared.SourceStamp, prepared.SourceHash));
                _textureRefreshQueue.Enqueue(key.Path);
            }
            if (complete && first == desired)
                _textureRequests.Remove(key);
            uploaded += bytes;
            if (uploaded >= Math.Max(1, TextureUploadBudgetBytes) || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= TextureUploadBudgetMilliseconds)
                break;
        }
    }

    private ITexture UploadPreparedTexture(PreparedTexture prepared, int firstMip, bool inPlace = false, bool completeUpload = false)
    {
        int allocationMip = inPlace ? 0 : firstMip;
        long bytes = prepared.Mips.Skip(allocationMip).Sum(mip => (long)mip.Length);
        if (!CanAllocateTexture(bytes))
            throw new TextureBudgetExceededException();
        int width = Math.Max(1, prepared.Width >> allocationMip), height = Math.Max(1, prepared.Height >> allocationMip);
        ITexture texture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(width, height), Format = prepared.Format,
            MipLevels = (uint)(prepared.Mips.Length - allocationMip),
            Usage = TextureUsage.Sampled | TextureUsage.TransferSource | TextureUsage.TransferDestination,
        });
        if (HasAdaptiveTextureBudget)
            _texturePressure.Charge(bytes);
        try
        {
            TextureSubresourceData[] subresources = prepared.Mips.Skip(firstMip).Select((mip, index) =>
                new TextureSubresourceData { MipLevel = (uint)(index + firstMip - allocationMip), ArrayLayer = 0, Data = mip }).ToArray();
            _device.UploadTextureSubresources(texture, subresources);
            if (completeUpload)
                _device.FlushUploads();
            if (inPlace)
            {
                TextureSampling.SetFirstMip(_device, texture, (uint)firstMip);
                _inPlaceTextures.Add(texture, firstMip);
            }
            _textureAllocations.Add(texture, bytes);
            Interlocked.Add(ref _textureMemoryBytes, bytes);
            return texture;
        }
        catch
        {
            TextureSampling.Release(texture);
            texture.Dispose();
            throw;
        }
    }

    private PreparedTexture PrepareTexture(string path, TextureSemantic semantic, bool compression, PreparedTexture? source = null)
    {
        FileStamp stamp = GetFileStamp(path);
        string hash = HashTextureFile(path);
        if (source is not null && source.SourceHash != hash)
            throw new IOException("Texture changed during preparation.");
        CompressionFormat profile = semantic == TextureSemantic.Height ? CompressionFormat.Bc4
            : semantic == TextureSemantic.Normal && TextureTwoChannelNormals ? CompressionFormat.Bc5 : CompressionFormat.Bc7;
        string directory = Path.Combine(_rootDirectory, "Cache", "Textures");
        string suffix = compression && profile != CompressionFormat.Bc7 ? $"{profile}-v1" : "v1";
        string target = Path.Combine(directory, $"{hash}-{(int)semantic}-{(compression ? 1 : 0)}-{suffix}.texture");
        if (File.Exists(target))
        {
            try
            {
                PreparedTexture cached = ReadPreparedTexture(target);
                Interlocked.Increment(ref _textureCacheHitCount);
                return cached with { SourceHash = hash, SourceStamp = stamp };
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or OverflowException or NotSupportedException) { }
        }
        Interlocked.Increment(ref _textureCacheMissCount);
        _importCancellation.Token.ThrowIfCancellationRequested();
        bool srgb = semantic is TextureSemantic.Albedo or TextureSemantic.Emission;
        if (source is null)
        {
            ImageData image = ImageLoader.Load(path);
            source = new PreparedTexture(image.Width, image.Height, GetTextureFormat(semantic),
                TextureMipmaps.Create(image.Pixels, image.Width, image.Height, srgb));
        }
        int width = source.Width, height = source.Height;
        byte[][] mipmaps = source.Mips.ToArray();
        TextureFormat format = source.Format;
        if (compression && width >= 4 && height >= 4 && width % 4 == 0 && height % 4 == 0)
        {
            BcEncoder encoder = new(profile);
            encoder.InputOptions.Bc4Component = ColorComponent.R;
            encoder.InputOptions.Bc5Component1 = ColorComponent.R;
            encoder.InputOptions.Bc5Component2 = ColorComponent.G;
            encoder.OutputOptions.GenerateMipMaps = false;
            encoder.OutputOptions.Quality = CompressionQuality.Balanced;
            encoder.Options.TaskCount = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
            for (int mip = 0; mip < mipmaps.Length; mip++)
            {
                _importCancellation.Token.ThrowIfCancellationRequested();
                mipmaps[mip] = encoder.EncodeToRawBytesAsync(mipmaps[mip], Math.Max(1, width >> mip),
                    Math.Max(1, height >> mip), BCnEncoder.Encoder.PixelFormat.Rgba32, _importCancellation.Token)
                    .GetAwaiter().GetResult()[0];
            }
            format = profile switch
            {
                CompressionFormat.Bc4 => TextureFormat.BC4Unorm,
                CompressionFormat.Bc5 => TextureFormat.BC5Unorm,
                _ => srgb ? TextureFormat.BC7Srgb : TextureFormat.BC7Unorm,
            };
        }
        PreparedTexture prepared = new(width, height, format, mipmaps) { SourceHash = hash, SourceStamp = stamp };
        if (HashTextureFile(path) != hash || GetFileStamp(path) != stamp)
            throw new IOException("Texture changed during preparation.");
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            using (BinaryWriter writer = new(File.Create(temporary)))
            {
                writer.Write(0x31585445);
                writer.Write(prepared.Width);
                writer.Write(prepared.Height);
                writer.Write((int)prepared.Format);
                writer.Write(prepared.Mips.Length);
                foreach (byte[] mip in prepared.Mips)
                {
                    writer.Write(mip.Length);
                    writer.Write(SHA256.HashData(mip));
                    writer.Write(mip);
                }
            }
            File.Move(temporary, target, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Diagnostic?.Invoke($"Texture cache: {exception.Message}");
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return prepared;
    }

    private int _textureCacheHitCount;
    private int _textureCacheMissCount;

    private static PreparedTexture ReadPreparedTexture(string path)
    {
        using BinaryReader reader = new(File.OpenRead(path));
        if (reader.ReadInt32() != 0x31585445)
            throw new InvalidDataException("Invalid texture cache header.");
        int width = reader.ReadInt32(), height = reader.ReadInt32();
        TextureFormat format = (TextureFormat)reader.ReadInt32();
        int count = reader.ReadInt32();
        if (width < 1 || height < 1 || width > 32768 || height > 32768 || count != 1 + (int)MathF.Floor(MathF.Log2(Math.Max(width, height))))
            throw new InvalidDataException("Invalid texture cache dimensions.");
        byte[][] mips = new byte[count][];
        for (int mip = 0; mip < count; mip++)
        {
            int length = reader.ReadInt32();
            if (length != checked((int)format.SizeBytes((uint)Math.Max(1, width >> mip), (uint)Math.Max(1, height >> mip)))
                || length > reader.BaseStream.Length - reader.BaseStream.Position - 32)
                throw new InvalidDataException("Invalid cached mip size.");
            byte[] hash = reader.ReadBytes(32);
            mips[mip] = reader.ReadBytes(length);
            if (!SHA256.HashData(mips[mip]).AsSpan().SequenceEqual(hash))
                throw new InvalidDataException("Texture cache checksum mismatch.");
        }
        return new(width, height, format, mips);
    }

    private void DisposeTextureStreaming()
    {
        try { Task.WhenAll(_textureRequests.Values.Select(request => request.Preparation)).GetAwaiter().GetResult(); }
        catch (Exception exception) when (exception is not OutOfMemoryException) { }
        _textureRequests.Clear();
        _textureFailures.Clear();
        _textureFirstMip.Clear();
        _textureMipLimits.Clear();
        _textureDemands.Clear();
        _textureDemandHistory.Clear();
        _streamedTextures.Clear();
        _texturePreparationGate.Dispose();
        _textureCompressionGate.Dispose();
    }
}
