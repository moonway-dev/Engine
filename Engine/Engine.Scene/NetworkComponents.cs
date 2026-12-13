using Engine.Mathematics;
using Engine.Core.Networking;

namespace Engine.Scene;

[InspectorCategory("Networking")]
public sealed class NetworkIdentity : Component
{
    public int NetworkId { get; set; }
    public int OwnerId { get; set; }

    private NetworkManager? _manager;

    [SceneIgnore, InspectorHidden]
    public bool IsLocalPlayer
    {
        get
        {
            if (Owner is null) return false;
            if (_manager is null || _manager.Owner is null || _manager.Scene != Scene
                || !_manager.Owner.Components.Contains(_manager) || !_manager.IsActiveInHierarchy || !_manager.IsNetworked)
                _manager = Scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>())
                    .FirstOrDefault(manager => manager.IsActiveInHierarchy && manager.IsNetworked)
                    ?? Scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>()).FirstOrDefault();
            return _manager is { IsClient: true, LocalPlayerId: > 0 } && OwnerId == _manager.LocalPlayerId;
        }
    }

    public const int MaxPresentationStateBytes = 1024;

    [SceneIgnore, InspectorHidden]
    public ReadOnlyMemory<byte> PresentationState { get; private set; }

    public void SetState<T>(T state) => SetPresentationState(NetworkData.Serialize(state));

    public bool TryGetState<T>(out T state) => NetworkData.TryDeserialize(PresentationState, out state);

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

    [SceneIgnore, InspectorHidden]
    public Vector3 LinearVelocity { get; private set; }

    [SceneIgnore, InspectorHidden]
    public Vector3 AngularVelocity { get; private set; }

    public void SetReplicatedVelocity(Vector3 linear, Vector3 angular)
    {
        LinearVelocity = linear;
        AngularVelocity = angular;
    }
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

public readonly record struct NetworkInputCommand(int PlayerId, int EntityId, ReadOnlyMemory<byte> Input);

public sealed record NetworkInputFrame(long Tick, IReadOnlyList<NetworkInputCommand> Commands);

public abstract class NetworkTransportComponent : Component
{
    public abstract INetworkTransport CreateTransport();
}

[InspectorCategory("Networking")]
public sealed class TcpTransport : NetworkTransportComponent
{
    public int Port { get; set; } = NetworkTransports.DefaultPort;

    public override INetworkTransport CreateTransport() => new TcpNetworkTransport { Port = Port };
}

[InspectorCategory("Networking")]
public sealed class NetworkManager : Component, ISceneRuntimeComponent
{
    public NetworkMode Mode { get; set; }
    [SceneIgnore, InspectorHidden] public bool IsOffline => Mode == NetworkMode.Offline;
    [SceneIgnore, InspectorHidden] public bool IsNetworked => Mode != NetworkMode.Offline;
    [SceneIgnore, InspectorHidden] public bool IsClient => Mode is NetworkMode.Client or NetworkMode.Host;
    [SceneIgnore, InspectorHidden] public bool IsClientOnly => Mode == NetworkMode.Client;
    [SceneIgnore, InspectorHidden] public bool IsServer => Mode is NetworkMode.Server or NetworkMode.Host;
    [SceneIgnore, InspectorHidden] public bool IsServerOnly => Mode == NetworkMode.Server;
    [SceneIgnore, InspectorHidden] public bool IsHost => Mode == NetworkMode.Host;
    public string Address { get; set; } = "127.0.0.1";
    public ComponentReference Transport { get; set; }
    [InspectorHidden]
    public string TransportName { get; set; } = "Tcp";
    public int TickRate { get; set; } = 60;
    [InspectorTooltip("Predict server physics on the client and replay corrected ticks. Fixed scripts must support replay.")]
    public bool ClientPrediction { get; set; }
    [InspectorTooltip("Ticks ahead to schedule SendInput when client prediction is enabled.")]
    public int PredictionLeadTicks { get; set; } = 2;
    public int InputHistoryTicks { get; set; } = 120;
    public int MaxPlayers { get; set; } = 16;
    public int MaxStateBytes { get; set; } = 1024 * 1024;

    [InspectorAssetDrop("Prefab")]
    public AssetReference PlayerPrefab { get; set; }
    [SceneIgnore, InspectorHidden] public AssetReference[] PlayerPrefabVariants { get; set; } = [];
    [SceneIgnore, InspectorHidden] public int SelectedPlayerPrefab { get; set; }
    [InspectorAssetDrop("Scene")]
    public AssetReference OfflineScene { get; set; }
    public string LocalPlayerTag { get; set; } = "Player";

    [System.Text.Json.Serialization.JsonIgnore]
    [InspectorHidden]
    public string Status { get; set; } = "Offline";

