using Engine.Mathematics;
using Engine.Core.Networking;

namespace Engine.Scene;

[InspectorCategory("Networking")]
public sealed class NetworkIdentity : Component
{
    public int NetworkId { get; set; }
    public int OwnerId { get; set; }

    public const int MaxPresentationStateBytes = 1024;

    [SceneIgnore, InspectorHidden]
    public ReadOnlyMemory<byte> PresentationState { get; private set; }

    public void SetPresentationState(ReadOnlySpan<byte> state)
    {
        if (state.Length > MaxPresentationStateBytes)
            throw new ArgumentOutOfRangeException(nameof(state));
        PresentationState = state.IsEmpty ? ReadOnlyMemory<byte>.Empty : state.ToArray();
    }

}

[InspectorCategory("Networking")]
public sealed class NetworkTransform : Component
{
    public bool SynchronizeRotation { get; set; } = true;
    public bool ServerSimulatesPhysics { get; set; }
    public bool OwnerSimulatesPhysics { get; set; }
    public bool SynchronizeScale { get; set; } = true;
}

[InspectorCategory("Networking")]
public sealed class NetworkRigidbody : Component
{
    public Vector3 HalfSize { get; set; } = new(0.5f, 0.5f, 0.5f);
    public bool IsStatic { get; set; }
    public Vector3 InitialVelocity { get; set; }
    private Action<Vector3>? _velocityHandler;

    public void BindVelocity(Action<Vector3>? handler) => _velocityHandler = handler;

    public void SetVelocity(Vector3 velocity)
    {
        if (IsStatic)
            throw new InvalidOperationException("A static network body cannot change velocity.");
        if (_velocityHandler is null)
            throw new InvalidOperationException("No active network body is bound to this component.");
        _velocityHandler(velocity);
    }
}

public enum NetworkMode
{
    Offline,
    Server,
    Client,
    Host
}

public abstract class NetworkTransportComponent : Component
{
    public abstract INetworkTransport CreateTransport();
}

[InspectorCategory("Networking")]
public sealed class TcpTransport : NetworkTransportComponent
{
    public override INetworkTransport CreateTransport() => new TcpNetworkTransport();
}

[InspectorCategory("Networking")]
public sealed class NetworkManager : Component
{
    public NetworkMode Mode { get; set; }
    public string Address { get; set; } = "127.0.0.1";
    public ComponentReference Transport { get; set; }
    [InspectorHidden]
    public string TransportName { get; set; } = "Tcp";
    public int Port { get; set; } = 7777;
    public int TickRate { get; set; } = 60;
    public int MaxPlayers { get; set; } = 16;
    public int MaxStateBytes { get; set; } = 1024 * 1024;

    [InspectorAssetDrop("Prefab")]
    public AssetReference PlayerPrefab { get; set; }
    public string LocalPlayerTag { get; set; } = "Player";

    [System.Text.Json.Serialization.JsonIgnore]
    [InspectorHidden]
    public string Status { get; set; } = "Offline";

    [System.Text.Json.Serialization.JsonIgnore]
    [InspectorHidden]
    public int LocalPlayerId { get; set; }

    private Func<NetworkIdentity, ReadOnlyMemory<byte>, bool>? _inputSender;
    public event Action<NetworkIdentity, ReadOnlyMemory<byte>>? InputReceived;

    public void BindInputSender(Func<NetworkIdentity, ReadOnlyMemory<byte>, bool>? sender) => _inputSender = sender;
    public bool SendInput(NetworkIdentity identity, ReadOnlyMemory<byte> input) => _inputSender?.Invoke(identity, input) ?? false;
    public void DispatchInput(NetworkIdentity identity, ReadOnlyMemory<byte> input) => InputReceived?.Invoke(identity, input);
    private Func<NetworkManager, string, NetworkMode, bool>? _sceneStarter;

    public void BindSceneStarter(Func<NetworkManager, string, NetworkMode, bool>? starter) => _sceneStarter = starter;
    public bool StartHostAndLoadScene(string scenePath) => _sceneStarter?.Invoke(this, scenePath, NetworkMode.Host) ?? false;
    public bool StartClientAndLoadScene(string scenePath) => _sceneStarter?.Invoke(this, scenePath, NetworkMode.Client) ?? false;

    [InspectorButton("Start Server")]
    public void StartServer() => Mode = NetworkMode.Server;
    [InspectorButton("Start Client")]
    public void StartClient() => Mode = NetworkMode.Client;
    [InspectorButton("Start Host")]
    public void StartHost() => Mode = NetworkMode.Host;
    [InspectorButton("Stop Network")]
    public void Stop() => Mode = NetworkMode.Offline;
}

[InspectorCategory("Networking")]
public sealed class NetworkAnimator : Component
{
    public bool SynchronizePlaybackTime { get; set; } = true;
}

[InspectorCategory("Networking")]
public sealed class NetworkVisibility : Component
{
    public bool SynchronizeActiveState { get; set; } = true;
}

[InspectorCategory("Networking")]
public sealed class NetworkStatistics : Component
{
    [System.Text.Json.Serialization.JsonIgnore, InspectorHidden]
    public long SnapshotsSent { get; set; }
    [System.Text.Json.Serialization.JsonIgnore, InspectorHidden]
    public long SnapshotsReceived { get; set; }
    [System.Text.Json.Serialization.JsonIgnore, InspectorHidden]
    public long PayloadBytesSent { get; set; }
    [System.Text.Json.Serialization.JsonIgnore, InspectorHidden]
    public long PayloadBytesReceived { get; set; }
}
[InspectorCategory("Networking")]
public sealed class NetworkObserver : Component
{
    public bool OwnerOnly { get; set; } = true;
}

[InspectorCategory("Networking")]
public sealed class NetworkPlayerStart : Component
{
    public int Order { get; set; }
}
