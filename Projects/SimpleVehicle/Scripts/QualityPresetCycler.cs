using Engine.Platform;
using Engine.Scripting;

public sealed class QualityPresetCycler : ScriptBehaviour
{
    private int _index = -1;

    public override void OnUpdate()
    {
        if (Input.Modifiers != KeyModifiers.None || !Input.IsKeyPressed(KeyCode.P))
            return;

        _index = (_index + 1) % 3;
        ApplyPreset(_index);
    }

    private static void ApplyPreset(int index)
    {
        switch (index)
        {
            case 0:
                Quality.ApplyPreset(QualityPreset.Ultra);
                Quality.Antialiasing = QualityAntialiasing.SmaaT2x;
                Quality.RayTracingSamples = 8;
                break;
            case 1:
                Quality.RayTracingEnabled = false;
                Quality.RayTracingReflectionsEnabled = false;
                Quality.RayTracingAdaptiveQualityEnabled = false;
                Quality.ShadowMode = QualityShadowMode.Cascaded;
                Quality.GiMode = QualityGiMode.Off;
                Quality.Antialiasing = QualityAntialiasing.Smaa;
                break;
            default:
                Quality.RayTracingEnabled = false;
                Quality.RayTracingReflectionsEnabled = false;
                Quality.RayTracingAdaptiveQualityEnabled = false;
                Quality.ShadowMode = QualityShadowMode.Off;
                Quality.GiMode = QualityGiMode.Off;
                Quality.Antialiasing = QualityAntialiasing.Fxaa;
                break;
        }
    }
}
