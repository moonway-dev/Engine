using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly Dictionary<Terrain, TerrainPreparation> _preparedTerrains = [];

    public TerrainPreparation PrepareTerrain(Terrain terrain)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        if (_preparedTerrains.TryGetValue(terrain, out TerrainPreparation? existing))
            return existing;
        TerrainPreparation preparation = new(this, terrain);
        _preparedTerrains.Add(terrain, preparation);
        return preparation;
    }

    private void AttachPreparedTerrains(Scene.Scene scene)
    {
        foreach (Terrain terrain in scene.AllComponents.OfType<Terrain>())
        {
            if (!_preparedTerrains.Remove(terrain, out TerrainPreparation? preparation))
                continue;
            if (!preparation.IsComplete)
            {
                preparation.Dispose();
                continue;
            }
            preparation.Attach();
        }
    }

    public sealed class TerrainPreparation : IDisposable
    {
        private readonly RendererModule _renderer;
        private readonly Terrain _terrain;
        private readonly TerrainState _state;
        private readonly List<(TerrainChunk Chunk, long Revision, TerrainSurfaceKey Key, Task<byte[][]> Task)> _pending = [];
        private readonly long _revision;
        private int _next;
        private bool _adopted;
        private bool _disposed;
        public int Total { get; }
        public int Resolved { get; private set; }
        internal int PendingBakeCount => _pending.Count(request => !request.Task.IsCompleted);
        public bool IsComplete => !_disposed && Resolved == Total && IsCurrent();

        private bool IsCurrent()
        {
            if (!ReferenceEquals(_terrain.Data, _state.Data) || _terrain.Data?.Revision != _revision
                || _terrain.HeightDataAsset != _state.Asset || _terrain.SizeX != _state.SizeX
                || _terrain.SizeZ != _state.SizeZ || _terrain.HeightScale != _state.HeightScale
                || Math.Clamp(_terrain.ChunkResolution, 2, 1024) != _state.Resolution
                || TerrainSurfaceBaker.NormalizeResolution(_terrain.TextureResolution) != _state.TextureResolution)
                return false;
            _renderer.ResolveTerrainLayers(_terrain, out string signature);
            return signature == _state.MaterialSignature;
        }

        internal TerrainPreparation(RendererModule renderer, Terrain terrain)
        {
            _renderer = renderer;
            _terrain = terrain;
            TerrainData data = terrain.Data ?? throw new InvalidOperationException("Terrain data is not loaded.");
            _revision = data.Revision;
            TerrainLayerSource[] layers = renderer.ResolveTerrainLayers(terrain, out string signature);
            int resolution = Math.Clamp(terrain.ChunkResolution, 2, 1024);
            _state = new TerrainState
            {
                Data = data, Asset = terrain.HeightDataAsset, Resolution = resolution,
                TextureResolution = TerrainSurfaceBaker.NormalizeResolution(terrain.TextureResolution),
                Width = data.Width, Depth = data.Depth, SizeX = terrain.SizeX, SizeZ = terrain.SizeZ,
                HeightScale = terrain.HeightScale, MaterialSignature = signature, Layers = layers,
            };
            if (renderer.CanUseTerrainMaterials(terrain, data))
                _state.Gpu = renderer.CreateTerrainMaterialResources(terrain, _state);
            Total = ((data.Width - 2) / resolution + 1) * ((data.Depth - 2) / resolution + 1);
        }

        public void Pump()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_adopted)
                return;
            if (!IsCurrent())
                throw new InvalidOperationException("Terrain changed during scene preparation.");
            foreach (var request in _pending.Where(request => request.Task.IsCompleted).Take(1).ToArray())
            {
                byte[][] pixels = request.Task.GetAwaiter().GetResult();
                _renderer.ApplyTerrainSurface(request.Chunk, request.Revision, pixels);
                _renderer.CacheTerrainSurface(request.Key, pixels);
                _pending.Remove(request);
                Resolved++;
                return;
            }
            int pending = _renderer._terrainBakes.Count(bake => !bake.Task.IsCompleted)
                + _renderer._preparedTerrains.Values.Sum(preparation => preparation._pending.Count(request => !request.Task.IsCompleted));
            if (_next >= Total || pending >= TerrainBakeConcurrency)
                return;
            TerrainData data = _state.Data!;
            int columns = (data.Width - 2) / _state.Resolution + 1;
            int x = _next % columns;
            int z = _next / columns;
            TerrainGeometry.BuildChunk(_terrain, x, z, 0, out Vertex[] vertices, out uint[] indices);
            Mesh mesh = new(_renderer._device!, vertices, indices, $"Terrain {_terrain.Id} {x},{z}");
            Material material = _renderer.CreateMaterial();
            RenderItem item = new() { Mesh = mesh, Material = material, BoundTransform = _terrain.Transform };
            TerrainChunk chunk = new(material, item, Math.Max(_renderer._frameSets.Length, 1));
            chunk.Meshes[0] = new(mesh, data.GetHeightChunkRevision(x, z, _state.Resolution), 0);
            if (_state.Gpu is not null)
            {
                chunk.Meshes[0]!.Detail = TerrainGeometry.BuildDetail(_renderer._device!, _terrain, x, z, mesh, vertices);
                item.TerrainDetail = chunk.Meshes[0]!.Detail;
                item.TerrainMaximumPixelError = _terrain.MaximumPixelError;
            }
            _state.Chunks.Add((x, z), chunk);
            _next++;
            if (_state.Gpu is not null)
            {
                material.AlbedoColor = Vector3.One;
                chunk.Gpu = true;
                Resolved++;
                return;
            }
            TerrainSurfaceSnapshot snapshot = TerrainSurfaceBaker.Capture(_terrain, data, x, z, _state.Resolution);
            long revision = GetTerrainSurfaceRevision(_terrain, data, x, z, _state.Resolution);
            if (_renderer.TryApplyUniformTerrainSurface(chunk, revision, snapshot, _state.Layers))
            {
                Resolved++;
                return;
            }
            TerrainSurfaceKey key = CreateTerrainSurfaceKey(snapshot, _state.MaterialSignature);
            if (_renderer._terrainSurfaceCache.TryGetValue(key, out byte[][]? cachedPixels))
            {
                _renderer.ApplyTerrainSurface(chunk, revision, cachedPixels);
                Resolved++;
                return;
            }
            _pending.Add((chunk, revision, key, Task.Run(() => TerrainSurfaceBaker.Bake(snapshot, _state.Layers))));
            _renderer.TerrainTextureBakeCount++;
        }

        internal void Attach()
        {
            _renderer._terrainStates.Add(_terrain, _state);
            foreach (TerrainChunk chunk in _state.Chunks.Values)
                _renderer._items.Add(chunk.Item);
            _adopted = true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _renderer._preparedTerrains.Remove(_terrain);
            if (_adopted)
                return;
            foreach (var request in _pending)
                _ = request.Task.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _pending.Clear();
            foreach (TerrainChunk chunk in _state.Chunks.Values)
            {
                _renderer._materials.Remove(chunk.Material);
                chunk.Material.Dispose();
                foreach (var texture in chunk.Textures) texture.Dispose();
                foreach (TerrainMesh? mesh in chunk.Meshes)
                {
                    mesh?.Detail?.Dispose();
                    mesh?.Mesh.Dispose();
                }
            }
            _state.Gpu?.Dispose();
            _state.Gpu = null;
            _state.Chunks.Clear();
        }
    }
}
