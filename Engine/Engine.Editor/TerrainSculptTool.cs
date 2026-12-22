using Engine.Editor.Commands;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using Engine.Core;

namespace Engine.Editor;

internal enum TerrainBrush { Raise, Smooth, Flatten, Paint, Foliage }

internal sealed class TerrainSculptTool(EditorContext context)
{
    internal static bool Enabled;
    internal static TerrainBrush Brush;
    internal static TerrainBrushPreset Preset;
    internal static AssetReference BrushTexture;
    internal static int PaintLayer = 1;
    internal static Guid FoliagePrototype;
    private TerrainFoliageStroke? _foliageStroke;
    private float _foliageDistanceToNext;
    internal static float Radius = 5f;
    internal static float Strength = 0.25f;
    internal static float Rotation;
    internal static float Spacing = 0.1f;
    internal static float TargetHeight;
    internal static bool SampleHeight = true;
    private TerrainBrush _strokeBrush;
    private bool _reverse;
    private Terrain? _terrain;
    private TerrainData? _data;
    private readonly Dictionary<(int X, int Z), (float Height, float[] Weights)> _before = [];
    private sealed class TileStroke(Terrain terrain)
    {
        public Terrain Terrain = terrain;
        public TerrainData Data = terrain.Data!;
        public readonly Dictionary<(int X, int Z), (float Height, float[] Weights)> Before = [];
        public bool Resized;
    }
    private readonly Dictionary<Terrain, TileStroke> _tileStrokes = [];
    private readonly List<(int X, int Z, float Height, float Paint)> _stampChanges = [];
    private readonly List<StampUpdate> _stampUpdates = [];

    private readonly record struct StampUpdate(TerrainData Data, int X, int Z, float[,]? Heights, float[,,]? Weights)
    {
        public void Apply()
        {
            if (Heights is not null) Data.SetHeights(X, Z, Heights);
            if (Weights is not null) Data.SetAlphamaps(X, Z, Weights);
        }
    }
    private Vector3 _last;
    private float _flatten;
    private bool _dragging;
    private bool _painting;
    private bool _paintStrokeResized;
    private TerrainBrushMask? _customMask;
    private AssetReference _loadedBrush;
    private (long Length, long LastWriteTicks)? _brushStamp;
    private TerrainBrushMask? _mask;
    private long _maskCheckTime;
    private bool _maskFailed;

    private TerrainBrushMask? ResolveMask()
    {
        if (Preset != TerrainBrushPreset.Texture)
            return Preset == TerrainBrushPreset.Hard ? TerrainBrushMask.Hard : TerrainBrushMask.Soft;
        if (BrushTexture.IsEmpty)
            return null;
        long now = Environment.TickCount64;
        if (_loadedBrush == BrushTexture && now - _maskCheckTime < 500)
            return _maskFailed ? null : _customMask;
        _maskCheckTime = now;
        try
        {
            var stamp = VirtualFileSystem.TryGetStamp(context.Materials.ResolvePath(BrushTexture));
            if (_customMask is null || _loadedBrush != BrushTexture || _brushStamp != stamp)
                _customMask = TerrainBrushMask.Load(context, BrushTexture);
            _loadedBrush = BrushTexture;
            _brushStamp = stamp;
            _maskFailed = false;
            return _customMask;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _loadedBrush = BrushTexture;
            _maskFailed = true;
            context.Error = $"Brush texture: {exception.Message}";
            return null;
        }
    }

