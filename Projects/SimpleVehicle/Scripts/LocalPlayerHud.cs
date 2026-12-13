using System.Linq;
using Engine.Scene;
using Engine.Scripting;

public sealed class LocalPlayerHud : ScriptBehaviour
{
    public EntityReference Hud;

    public override void OnStart() => OnUpdate();

    public override void OnUpdate()
    {
        NetworkManager? manager = Scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>())
            .OrderByDescending(candidate => candidate.IsActiveInHierarchy && candidate.IsNetworked)
            .FirstOrDefault();
        bool selected = false;
        foreach (GameObject gameObject in Scene.EnumerateHierarchy())
        {
            if (gameObject.GetComponent<LocalPlayerHud>() is not { } controller || controller.Hud.Resolve(Scene) is not { } hud)
                continue;
            NetworkIdentity? identity = gameObject.GetComponent<NetworkIdentity>();
            bool eligible = controller.IsActive && (manager is null || manager.IsOffline
                ? identity is null || identity.OwnerId == 0
                : manager.IsActiveInHierarchy && identity?.IsLocalPlayer == true);
            bool visible = eligible && !selected;
            hud.Active = visible;
            selected |= visible;
        }
    }

    public override void OnDisable()
    {
        if (Hud.Resolve(Scene) is { } hud)
            hud.Active = false;
    }
}
