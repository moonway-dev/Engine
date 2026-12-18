using Engine.RHI;

namespace Engine.Rendering;

internal sealed class TerrainTextureBankPool(IDevice device)
{
    private sealed class Entry(ITexture[] sources, ITexture[] banks, uint[] references)
    {
        public readonly ITexture[] Sources = sources;
        public readonly ITexture[] Banks = banks;
        public readonly uint[] References = references;
        public readonly ITextureView?[] Views = sources.Select(TextureSampling.View).ToArray();
        public int Users;
    }

    internal sealed class Lease(ITexture[] banks, uint[] references, Action release) : IDisposable
    {
        private Action? _release = release;
        public ITexture[] Banks => banks;
        public uint[] References => references;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }

    private readonly List<Entry> _entries = [];

    public Lease Acquire(IReadOnlyList<ITexture> sources)
    {
        Entry? entry = _entries.FirstOrDefault(entry => entry.Sources.Length == sources.Count
            && entry.Sources.Select((source, index) => ReferenceEquals(source, sources[index]) && ReferenceEquals(entry.Views[index], TextureSampling.View(sources[index]))).All(match => match));
        if (entry is null)
        {
            var (banks, references) = TerrainMaterialResources.CreateTextureBanks(device, sources);
            entry = new Entry(sources.ToArray(), banks, references);
            _entries.Add(entry);
        }
        entry.Users++;
        Entry owned = entry;
        return new Lease(entry.Banks, entry.References, () =>
        {
            if (--owned.Users != 0)
                return;
            _entries.Remove(owned);
            foreach (ITexture bank in owned.Banks) bank.Dispose();
        });
    }
}
