using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

[InspectorCategory("Rendering", Order = 30)]
[InspectorTooltip("Draws an unlit textured quad in the object's local XY plane.")]
public sealed class SpriteRenderer : Component
{
    [InspectorGroup("Sprite")]
    [InspectorAssetDrop("Texture")]
    public AssetReference Texture { get; set; }

    [InspectorGroup("Sprite")]
    [InspectorColor]
    public Vector4 Tint { get; set; } = new(1f, 1f, 1f, 1f);

    [InspectorGroup("Sprite")]
    [InspectorTooltip("Width and height in local units.")]
    public Vector2 Size { get; set; } = new(1f, 1f);

    [InspectorGroup("Sprite")]
    [InspectorTooltip("Normalized anchor, measured from the top-left of the quad.")]
    public Vector2 Pivot { get; set; } = new(0.5f, 0.5f);

    [InspectorGroup("Sprite")]
    public bool FlipX { get; set; }

    [InspectorGroup("Sprite")]
    public bool FlipY { get; set; }
}
