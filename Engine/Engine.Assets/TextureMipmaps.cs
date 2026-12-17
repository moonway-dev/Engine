namespace Engine.Assets;

internal static class TextureMipmaps
{
    private static readonly float[] SrgbToLinear = Enumerable.Range(0, 256).Select(value =>
    {
        float c = value / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }).ToArray();
    private static readonly byte[] LinearToSrgb = Enumerable.Range(0, 65536).Select(value =>
    {
        float c = value / 65535f;
        float encoded = c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(encoded * 255f), 0, 255);
    }).ToArray();

    public static byte[][] Create(byte[] pixels, int width, int height, bool srgb)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid RGBA image dimensions.", nameof(pixels));
        List<byte[]> levels = [pixels];
        while (width > 1 || height > 1)
        {
            int nextWidth = Math.Max(1, width / 2);
            int nextHeight = Math.Max(1, height / 2);
            byte[] next = new byte[checked(nextWidth * nextHeight * 4)];
            for (int y = 0; y < nextHeight; y++)
            for (int x = 0; x < nextWidth; x++)
            {
                int x0 = x * width / nextWidth;
                int x1 = (x + 1) * width / nextWidth;
                int y0 = y * height / nextHeight;
                int y1 = (y + 1) * height / nextHeight;
                int samples = (x1 - x0) * (y1 - y0);
                int destination = (y * nextWidth + x) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    float sum = 0f;
                    for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        byte value = pixels[(sy * width + sx) * 4 + channel];
                        sum += srgb && channel < 3 ? SrgbToLinear[value] : value / 255f;
                    }
                    float average = sum / samples;
                    next[destination + channel] = srgb && channel < 3
                        ? LinearToSrgb[Math.Clamp((int)MathF.Round(average * 65535f), 0, 65535)]
                        : (byte)Math.Clamp((int)MathF.Round(average * 255f), 0, 255);
                }
            }
            levels.Add(next);
            pixels = next;
            width = nextWidth;
            height = nextHeight;
        }
        return levels.ToArray();
    }
}
