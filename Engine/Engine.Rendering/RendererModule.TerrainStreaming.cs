using Engine.Core;
using Engine.Mathematics;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private bool UpdateTerrainResidency(Terrain terrain, TerrainState state)
    {
        if (terrain.Data is { } current)
            current.TrimWeightBlocks(Math.Clamp(terrain.ResidentWeightBlockLimit, 1, 4096));
        float distance = terrain.DistanceTo(Camera.Position);
        if (_editorMode)
            distance = MathF.Min(distance, terrain.DistanceTo(EditorCamera.Position));
        bool streaming = float.IsFinite(terrain.StreamingDistance) && terrain.StreamingDistance > 0 && !terrain.HeightDataAsset.IsEmpty;
        bool pinned = terrain.IsEditing || terrain.Data?.IsModified == true;
        if (streaming && !pinned && distance > terrain.StreamingDistance * (terrain.Data is null ? 1f : 1.25f))
        {
            if (state.Loading is { IsCompleted: true } abandoned)
            {
                _ = abandoned.Exception;
                state.Loading = null;
            }
            RemoveTerrainChunks(state);
            terrain.Data = null;
            state.Data = null;
            state.LoadAttempted = false;
            return false;
        }
        if (state.Loading is { IsCompleted: true } loading)
        {
            state.Loading = null;
            if (state.LoadingAsset == terrain.HeightDataAsset)
            {
                if (loading.IsCompletedSuccessfully && terrain.Data is null)
                {
                    terrain.Data = loading.Result;
                    terrain.Width = loading.Result.Width;
                    terrain.Depth = loading.Result.Depth;
                }
                else if (!loading.IsCompletedSuccessfully)
                    _log?.Warning($"Terrain '{terrain.HeightDataAsset}' could not be loaded: {loading.Exception?.GetBaseException().Message}");
            }
            else
                _ = loading.Exception;
        }
        if (!streaming || terrain.Data is not null)
            return true;
        if (state.Loading is null && !state.LoadAttempted && _terrainStates.Values.Count(item => item.Loading is not null) < 2)
        {
            state.LoadAttempted = true;
            state.LoadingAsset = terrain.HeightDataAsset;
            string path = TerrainPathResolver?.Invoke(terrain.HeightDataAsset) ?? terrain.HeightDataAsset.Key;
            state.Loading = Task.Run(() =>
            {
                using Stream stream = VirtualFileSystem.OpenRead(path);
                return TerrainData.FromStream(stream);
            });
            _ = state.Loading.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        LoadingMeshCount++;
        return false;
    }
}
