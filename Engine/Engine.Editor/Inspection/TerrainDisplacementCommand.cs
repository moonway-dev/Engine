using Engine.Assets;
using Engine.Editor.Commands;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Editor.Inspection;

internal sealed class TerrainDisplacementCommand : IEditorCommand
{
    private readonly Terrain _terrain;
    private readonly TerrainData _data;
    private readonly string _path;
    private readonly float[,] _before, _after;
    public string Name => "Apply terrain displacement";

    public TerrainDisplacementCommand(EditorContext context, Terrain terrain)
    {
        _terrain = terrain;
        _data = terrain.Data ?? throw new InvalidOperationException("Terrain data is not loaded.");
        _path = context.Materials.ResolvePath(terrain.HeightDataAsset);
        _before = _data.GetHeights(0, 0, _data.Width, _data.Depth);
        _after = (float[,])_before.Clone();
        List<(int Layer, ImageData Image, Vector2 Scale, Vector2 Offset)> sources = [];
        for (int layer = 0; layer < _data.WeightLayerCount; layer++)
        {
            var reference = terrain.GetLayerMaterial(layer);
            if (reference.IsEmpty) continue;
            MaterialProperties material = context.Materials.Resolve(reference).Properties;
            if (material.HeightTexture.IsEmpty) continue;
            sources.Add((layer, ImageLoader.Load(context.Materials.ResolvePath(material.HeightTexture)), material.UvScale, material.UvOffset));
        }
        if (sources.Count == 0) throw new InvalidOperationException("Terrain layers have no height textures.");
        float scale = terrain.DisplacementScale / MathF.Max(MathF.Abs(terrain.HeightScale), 1e-6f);
        for (int z = 0; z < _data.Depth; z++)
        for (int x = 0; x < _data.Width; x++)
        {
            float u = (float)x / (_data.Width - 1), v = (float)z / (_data.Depth - 1);
            float displacement = 0;
            foreach (var source in sources)
            {
                float weight = _data.SampleLayerWeight(u, v, source.Layer);
                displacement += weight * (Sample(source.Image, u * terrain.SizeX * source.Scale.X + source.Offset.X,
                    v * terrain.SizeZ * source.Scale.Y + source.Offset.Y) - 0.5f);
            }
            _after[z, x] += displacement * scale;
        }
    }

    private static float Sample(ImageData image, float u, float v)
    {
        float px = (u - MathF.Floor(u)) * image.Width - 0.5f, py = (v - MathF.Floor(v)) * image.Height - 0.5f;
        int x = (int)MathF.Floor(px), y = (int)MathF.Floor(py);
        float Read(int column, int row) => image.Pixels[(((row % image.Height + image.Height) % image.Height) * image.Width
            + (column % image.Width + image.Width) % image.Width) * image.Channels] / 255f;
        return float.Lerp(float.Lerp(Read(x, y), Read(x + 1, y), px - x), float.Lerp(Read(x, y + 1), Read(x + 1, y + 1), px - x), py - y);
    }

    public void Execute() => Apply(_after, _before);
    public void Undo() => Apply(_before, _after);
    private void Apply(float[,] heights, float[,] rollback)
    {
        _terrain.Data = _data;
        _data.SetHeights(0, 0, heights);
        try { _data.SaveFile(_path); }
        catch { _data.SetHeights(0, 0, rollback); throw; }
    }
}
