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
            .OrderByDescending(candidate => candidate.IsActiveInHierarchy && candidate.Mode != NetworkMode.Offline)
            .FirstOrDefault();
        bool selected = false;
        foreach (GameObject gameObject in Scene.EnumerateHierarchy())
        {
            if (gameObject.GetComponent<LocalPlayerHud>() is not { } controller || controller.Hud.Resolve(Scene) is not { } hud)
                continue;
            NetworkIdentity? identity = gameObject.GetComponent<NetworkIdentity>();
            bool eligible = controller.IsActive && (manager is null || manager.Mode == NetworkMode.Offline
                ? identity is null || identity.OwnerId == 0
                : manager.IsActiveInHierarchy && manager.Mode is NetworkMode.Host or NetworkMode.Client &&
                    manager.LocalPlayerId > 0 && identity?.OwnerId == manager.LocalPlayerId);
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
