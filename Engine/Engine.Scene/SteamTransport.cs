using Engine.Core.Networking;

namespace Engine.Scene;

[InspectorCategory("Networking")]
public sealed class SteamTransport : NetworkTransportComponent, ISceneRuntimeComponent
{
    [InspectorGroup("Steam")]
    [InspectorTooltip("Steam application ID. 480 is Spacewar for development.")]
    public int AppId { get; set; } = 480;

    [InspectorGroup("Steam")]
    [InspectorTooltip("Virtual P2P port. All players must use the same value.")]
    public int VirtualPort { get; set; } = 7777;

    [InspectorGroup("Steam")]
    public int ConnectTimeoutSeconds { get; set; } = 30;

    [SceneIgnore, InspectorHidden]
    public string LocalSteamId => SteamNetworkTransport.LocalSteamId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    [SceneIgnore, InspectorHidden]
    public string InitializationError { get; private set; } = string.Empty;

    public void OnPlayStart()
    {
        InitializationError = string.Empty;
        if (!IsActiveInHierarchy) return;
        try { SteamPlatform.Initialize(AppId > 0 ? (uint)AppId : throw new InvalidOperationException("Steam App ID must be positive.")); }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException) { InitializationError = exception.Message; }
    }

    protected internal override void OnPlayStop() => SteamPlatform.Shutdown();

    public bool OpenInviteOverlay() => SteamPlatform.OpenInviteOverlay();

    public bool TryTakeInvite(out string address, out int port) => SteamPlatform.TryTakeInvite(out address, out port);

    public override INetworkTransport CreateTransport() => new SteamNetworkTransport
    {
        AppId = AppId > 0 ? (uint)AppId : throw new InvalidOperationException("Steam App ID must be positive."),
        VirtualPort = VirtualPort,
        ConnectTimeoutSeconds = ConnectTimeoutSeconds,
    };
}
