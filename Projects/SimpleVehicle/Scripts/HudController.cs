using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Engine.Scripting;

public sealed class HudController : ScriptBehaviour
{
    [InspectorTooltip("GameObject whose velocity drives the speedometer.")]
    public EntityReference Car;

    [InspectorTooltip("GameObject holding the UIDocument to update. Defaults to the document on the same object.")]
    public EntityReference Ui;

    private UIDocument? _document;
    private GameObject? _car;
    private float _fps = 60f;

    public override void OnStart()
    {
        _document = Ui.Resolve(Scene)?.GetComponent<UIDocument>()
            ?? Owner.GetComponent<UIDocument>()
            ?? Find("HUD")?.GetComponent<UIDocument>();
        _car = Car.Resolve(Scene);
        if (_document is null)
            Log("No UIDocument assigned or found.");
    }

    public override void OnUpdate()
    {
        if (_document is null)
            return;
        Vector3 velocity = _car is not null ? ScriptPhysics.GetLinearVelocity(_car) : Vector3.Zero;
        float speedKmh = velocity.Length * 3.6f;
        _document.SetText("SpeedValue", speedKmh < 0.5f ? "0" : ((int)MathF.Round(speedKmh)).ToString());
        float instant = ScriptTime.UnscaledDeltaTime > 0.0001f ? 1f / ScriptTime.UnscaledDeltaTime : _fps;
        _fps = MathUtil.Lerp(_fps, instant, MathUtil.Clamp(ScriptTime.UnscaledDeltaTime * 8f, 0f, 1f));
        _document.SetText("FpsValue", "FPS: " + ((int)MathF.Round(_fps)).ToString());
    }
}
