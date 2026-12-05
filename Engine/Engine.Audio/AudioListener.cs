using Engine.Scene;

namespace Engine.Audio;

[InspectorTooltip("Receives positional audio. Position and orientation follow this object transform. Without an active listener the first scene camera is used.")]
[InspectorCategory("Audio", Order = 50)]
public sealed class AudioListener : Component
{
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Listener volume multiplier.")]
    public float Volume { get; set; } = 1f;
}