    [System.Text.Json.Serialization.JsonIgnore]
    [InspectorHidden]
    public int LocalPlayerId { get; set; }

    private bool _sceneTransitionPending;
    private Func<NetworkIdentity, ReadOnlyMemory<byte>, bool>? _inputSender;
    private Func<NetworkIdentity, long, ReadOnlyMemory<byte>, bool>? _scheduledInputSender;
    [System.Text.Json.Serialization.JsonIgnore, InspectorHidden]
    public long SimulationTick { get; set; }
    [System.Text.Json.Serialization.JsonIgnore, InspectorHidden]
    public bool IsReplaying { get; set; }
    public event Action<NetworkIdentity, ReadOnlyMemory<byte>>? InputReceived;
    public event Action<NetworkInputFrame>? AuthoritativeInputReceived;

    public void OnPlayStart()
    {
        if (Owner.Parent is null)
            Owner.DontDestroyOnLoad();
    }

    public bool SendCommand<T>(NetworkIdentity identity, T input) => SendInput(identity, (ReadOnlyMemory<byte>)NetworkData.Serialize(input));

    public bool SendCommandAtTick<T>(NetworkIdentity identity, long tick, T input) => SendInputAtTick(identity, tick, (ReadOnlyMemory<byte>)NetworkData.Serialize(input));

    public IDisposable SubscribeInput<T>(Action<NetworkIdentity, T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        void Receive(NetworkIdentity identity, ReadOnlyMemory<byte> data)
        {
            if (NetworkData.TryDeserialize(data, out T input)) handler(identity, input);
        }
        InputReceived += Receive;
        return new InputSubscription(() => InputReceived -= Receive);
    }

    private sealed class InputSubscription(Action unsubscribe) : IDisposable
    {
        private Action? _unsubscribe = unsubscribe;
        public void Dispose() => Interlocked.Exchange(ref _unsubscribe, null)?.Invoke();
    }

    public void BindInputSender(Func<NetworkIdentity, ReadOnlyMemory<byte>, bool>? sender) => _inputSender = sender;
    public bool SendInput(NetworkIdentity identity, ReadOnlyMemory<byte> input) => !IsReplaying && (_inputSender?.Invoke(identity, input) ?? false);
    public void BindScheduledInputSender(Func<NetworkIdentity, long, ReadOnlyMemory<byte>, bool>? sender) => _scheduledInputSender = sender;
    public bool SendInputAtTick(NetworkIdentity identity, long tick, ReadOnlyMemory<byte> input) => !IsReplaying && (_scheduledInputSender?.Invoke(identity, tick, input) ?? false);
    public void DispatchInput(NetworkIdentity identity, ReadOnlyMemory<byte> input) => InputReceived?.Invoke(identity, input);
    public void DispatchAuthoritativeInput(NetworkInputFrame frame) => AuthoritativeInputReceived?.Invoke(frame);
    public bool StartHostAndLoadScene(string scenePath) => StartScene(scenePath, NetworkMode.Host);
    public bool StartClientAndLoadScene(string scenePath) => StartScene(scenePath, NetworkMode.Client);
    public bool LoadOfflineScene() => !OfflineScene.IsEmpty && StartScene(OfflineScene.Key, NetworkMode.Offline);

    private bool StartScene(string path, NetworkMode mode)
    {
        if (Owner?.Scene.SceneLoader is not { } loader || Owner.Parent is not null || _sceneTransitionPending)
            return false;

        NetworkMode previousMode = Mode;
        bool previousEnabled = Enabled;
        bool finished = false;
        _sceneTransitionPending = true;
        if (mode == NetworkMode.Offline)
        {
            Mode = NetworkMode.Offline;
            Enabled = false;
        }

        try
        {
            bool accepted = loader(new SceneLoadRequest(path, next =>
            {
                Owner.DontDestroyOnLoad();
                if (next.FindById(Owner.Id) is { } duplicate && duplicate.GetComponent<NetworkManager>() is not null)
                    next.Remove(duplicate);
            }, () =>
            {
                finished = true;
                _sceneTransitionPending = false;
                Mode = mode;
                Enabled = mode != NetworkMode.Offline;
            }, error =>
            {
                finished = true;
                _sceneTransitionPending = false;
                Mode = previousMode;
                Enabled = previousEnabled;
                Status = error;
            }));
            if (!accepted && !finished)
            {
                _sceneTransitionPending = false;
                Mode = previousMode;
                Enabled = previousEnabled;
            }
            else if (accepted && !finished)
                Status = "Loading scene";
            return accepted;
        }
        catch
        {
            _sceneTransitionPending = false;
            Mode = previousMode;
            Enabled = previousEnabled;
            throw;
        }
    }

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