    internal bool Update(Terrain? terrain, SceneHandles handles, bool hovered, bool clicked, bool down, bool cancel, bool shift = false)
    {
        _reverse = shift;
        if (_dragging && (Brush == TerrainBrush.Foliage) != (_foliageStroke is not null))
            Cancel();
        _strokeBrush = shift && Brush is TerrainBrush.Smooth or TerrainBrush.Flatten ? TerrainBrush.Smooth : Brush;
        bool enabled = Enabled && !context.Document.IsPlaying && terrain is { IsActiveInHierarchy: true, Data: not null }
            && !terrain.HeightDataAsset.IsEmpty && !(terrain.AutoTextureByHeight && Brush == TerrainBrush.Paint);
        if (_terrain is not null && (!enabled || !ReferenceEquals(_terrain, terrain) || !ReferenceEquals(_data, terrain!.Data)))
            Cancel();
        if (terrain is not null)
        {
            terrain.BrushPreview = enabled && hovered;
            terrain.BrushRadius = Radius;
            terrain.BrushSquare = Preset == TerrainBrushPreset.Texture;
            terrain.BrushRotation = Rotation;
        }
        if (!enabled || terrain is null)
            return false;
        if (cancel)
        {
            bool consumed = _dragging;
            Cancel();
            return consumed;
        }
        _mask = ResolveMask();
        bool hit = terrain.Raycast(handles.RayOrigin, handles.RayDirection, out Vector3 point);
        Terrain previewTerrain = terrain;
        if (Brush == TerrainBrush.Foliage && hovered)
        {
            float nearest = hit ? (point - handles.RayOrigin).Length : float.PositiveInfinity;
            foreach (Terrain tile in terrain.ConnectedTiles())
            {
                if (tile == terrain || !tile.Raycast(handles.RayOrigin, handles.RayDirection, out Vector3 candidate))
                    continue;
                float distance = (candidate - handles.RayOrigin).Length;
                if (distance >= nearest)
                    continue;
                nearest = distance;
                point = candidate;
                previewTerrain = tile;
                hit = true;
            }
        }
        terrain.BrushPreview = false;
        if (hovered && hit && _mask is not null)
            DrawPreview(previewTerrain, handles, point, _mask);
        if (clicked && hovered && hit && !_dragging)
        {
            AssetReference targetMaterial = terrain.GetLayerMaterial(PaintLayer);
            if (Brush == TerrainBrush.Paint && PaintLayer != 0 && targetMaterial.IsEmpty)
            {
                context.Error = "Assign a material to the selected terrain layer first.";
                return true;
            }
            if (Brush == TerrainBrush.Foliage)
            {
                if (terrain.Data!.GetFoliagePrototype(FoliagePrototype) is not { Source.IsEmpty: false } prototype)
                {
                    context.Error = "Assign an asset to the selected foliage prototype first.";
                    return true;
                }
                _foliageStroke = new TerrainFoliageStroke(prototype);
            }
            _terrain = terrain;
            terrain.IsEditing = true;
            _data = terrain.Data;
            _painting = _strokeBrush == TerrainBrush.Paint;
            _paintStrokeResized = false;
            _before.Clear();
            _tileStrokes.Clear();
            _dragging = true;
            _last = point;
            _foliageDistanceToNext = MathF.Max(Radius * 2f * Spacing, 0.01f);
            Vector3 local = Vector3.TransformPoint(point, terrain.Transform.WorldMatrix.Invert());
            _flatten = (SampleHeight ? local.Y : TargetHeight) / MathF.Max(MathF.Abs(terrain.HeightScale), 1e-6f);
            Stamp(point);
        }
        else if (_dragging && down && hovered && hit)
        {
            Vector3 delta = point - _last;
            float distance = delta.Length;
            float step = MathF.Max(Radius * 2f * Spacing, 0.01f);
            if (_foliageStroke is not null)
            {
                float offset = _foliageDistanceToNext;
                if (distance > 1e-5f)
                {
                    Vector3 direction = delta / distance;
                    for (int i = 0; offset <= distance && i < 1024 && _dragging; i++, offset += step)
                        Stamp(_last + direction * offset);
                    _foliageDistanceToNext = offset > distance ? offset - distance : step;
                    _last = point;
                }
            }
            else if (distance > 1e-5f)
            {
                Vector3 direction = delta / distance;
                int count = Math.Min(Math.Max((int)MathF.Ceiling(distance / step), 1), 1024);
                for (int i = 1; i <= count && _dragging; i++)
                    Stamp(_last + direction * (MathF.Min(i * step, distance)));
                _last = point;
            }
            else
                Stamp(point);
        }
        if (_dragging && !down)
        {
            Commit();
            return true;
        }
        return _dragging || clicked && hovered && hit;
    }

    internal void Cancel()
    {
        if (_terrain is not null)
        {
            _terrain.BrushPreview = false;
            _terrain.IsEditing = false;
        }
        _foliageStroke?.Cancel();
        _foliageStroke = null;
        if (_data is not null)
            ApplyValues(_data, _before, _painting);
        foreach (TileStroke stroke in _tileStrokes.Values)
        {
            ApplyValues(stroke.Data, stroke.Before, _painting);
            stroke.Terrain.IsEditing = false;
        }
        _tileStrokes.Clear();
        _before.Clear();
        _dragging = false;
        _terrain = null;
        _data = null;
    }

