using Engine.Mathematics;
using Engine.Scene;
using Engine.Scripting;

[InspectorTooltip("Turns the object so that its front side always points at the camera.")]
public sealed class Billboard : ScriptBehaviour
{
    [InspectorTooltip("Camera object to face; drag it from the Hierarchy.")]
    public EntityReference Camera { get; set; }

    public override void OnUpdate()
    {
        if (Scene.FindById(Camera.Id) is not { } camera)
            return;
        Transform.Rotation = Quaternion.LookRotation(Transform.Position - camera.Transform.Position, Vector3.Up);
    }
}
