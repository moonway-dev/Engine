namespace Engine.RHI;

public static class TextureCopyValidation
{
    public static void Validate(ITexture source, uint sourceMip, uint sourceLayer, ITexture destination, uint destinationMip, uint destinationLayer)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (sourceMip >= source.MipLevels || destinationMip >= destination.MipLevels)
            throw new ArgumentOutOfRangeException(nameof(sourceMip));
        if (sourceLayer >= source.ArrayLayers || destinationLayer >= destination.ArrayLayers)
            throw new ArgumentOutOfRangeException(nameof(sourceLayer));
        if (source.Dimension == TextureDimension.Texture3D || destination.Dimension == TextureDimension.Texture3D
            || source.Format != destination.Format
            || Math.Max(1u, source.Width >> (int)sourceMip) != Math.Max(1u, destination.Width >> (int)destinationMip)
            || Math.Max(1u, source.Height >> (int)sourceMip) != Math.Max(1u, destination.Height >> (int)destinationMip))
            throw new ArgumentException("Texture copies require matching two-dimensional subresources.");
        if (ReferenceEquals(source, destination) && sourceMip == destinationMip && sourceLayer == destinationLayer)
            throw new ArgumentException("Source and destination subresources must differ.");
    }
}
