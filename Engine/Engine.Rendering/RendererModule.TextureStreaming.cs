using Engine.Mathematics;
using Engine.RHI;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly Dictionary<ITexture, float> _texturePixelDemands = [];

    private void RecordTextureDemand(ITexture texture, float pixels)
    {
        if (!_texturePixelDemands.TryGetValue(texture, out float previous) || pixels > previous)
            _texturePixelDemands[texture] = pixels;
    }

    private void RequestRayTextureResidency(RenderItem item)
    {
        if (TextureResidencyRequested is null)
            return;
        if (item.TerrainMaterials is { } terrain)
        {
            foreach (ITexture texture in terrain.SourceTextures)
                RecordTextureDemand(texture, 128);
            return;
        }
        for (int slot = 0; slot < 7; slot++)
            if (item.Material.GetTexture((MaterialTextureSlot)slot) is { } texture)
                RecordTextureDemand(texture, 128);
    }

    private void RequestVisibleTextureResidency(RenderItem item, Camera camera, Size2D extent)
    {
        if (TextureResidencyRequested is null)
            return;
        float scale = AdaptiveDetail.MaximumScale(item.ModelMatrix);
        Vector3 center = Vector3.TransformPoint((item.Mesh.BoundsMin + item.Mesh.BoundsMax) * 0.5f, item.ModelMatrix);
        float radius = (item.Mesh.BoundsMax - item.Mesh.BoundsMin).Length * 0.5f * scale;
        float pixelsPerUnit = AdaptiveDetail.ProjectedError(1, AdaptiveDetail.PixelsPerUnit(camera, extent),
            center, radius, camera.Position, camera.Forward, camera.NearPlane);
        if (item.TerrainMaterials is { } terrain)
        {
            float pixels = pixelsPerUnit * scale * terrain.MaximumTextureSpan;
            foreach (ITexture texture in terrain.SourceTextures)
                RecordTextureDemand(texture, pixels);
            return;
        }
        float tiles = MathF.Max(MathF.Max(MathF.Abs(item.Material.UvScale.X), MathF.Abs(item.Material.UvScale.Y)), 0.0001f);
        float extentPixels = pixelsPerUnit * radius * 2 / tiles;
        for (int slot = 0; slot < 7; slot++)
            if (item.Material.GetTexture((MaterialTextureSlot)slot) is { } texture)
                RecordTextureDemand(texture, extentPixels);
    }
}
