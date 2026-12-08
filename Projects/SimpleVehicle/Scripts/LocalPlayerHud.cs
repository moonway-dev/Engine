using System.Linq;
using Engine.Scene;
using Engine.Scripting;

public sealed class LocalPlayerHud : ScriptBehaviour
{
    public EntityReference Hud;

    public override void OnUpdate()
    {
        GameObject? hud = Hud.Resolve(Scene);
        if (hud is null)
            return;
        NetworkManager? manager = Scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>()).FirstOrDefault();
        NetworkIdentity? identity = Owner.GetComponent<NetworkIdentity>();
        hud.Active = manager is null || manager.Mode == NetworkMode.Offline ||
            (manager.Mode is NetworkMode.Host or NetworkMode.Client && manager.LocalPlayerId > 0 && identity?.OwnerId == manager.LocalPlayerId);
    }

    public override void OnDisable()
    {
        if (Hud.Resolve(Scene) is { } hud)
            hud.Active = false;
    }
}
