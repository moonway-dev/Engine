using System.Linq;
using Engine.Scene;
using Engine.Scripting;

public sealed class UsernameDisplay : ScriptBehaviour
{
    private UIDocument? _document;
    private NetworkIdentity? _identity;
    private NetworkManager? _network;

    public override void OnStart()
    {
        _document = Owner.GetComponent<UIDocument>();
        _identity = Owner.Parent?.GetComponent<NetworkIdentity>();
        _network = Scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>()).FirstOrDefault();
        UpdateDisplay();
    }

    public override void OnUpdate() => UpdateDisplay();

    private void UpdateDisplay()
    {
        if (_document is null)
            return;
        bool local = _identity is null || _identity.IsLocalPlayer;
        _document.SetVisible("UsernameTagRoot", !local);
        if (local)
            return;
        string username;
        if (_network?.IsNetworked == true)
        {
            username = _identity!.TryGetState(out VehicleState? state) ? state?.Username ?? string.Empty : string.Empty;
        }
        else
        {
            username = Preferences.GetString("Username", "Player");
        }
        if (string.IsNullOrWhiteSpace(username))
            username = "Player";
        if (_document.GetText("UsernameText") != username)
            _document.SetText("UsernameText", username);
    }
}
