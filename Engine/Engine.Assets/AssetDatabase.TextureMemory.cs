using Engine.RHI;

namespace Engine.Assets;

public sealed partial class AssetDatabase
{
    private const int TextureBudgetSampleInterval = 250;
    private const long TextureMipColdFrames = 30;
    private readonly TextureStreamingMemoryPressure _texturePressure = new();
    private readonly Dictionary<(string Path, TextureSemantic Semantic), long> _textureLastDemand = [];
    private long _nextTextureBudgetSample = long.MinValue;
    private long _textureDemandFrame;
    private long _textureAllocationRetryTick = long.MinValue;
    private int _missingTextureBudgetSamples;

    public IReadOnlyList<GpuMemoryHeapBudget> GpuMemoryBudgets { get; private set; } = [];

    public int ConfiguredTextureMemoryBudgetMiB => (int)Math.Clamp(
        TextureMemoryBudget.For(_device).ManualLimit.GetValueOrDefault() / (1024 * 1024), 0, 1048576);

    private bool HasAdaptiveTextureBudget => _texturePressure.Heap is not null && TextureMemoryBudget.For(_device).ManualLimit is null;

    internal void UpdateTextureMemoryBudget(long tick)
    {
        if (tick < _nextTextureBudgetSample)
            return;
        _nextTextureBudgetSample = tick + TextureBudgetSampleInterval;
        IReadOnlyList<GpuMemoryHeapBudget> samples = _device.QueryGpuMemoryBudget();
        GpuMemoryHeapBudget? selected = null;
        int? preferred = _device.GetTextureMemoryHeapIndex();
        foreach (GpuMemoryHeapBudget sample in samples)
        {
            if (sample.Kind != GpuMemoryHeapKind.Local || (sample.BudgetBytes == 0 && sample.UsedBytes == 0))
                continue;
            if (sample.HeapIndex == preferred)
            {
                selected = sample;
                break;
            }
            if (preferred is null && (selected is null || sample.BudgetBytes > selected.Value.BudgetBytes))
                selected = sample;
        }
        if (selected is null && _texturePressure.Heap is not null && ++_missingTextureBudgetSamples < 3)
            return;
        if (selected is not null)
            _missingTextureBudgetSamples = 0;
        GpuMemoryBudgets = samples;
        _texturePressure.Update(selected);
        TextureMemoryBudget.For(_device).SetAutomaticLimit(selected is null ? RecommendedTextureMemoryBudgetBytes : long.MaxValue);
        if (HasAdaptiveTextureBudget && _texturePressure.IsPressured && selected is { } heap)
            _device.TrimGpuMemory(heap.HeapIndex);
    }

    private bool CanStreamTexture(long bytes, bool reduction, bool initial = false) =>
        CanAllocateTexture(bytes) && (!HasAdaptiveTextureBudget || _texturePressure.CanAllocate(bytes, reduction, initial));

    private void QueueTexturePressureReduction()
    {
        if (!HasAdaptiveTextureBudget || !_texturePressure.IsPressured || TextureRetirementWithCompletion is null ||
            _textureRequests.Values.Any(request => request.PressureReduction))
            return;

        foreach (var (key, texture) in _textures
            .OrderBy(entry => _textureLastDemand.GetValueOrDefault(entry.Key))
            .ThenByDescending(entry => _textureAllocations.GetValueOrDefault(entry.Value)))
        {
            if (!_streamedTextures.ContainsKey(texture) || !_textureMipLimits.TryGetValue(key, out int maximum) ||
                _textureDemandFrame - _textureLastDemand.GetValueOrDefault(key) < TextureMipColdFrames)
                continue;
            int current = Math.Clamp(_textureFirstMip.GetValueOrDefault(key), 0, maximum);
            if (current == maximum && !_inPlaceTextures.ContainsKey(texture))
                continue;
            QueueTextureRequest(key, Math.Min(current + 2, maximum), true);
            break;
        }
    }
}
