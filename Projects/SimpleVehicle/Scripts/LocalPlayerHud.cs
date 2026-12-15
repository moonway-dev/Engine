using Engine.Scene;
using Engine.Scripting;

public sealed class LocalPlayerHud : ScriptBehaviour
{
    public GameObject? Hud;

    public override void OnStart() => OnUpdate();

    public override void OnUpdate()
    {
        NetworkManager? manager = null;
        foreach (NetworkManager candidate in Scene.FindComponents<NetworkManager>())
        {
            manager ??= candidate;
            if (candidate.IsActiveInHierarchy && candidate.IsNetworked)
            {
                manager = candidate;
                break;
            }
        }
        bool selected = false;
        foreach (LocalPlayerHud controller in Scene.FindComponents<LocalPlayerHud>())
        {
            if (controller.Hud is not { } hud)
                continue;
            NetworkIdentity? identity = controller.GetComponent<NetworkIdentity>();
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
        if (Hud is { } hud)
            hud.Active = false;
    }
}
