using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

internal sealed class DecalTrailFrame : IDisposable
{
    private const int ChunksPerPage = 32;
    private const int PageCount = 16;
    private const int FirstVertex = 1;
    internal const int CacheCapacity = ChunksPerPage * PageCount;
    private static readonly int Stride = ParticleTrailVertex.SizeInBytes;
    private readonly List<IBuffer> _pages = [];
    private readonly Dictionary<DecalTrailChunk, Entry> _cache = [];
    private readonly Entry[] _entries = new Entry[CacheCapacity];
    private readonly List<VisibleChunk> _visible = [];
    private readonly ParticleTrailVertex[] _scratch = new ParticleTrailVertex[DecalTrailChunk.VertexCapacity];
    private IBuffer? _overflow;
    private int _next;
    private long _frame;

    private sealed class Entry(int index)
    {
        internal readonly int Index = index;
        internal DecalTrailChunk? Chunk;
        internal long LastFrame;
        internal int Revision;
        internal int Count;
        internal float HalfWidth;
    }

    private readonly record struct VisibleChunk(DecalTrail Trail, DecalTrailChunk Chunk, bool Scene, bool Game);
    internal readonly record struct Draw(IBuffer Buffer, int First, int Count, AssetReference Material, Color Tint);
    internal List<Draw> SceneDraws { get; } = [];
    internal List<Draw> GameDraws { get; } = [];

    internal void Prepare(IDevice device, IReadOnlyList<DecalTrail> trails, Matrix4x4? scene, Matrix4x4? game)
    {
        SceneDraws.Clear();
        GameDraws.Clear();
        _overflow?.Dispose();
        _overflow = null;
        if (trails.Count == 0)
        {
            if (_pages.Count != 0)
                Dispose();
            return;
        }
        if (scene is null && game is null)
            return;

        _visible.Clear();
        _frame++;
        int pinned = 0;
        int missingVertices = 0;
        for (int i = 0; i < trails.Count; i++)
        {
            DecalTrail trail = trails[i];
            if (trail.Opacity <= 0f || trail.Color.A <= 0f)
                continue;
            var chunks = trail.Chunks;
            for (int j = 0; j < chunks.Count; j++)
            {
                DecalTrailChunk chunk = chunks[j];
                bool sceneVisible = scene.HasValue && chunk.IsVisible(trail.HalfWidth, scene.Value);
                bool gameVisible = game.HasValue && chunk.IsVisible(trail.HalfWidth, game.Value);
                if (!sceneVisible && !gameVisible)
                    continue;
                _visible.Add(new(trail, chunk, sceneVisible, gameVisible));
                if (_cache.TryGetValue(chunk, out Entry? entry))
                {
                    entry.LastFrame = _frame;
                    pinned++;
                }
                else
                    missingVertices += chunk.Count * DecalTrailChunk.VerticesPerSegment;
            }
        }

        int overflowFirst = FirstVertex;
        foreach (VisibleChunk visible in _visible)
        {
            DecalTrail trail = visible.Trail;
            DecalTrailChunk chunk = visible.Chunk;
            int count = chunk.Count * DecalTrailChunk.VerticesPerSegment;
            IBuffer buffer;
            int first;
            if (!_cache.TryGetValue(chunk, out Entry? entry) && pinned < CacheCapacity)
            {
                entry = Reserve(device, chunk);
                pinned++;
                missingVertices -= count;
            }
            if (entry is not null)
            {
                buffer = _pages[entry.Index / ChunksPerPage];
                first = FirstVertex + entry.Index % ChunksPerPage * DecalTrailChunk.VertexCapacity;
                if (entry.Revision != chunk.Revision || entry.HalfWidth != trail.HalfWidth)
                {
                    int from = entry.HalfWidth == trail.HalfWidth ? Math.Max(0, entry.Count - 1) : 0;
                    Upload(device, buffer, first, trail, chunk, from);
                    entry.Count = chunk.Count;
                    entry.Revision = chunk.Revision;
                    entry.HalfWidth = trail.HalfWidth;
                }
            }
            else
            {
                buffer = _overflow ??= CreateBuffer(device, missingVertices);
                first = overflowFirst;
                overflowFirst += count;
                Upload(device, buffer, first, trail, chunk, 0);
            }
            Color tint = trail.Color;
            tint.A *= Math.Clamp(trail.Opacity, 0f, 1f);
            Draw draw = new(buffer, first, count, trail.MaterialAsset, tint);
            if (visible.Scene) AddDraw(SceneDraws, draw);
            if (visible.Game) AddDraw(GameDraws, draw);
        }
        _visible.Clear();
    }

    private Entry Reserve(IDevice device, DecalTrailChunk chunk)
    {
        Entry entry;
        if (_cache.Count < CacheCapacity)
        {
            int index = _cache.Count;
            if (index % ChunksPerPage == 0)
                _pages.Add(CreateBuffer(device, ChunksPerPage * DecalTrailChunk.VertexCapacity));
            entry = _entries[index] = new Entry(index);
        }
        else
        {
            while (_entries[_next].LastFrame == _frame)
                _next = (_next + 1) % CacheCapacity;
            entry = _entries[_next];
            _next = (_next + 1) % CacheCapacity;
            _cache.Remove(entry.Chunk!);
            entry.Count = entry.Revision = 0;
        }
        entry.LastFrame = _frame;
        entry.Chunk = chunk;
        _cache.Add(chunk, entry);
        return entry;
    }

    private static IBuffer CreateBuffer(IDevice device, int vertices) => device.CreateBuffer(new BufferDescription
    {
        Size = (ulong)(vertices + FirstVertex) * (ulong)Stride,
        Usage = BufferUsage.Vertex | BufferUsage.TransferDestination,
        Memory = MemoryUsage.CpuToGpu,
    });

    private unsafe void Upload(IDevice device, IBuffer buffer, int first, DecalTrail trail, DecalTrailChunk chunk, int from)
    {
        int offset = first + from * DecalTrailChunk.VerticesPerSegment;
        int count = (chunk.Count - from) * DecalTrailChunk.VerticesPerSegment;
        Span<ParticleTrailVertex> vertices = _scratch.AsSpan(0, count);
        chunk.WriteVertices(trail, from, vertices);
        IntPtr mapped = buffer.Map();
        if (mapped == IntPtr.Zero)
        {
            device.UploadBufferData(buffer, MemoryMarshal.AsBytes(vertices), (ulong)offset * (ulong)Stride);
            return;
        }
        vertices.CopyTo(new Span<ParticleTrailVertex>((ParticleTrailVertex*)mapped + offset, count));
        buffer.Unmap();
    }

    private static void AddDraw(List<Draw> draws, Draw draw)
    {
        if (draws.Count != 0)
        {
            Draw previous = draws[^1];
            if (previous.Buffer == draw.Buffer && previous.First + previous.Count == draw.First &&
                previous.Material == draw.Material && previous.Tint == draw.Tint)
            {
                draws[^1] = previous with { Count = previous.Count + draw.Count };
                return;
            }
        }
        draws.Add(draw);
    }

    public void Dispose()
    {
        foreach (IBuffer page in _pages)
            page.Dispose();
        _pages.Clear();
        _overflow?.Dispose();
        _overflow = null;
        _cache.Clear();
        Array.Clear(_entries);
        _next = 0;
        _visible.Clear();
        SceneDraws.Clear();
        GameDraws.Clear();
    }
}