    private void Stamp(Vector3 world)
    {
        Terrain selected = _terrain!;
        _stampUpdates.Clear();
        Terrain[] targets = selected.ConnectedTiles().Where(terrain => terrain.DistanceTo(world) <= MathF.Max(Radius, 0.01f) * 1.414214f).ToArray();
        foreach (Terrain terrain in targets)
        {
            if (terrain.Data is null && !terrain.HeightDataAsset.IsEmpty)
            {
                try
                {
                    using Stream stream = VirtualFileSystem.OpenRead(context.Materials.ResolvePath(terrain.HeightDataAsset));
                    terrain.LoadData(stream);
                }
                catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
                {
                    context.Error = exception.Message;
                    Cancel();
                    return;
                }
            }
        }
        foreach (Terrain terrain in targets)
        {
            if (terrain.Data is null || terrain.HeightDataAsset.IsEmpty)
                continue;
            if (_foliageStroke is { } foliage)
            {
                if (_mask is { } mask)
                    foliage.Stamp(terrain, world, mask, Preset == TerrainBrushPreset.Texture, Radius, Rotation,
                        Math.Clamp(Strength, 0f, 1f) * (_reverse ? -1f : 1f));
                continue;
            }
            if (terrain == selected)
                StampTile(terrain, _before, ref _paintStrokeResized, world, _stampUpdates);
            else
            {
                if (!_tileStrokes.TryGetValue(terrain, out TileStroke? stroke))
                    _tileStrokes.Add(terrain, stroke = new TileStroke(terrain));
                terrain.IsEditing = true;
                StampTile(terrain, stroke.Before, ref stroke.Resized, world, _stampUpdates);
            }
        }
        foreach (StampUpdate update in _stampUpdates)
            update.Apply();
        _stampUpdates.Clear();
    }

