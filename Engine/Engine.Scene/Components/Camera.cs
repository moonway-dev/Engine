using Engine.Mathematics;

namespace Engine.Scene;

[InspectorTooltip("Perspective camera used by the Game view and rendering.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed class Camera : Component
{
    private float _fieldOfView = 60f;
    private float _nearPlane = 0.1f;
    private float _farPlane = 500f;

    [InspectorTooltip("Vertical field of view in degrees. Smaller values zoom in, larger values show more of the scene.")]
    [InspectorRange(10f, 120f)]
    public float FieldOfView
    {
        get => _fieldOfView;
        set
        {
            if (_fieldOfView == value)
                return;
            _fieldOfView = value;
            NotifyComponentChanged();
        }
    }

    [InspectorTooltip("Distance to the near clipping plane. Objects closer than this are not rendered.")]
    [InspectorRange(0.01f, 10f)]
    public float NearPlane
    {
        get => _nearPlane;
        set
        {
            if (_nearPlane == value)
                return;
            _nearPlane = value;
            NotifyComponentChanged();
        }
    }

    [InspectorTooltip("Distance to the far clipping plane. Objects farther than this are not rendered.")]
    [InspectorRange(1f, 2000f)]
    public float FarPlane
    {
        get => _farPlane;
        set
        {
            if (_farPlane == value)
                return;
            _farPlane = value;
            NotifyComponentChanged();
        }
    }

    [SceneIgnore]
    [InspectorHidden]
    public float FieldOfViewY
    {
        get => FieldOfView * MathUtil.DegToRad;
        set => FieldOfView = value / MathUtil.DegToRad;
    }
}

public enum LightKind
{
    Directional,
    Point,
    Spot,
}

[InspectorTooltip("Scene light. Directional lights light the whole scene, point lights light around their position.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed class Light : Component
{
    private LightKind _kind = LightKind.Directional;
    private Vector3 _color = new(1f, 1f, 1f);
    private float _intensity = 1f;
    private float _range = 20f;
    private float _innerConeAngle = 20f;
    private float _outerConeAngle = 30f;

    [InspectorTooltip("Directional acts like the sun, Point emits light in all directions from the object position.")]
    public LightKind Kind { get => _kind; set { if (_kind != value) { _kind = value; NotifyComponentChanged(); } } }

    [InspectorTooltip("Light color.")]
    [InspectorColor]
    public Vector3 Color { get => _color; set { if (_color != value) { _color = value; NotifyComponentChanged(); } } }

    [InspectorTooltip("Light strength. Higher values make surfaces brighter.")]
    [InspectorRange(0f, 10f)]
    public float Intensity { get => _intensity; set { if (_intensity != value) { _intensity = value; NotifyComponentChanged(); } } }

    [InspectorTooltip("Point light reach in world units. Has no effect on directional lights.")]
    [InspectorRange(0f, 500f)]
    public float Range { get => _range; set { if (_range != value) { _range = value; NotifyComponentChanged(); } } }

    [InspectorRange(0f, 89f)]
    public float InnerConeAngle { get => _innerConeAngle; set { if (_innerConeAngle != value) { _innerConeAngle = value; NotifyComponentChanged(); } } }

    [InspectorRange(0f, 89f)]
    public float OuterConeAngle { get => _outerConeAngle; set { if (_outerConeAngle != value) { _outerConeAngle = value; NotifyComponentChanged(); } } }
}
