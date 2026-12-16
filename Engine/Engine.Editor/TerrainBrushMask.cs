using Engine.Assets;
using Engine.Scene;

namespace Engine.Editor;

internal enum TerrainBrushPreset { Soft, Hard, Texture }

internal sealed class TerrainBrushMask
{
    private readonly float[] _pixels;
    private readonly int _width;
    private readonly int _height;

    private TerrainBrushMask(int width, int height, float[] pixels)
    {
        _width = width;
        _height = height;
        _pixels = pixels;
    }

    internal static TerrainBrushMask Soft { get; } = CreateDefault(false);
    internal static TerrainBrushMask Hard { get; } = CreateDefault(true);

    internal static TerrainBrushMask Load(EditorContext context, AssetReference reference)
    {
        ImageData image = ImageLoader.Load(context.Materials.ResolvePath(reference));
        float[] pixels = new float[checked(image.Width * image.Height)];
        for (int i = 0; i < pixels.Length; i++)
        {
            int offset = i * 4;
            float brightness = (image.Pixels[offset] * 0.2126f + image.Pixels[offset + 1] * 0.7152f
                + image.Pixels[offset + 2] * 0.0722f) / 255f;
            pixels[i] = brightness * image.Pixels[offset + 3] / 255f;
        }
        return new TerrainBrushMask(image.Width, image.Height, pixels);
    }

    internal float Sample(float u, float v, float rotation)
    {
        float radians = rotation * (MathF.PI / 180f);
        float cosine = MathF.Cos(radians);
        float sine = MathF.Sin(radians);
        float x = u - 0.5f;
        float y = v - 0.5f;
        return Sample(x * cosine + y * sine + 0.5f, -x * sine + y * cosine + 0.5f);
    }

    internal float Sample(float u, float v)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v) || u < 0f || u > 1f || v < 0f || v > 1f)
            return 0f;
        float x = u * (_width - 1);
        float y = v * (_height - 1);
        int x0 = (int)x;
        int y0 = (int)y;
        int x1 = Math.Min(x0 + 1, _width - 1);
        int y1 = Math.Min(y0 + 1, _height - 1);
        float top = float.Lerp(_pixels[y0 * _width + x0], _pixels[y0 * _width + x1], x - x0);
        float bottom = float.Lerp(_pixels[y1 * _width + x0], _pixels[y1 * _width + x1], x - x0);
        return float.Lerp(top, bottom, y - y0);
    }

    private static TerrainBrushMask CreateDefault(bool hard)
    {
        const int size = 64;
        float[] pixels = new float[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x + 0.5f) * 2f / size - 1f;
            float dy = (y + 0.5f) * 2f / size - 1f;
            float radius = MathF.Sqrt(dx * dx + dy * dy);
            pixels[y * size + x] = hard ? radius <= 1f ? 1f : 0f : Math.Clamp(1f - radius, 0f, 1f);
        }
        return new TerrainBrushMask(size, size, pixels);
    }
}