    private void StampTile(Terrain terrain, Dictionary<(int X, int Z), (float Height, float[] Weights)> before, ref bool resized, Vector3 world, List<StampUpdate> updates)
    {
        TerrainData data = terrain.Data!;
        if (_painting && !resized)
        {
            int resolution = terrain.WeightMapResolution;
            data.ResizeAlphamaps(resolution, resolution);
            resized = true;
        }
        Vector3 local = Vector3.TransformPoint(world, terrain.Transform.WorldMatrix.Invert());
        int sampleWidth = _painting ? data.AlphamapWidth : data.Width;
        int sampleDepth = _painting ? data.AlphamapDepth : data.Depth;
        float sx = terrain.SizeX / (sampleWidth - 1);
        float sz = terrain.SizeZ / (sampleDepth - 1);
        float radius = MathF.Max(Radius, 0.01f);
        if (_mask is not { } mask)
            return;
        float scaleX = MathF.Max(Vector3.TransformDirection(Vector3.UnitX, terrain.Transform.WorldMatrix).Length, 1e-6f);
        float scaleZ = MathF.Max(Vector3.TransformDirection(Vector3.UnitZ, terrain.Transform.WorldMatrix).Length, 1e-6f);
        float extent = Preset == TerrainBrushPreset.Texture ? radius * 1.414214f : radius;
        int minX = Math.Clamp((int)MathF.Floor((local.X - extent / scaleX) / sx), 0, sampleWidth - 1);
        int maxX = Math.Clamp((int)MathF.Ceiling((local.X + extent / scaleX) / sx), 0, sampleWidth - 1);
        int minZ = Math.Clamp((int)MathF.Floor((local.Z - extent / scaleZ) / sz), 0, sampleDepth - 1);
        int maxZ = Math.Clamp((int)MathF.Ceiling((local.Z + extent / scaleZ) / sz), 0, sampleDepth - 1);
        float radians = Rotation * (MathF.PI / 180f);
        float cosine = MathF.Cos(radians);
        float sine = MathF.Sin(radians);
        float heightStep = 1f / MathF.Max(MathF.Abs(terrain.HeightScale), 1e-6f);
        float flatten = _flatten;
        if (terrain != _terrain)
        {
            Vector3 planePoint = Vector3.TransformPoint(new Vector3(0, _flatten * _terrain!.HeightScale, 0), _terrain.Transform.WorldMatrix);
            flatten = Vector3.TransformPoint(planePoint, terrain.Transform.WorldMatrix.Invert()).Y * heightStep;
        }
        _stampChanges.Clear();
        var changes = _stampChanges;
        int layer = Math.Clamp(PaintLayer, 0, data.WeightLayerCount - 1);
        float direction = _reverse ? -1f : 1f;
        float strength = Math.Clamp(Strength, 0f, 1f);
        int stampWidth = maxX - minX + 1;
        float[]? averages = _strokeBrush == TerrainBrush.Smooth && strength > 0f
            ? context.TerrainRenderer?.AverageTerrainBrush(terrain, minX, minZ, stampWidth, maxZ - minZ + 1) : null;
        for (int z = minZ; z <= maxZ; z++)
        for (int x = minX; x <= maxX; x++)
        {
            float dx = (x * sx - local.X) * scaleX / radius;
            float dz = (z * sz - local.Z) * scaleZ / radius;
            float u = (dx * cosine + dz * sine) * 0.5f + 0.5f;
            float v = (-dx * sine + dz * cosine) * 0.5f + 0.5f;
            float weight = strength * mask.Sample(u, v);
            if (weight <= 0f)
                continue;
            float height = _painting ? 0f : data.GetHeight(x, z);
            float paint = _painting ? data.GetLayerWeight(x, z, layer) : 0f;
            float target = _strokeBrush switch
            {
                TerrainBrush.Raise => height + weight * heightStep * direction,
                TerrainBrush.Flatten => float.Lerp(height, flatten, weight),
                TerrainBrush.Smooth => float.Lerp(height, averages?[(z - minZ) * stampWidth + x - minX] ?? Average(terrain, x, z), weight),
                _ => height,
            };
            float nextPaint = _strokeBrush == TerrainBrush.Paint ? Math.Clamp(paint + weight * direction, 0f, 1f) : paint;
            if (target != height || nextPaint != paint)
                changes.Add((x, z, target, nextPaint));
        }
        if (changes.Count == 0)
            return;
        float[,]? heights = _strokeBrush == TerrainBrush.Paint ? null
            : data.GetHeights(minX, minZ, maxX - minX + 1, maxZ - minZ + 1);
        float[,,]? weights = _strokeBrush == TerrainBrush.Paint
            ? data.GetAlphamaps(minX, minZ, maxX - minX + 1, maxZ - minZ + 1) : null;
        foreach (var change in changes)
        {
            if (!before.ContainsKey((change.X, change.Z)))
                before.Add((change.X, change.Z), CaptureValue(data, change.X, change.Z, _painting));
            if (heights is not null)
                heights[change.Z - minZ, change.X - minX] = change.Height;
            if (weights is null)
                continue;
            int x = change.X - minX;
            int z = change.Z - minZ;
            double otherTotal = 0;
            for (int i = 0; i < data.WeightLayerCount; i++)
                if (i != layer)
                    otherTotal += weights[z, x, i];
            float remainder = 1f - change.Paint;
            for (int i = 0; i < data.WeightLayerCount; i++)
                if (i != layer)
                    weights[z, x, i] = otherTotal > 0 ? (float)(weights[z, x, i] / otherTotal * remainder)
                        : i == (layer == 0 ? 1 : 0) ? remainder : 0f;
            weights[z, x, layer] = change.Paint;
        }
        updates.Add(new StampUpdate(data, minX, minZ, heights, weights));
    }

    private static float[] GetWeights(TerrainData data, int x, int z)
    {
        float[] weights = new float[data.WeightLayerCount];
        for (int layer = 0; layer < weights.Length; layer++)
            weights[layer] = data.GetLayerWeight(x, z, layer);
        return weights;
    }

    private static (float Height, float[] Weights) CaptureValue(TerrainData data, int x, int z, bool painting) =>
        painting ? (0f, GetWeights(data, x, z)) : (data.GetHeight(x, z), []);

    private static void ApplyValues(TerrainData data,
        Dictionary<(int X, int Z), (float Height, float[] Weights)> values, bool painting)
    {
        foreach (var group in values.GroupBy(pair => (pair.Key.X / 64, pair.Key.Z / 64)))
        {
            int minX = group.Min(pair => pair.Key.X);
            int minZ = group.Min(pair => pair.Key.Z);
            int width = group.Max(pair => pair.Key.X) - minX + 1;
            int depth = group.Max(pair => pair.Key.Z) - minZ + 1;
            float[,]? heights = painting ? null : data.GetHeights(minX, minZ, width, depth);
            float[,,]? weights = painting ? data.GetAlphamaps(minX, minZ, width, depth) : null;
            foreach (var (position, value) in group)
            {
                int x = position.X - minX;
                int z = position.Z - minZ;
                if (heights is not null)
                    heights[z, x] = value.Height;
                if (weights is not null)
                    for (int layer = 0; layer < weights.GetLength(2); layer++)
                        weights[z, x, layer] = layer < value.Weights.Length ? value.Weights[layer] : 0f;
            }
            if (heights is not null)
                data.SetHeights(minX, minZ, heights);
            if (weights is not null)
                data.SetAlphamaps(minX, minZ, weights);
        }
    }

