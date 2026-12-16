using Engine.Scene;

namespace Engine.Physics;

[InspectorCategory("Physics", Order = 40)]
[InspectorTooltip("Enables physics collision for the Terrain component on this object.")]
public sealed class TerrainCollider : Component
{
    [InspectorLayer]
    [InspectorTooltip("Physics layer index from Project Settings; the collision matrix decides which layers interact.")]
    public int PhysicsLayer { get; set; }
}