    private static void DrawPreview(Terrain terrain, SceneHandles handles, Vector3 world, TerrainBrushMask mask)
    {
        TerrainData data = terrain.Data!;
        Matrix4x4 matrix = terrain.Transform.WorldMatrix;
        Vector3 local = Vector3.TransformPoint(world, matrix.Invert());
        float scaleX = MathF.Max(Vector3.TransformDirection(Vector3.UnitX, matrix).Length, 1e-6f);
        float scaleZ = MathF.Max(Vector3.TransformDirection(Vector3.UnitZ, matrix).Length, 1e-6f);
        float radius = MathF.Max(Radius, 0.01f);
        float extent = Preset == TerrainBrushPreset.Texture ? radius * 1.414214f : radius;
        float minX = MathF.Max(0f, local.X - extent / scaleX);
        float maxX = MathF.Min(terrain.SizeX, local.X + extent / scaleX);
        float minZ = MathF.Max(0f, local.Z - extent / scaleZ);
        float maxZ = MathF.Min(terrain.SizeZ, local.Z + extent / scaleZ);
        const int segments = 20;
        Span<Vector3> positions = stackalloc Vector3[(segments + 1) * (segments + 1)];
        Span<Color> colors = stackalloc Color[(segments + 1) * (segments + 1)];
        float radians = Rotation * (MathF.PI / 180f);
        float cosine = MathF.Cos(radians);
        float sine = MathF.Sin(radians);
        for (int z = 0; z <= segments; z++)
        for (int x = 0; x <= segments; x++)
        {
            float px = float.Lerp(minX, maxX, (float)x / segments);
            float pz = float.Lerp(minZ, maxZ, (float)z / segments);
            float dx = (px - local.X) * scaleX / radius;
            float dz = (pz - local.Z) * scaleZ / radius;
            float weight = mask.Sample((dx * cosine + dz * sine) * 0.5f + 0.5f,
                (-dx * sine + dz * cosine) * 0.5f + 0.5f) * Math.Clamp(Strength, 0f, 1f);
            int index = z * (segments + 1) + x;
            positions[index] = Vector3.TransformPoint(new(px, data.SampleTriangleHeight(px / terrain.SizeX, pz / terrain.SizeZ) * terrain.HeightScale + 0.01f, pz), matrix);
            colors[index] = new(0.65f, 0.85f, 1f, weight * 0.65f);
        }
        bool previousDepth = handles.DepthTest;
        Color previousColor = handles.Color;
        handles.DepthTest = true;
        for (int z = 0; z < segments; z++)
        for (int x = 0; x < segments; x++)
        {
            int a = z * (segments + 1) + x;
            int b = a + 1;
            int c = a + segments + 1;
            int d = c + 1;
            if (colors[a].A + colors[b].A + colors[c].A + colors[d].A <= 0f)
                continue;
            handles.FilledTriangle(positions[a], positions[c], positions[b], colors[a], colors[c], colors[b]);
            handles.FilledTriangle(positions[b], positions[c], positions[d], colors[b], colors[c], colors[d]);
        }
        handles.Color = new(0.7f, 0.9f, 1f, 0.7f);
        const int outline = 48;
        Vector3? previous = null;
        for (int i = 0; i <= outline; i++)
        {
            float x;
            float z;
            if (Preset == TerrainBrushPreset.Texture)
            {
                float t = (float)i / outline * 4f;
                x = t < 1f ? float.Lerp(-1f, 1f, t) : t < 2f ? 1f : t < 3f ? float.Lerp(1f, -1f, t - 2f) : -1f;
                z = t < 1f ? -1f : t < 2f ? float.Lerp(-1f, 1f, t - 1f) : t < 3f ? 1f : float.Lerp(1f, -1f, t - 3f);
            }
            else
            {
                (z, x) = MathF.SinCos(i * MathF.Tau / outline);
            }
            float px = local.X + (x * cosine - z * sine) * radius / scaleX;
            float pz = local.Z + (x * sine + z * cosine) * radius / scaleZ;
            if (px < 0f || px > terrain.SizeX || pz < 0f || pz > terrain.SizeZ)
            {
                previous = null;
                continue;
            }
            Vector3 point = Vector3.TransformPoint(new(px, data.SampleTriangleHeight(px / terrain.SizeX, pz / terrain.SizeZ) * terrain.HeightScale + 0.015f, pz), matrix);
            if (previous is { } start)
                handles.Line(start, point, 1f);
            previous = point;
        }
        handles.Color = previousColor;
        handles.DepthTest = previousDepth;
    }

    private static float Average(Terrain terrain, int x, int z)
    {
        float sum = 0f;
        int count = 0;
        for (int dz = -1; dz <= 1; dz++)
        for (int dx = -1; dx <= 1; dx++)
        {
            sum += terrain.SampleHeightWithNeighbors(x + dx, z + dz);
            count++;
        }
        return sum / count;
    }

    private void Commit()
    {
        if (_foliageStroke is { } foliage)
        {
            try
            {
                if (foliage.CreateCommand(tile => context.Materials.ResolvePath(tile.HeightDataAsset)) is { } command)
                    context.Document.Execute(command, false);
                foliage.Finish();
                _foliageStroke = null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                context.Error = exception.Message;
                Cancel();
                return;
            }
        }
        if (_terrain is not null && _data is not null && (_before.Count != 0 || _tileStrokes.Values.Any(stroke => stroke.Before.Count != 0)))
        {
            var after = _before.Keys.ToDictionary(key => key, key => CaptureValue(_data, key.X, key.Z, _painting));
            try
            {
                List<IEditorCommand> strokes = [];
                if (_before.Count != 0)
                {
                    string path = context.Materials.ResolvePath(_terrain.HeightDataAsset);
                    strokes.Add(new Stroke(_data, path, new(_before), after, _painting, _terrain));
                }
                foreach (TileStroke tile in _tileStrokes.Values.Where(tile => tile.Before.Count != 0))
                {
                    var tileAfter = tile.Before.Keys.ToDictionary(key => key, key => CaptureValue(tile.Data, key.X, key.Z, _painting));
                    strokes.Add(new Stroke(tile.Data, context.Materials.ResolvePath(tile.Terrain.HeightDataAsset), new(tile.Before), tileAfter, _painting, tile.Terrain));
                }
                context.Document.Execute(new TileCommand(strokes), false);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
            {
                context.Error = exception.Message;
                Cancel();
                return;
            }
        }
        foreach (TileStroke tile in _tileStrokes.Values)
            tile.Terrain.IsEditing = false;
        _tileStrokes.Clear();
        _before.Clear();
        _dragging = false;
        if (_terrain is not null)
            _terrain.IsEditing = false;
        _terrain = null;
        _data = null;
    }

    private sealed class TileCommand(List<IEditorCommand> strokes) : IEditorCommand
    {
        public string Name => "Terrain stroke";
        public void Execute()
        {
            int applied = 0;
            try
            {
                foreach (IEditorCommand stroke in strokes)
                {
                    stroke.Execute();
                    applied++;
                }
            }
            catch
            {
                for (int i = applied - 1; i >= 0; i--) strokes[i].Undo();
                throw;
            }
        }
        public void Undo()
        {
            for (int i = strokes.Count - 1; i >= 0; i--) strokes[i].Undo();
        }
    }

    private sealed class Stroke(TerrainData data, string path,
        Dictionary<(int X, int Z), (float Height, float[] Weights)> before,
        Dictionary<(int X, int Z), (float Height, float[] Weights)> after, bool painting, Terrain? terrain = null) : IEditorCommand
    {
        private readonly int _alphamapWidth = data.AlphamapWidth;
        private readonly int _alphamapDepth = data.AlphamapDepth;

        public string Name => "Terrain stroke";
        public void Execute() => Apply(after);
        public void Undo() => Apply(before);

        private void Apply(Dictionary<(int X, int Z), (float Height, float[] Weights)> values)
        {
            if (terrain is not null)
                terrain.Data = data;
            if (painting)
                data.ResizeAlphamaps(_alphamapWidth, _alphamapDepth);
            ApplyValues(data, values, painting);
            data.SaveFile(path);
        }
    }
}
