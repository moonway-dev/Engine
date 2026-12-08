using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;
using Engine.Animation;
using Engine.Core.Networking;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Physics.Networking;

internal sealed class SceneNetworkSession : IDisposable
{
    private sealed record Entity(Transform Transform, NetworkTransform? Settings, NetworkRigidbody? Body,
        NetworkVisibility? Visibility, NetworkAnimator? Animator, AnimationMixer? Mixer, bool OwnerOnly)
    {
        public bool OwnerSimulates => Settings?.OwnerSimulatesPhysics == true;
        public bool HasPose => Settings is not null || Body is not null;
        public bool Rotation => Settings?.SynchronizeRotation ?? (Body is not null);
    }
    private sealed record Update(long Tick, Dictionary<int, SceneNetworkEntityState> States, Dictionary<int, int> Players);
    private sealed record PlayerInstance(int NetworkId, GameObject Root);
    private sealed record Blend(SceneNetworkPose From, SceneNetworkPose To, float Progress = 0f);
    private sealed record Peer(Channel<NetworkPacket> Outgoing);
    private sealed record PlayerInput(int PlayerId, Peer? Source, int EntityId, ReadOnlyMemory<byte> Payload, SceneNetworkEntityState? OwnerState = null, long Sequence = 0);

    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<int, Peer> _peers = new();
    private readonly Dictionary<int, Entity> _entities = new();
    private readonly Dictionary<int, NetworkIdentity> _identities = new();
    private readonly Channel<PlayerInput> _inbound = Channel.CreateBounded<PlayerInput>(256);
    private readonly Channel<NetworkPacket> _clientInputs = Channel.CreateBounded<NetworkPacket>(32);
    private readonly Dictionary<int, Blend> _blends = new();
    private readonly Dictionary<GameObject, bool> _initialObserverActivity = new();
    private readonly NetworkSettings _settings;
    private readonly PhysicsModule _physics;
    private readonly Dictionary<NetworkRigidbody, (Rigidbody? Body, BoxCollider? Collider)> _generatedBodies = new();
    private readonly INetworkTransport _transport;
    private readonly INetworkListener? _listener;
    private readonly NetworkPlayerStart[] _starts;
    private readonly Dictionary<int, Peer> _spawnedPeers = new();
    private readonly Dictionary<int, PlayerInstance> _players = new();
    private readonly PrefabAsset? _playerPrefab;
    private int _nextPlayerEntity = 1 << 30;
    private readonly NetworkStatistics[] _statistics;
    private long _snapshotsSent, _snapshotsReceived, _bytesSent, _bytesReceived;
    private Update? _received;
    private string? _error;
    private int _assignedPlayer;
    private int _disconnected;
    private bool _offlineTransitionRequested;
    private long _tick;
    private bool _hasSnapshot;
    private double _elapsed;
    private readonly HashSet<int> _localOwnerReady = new();
    private readonly Dictionary<int, (Peer? Source, long Sequence)> _ownerSequences = new();
    private static readonly IReadOnlyDictionary<int, int> NoPlayers = new Dictionary<int, int>();
    private double _ownerElapsed;
    private long _ownerSequence;

    public SceneNetworkSession(NetworkManager manager, PhysicsModule physics, PrefabAsset? playerPrefab)
    {
        Manager = manager;
        _physics = physics;
        _playerPrefab = playerPrefab;
        Mode = manager.Mode;
        _transport = manager.Transport.IsEmpty
            ? NetworkTransports.Create(manager.TransportName)
            : manager.Transport.Resolve<NetworkTransportComponent>(manager.Scene) is { IsActiveInHierarchy: true } transport
                ? transport.CreateTransport()
                : throw new InvalidOperationException("NetworkManager requires an active network transport component.");
        int port = physics.NetworkPortOverride ?? _transport.Port;
        _starts = manager.Scene.EnumerateHierarchy().Select(gameObject => gameObject.GetComponent<NetworkPlayerStart>())
            .OfType<NetworkPlayerStart>().Where(start => start.IsActiveInHierarchy).OrderBy(start => start.Order).ToArray();
        _settings = new NetworkSettings { TickRate = manager.TickRate, MaxPlayers = manager.MaxPlayers, MaxStateBytes = manager.MaxStateBytes };
        if (manager.TickRate is < 1 or > 240 || manager.MaxPlayers is < 1 or > 256 || port is < 1 or > 65535 || manager.MaxStateBytes is < 1 or > 16777216)
            throw new InvalidOperationException("Invalid networking tick rate, player limit, port or state size limit.");

        var statistics = new List<NetworkStatistics>();
        foreach (GameObject gameObject in manager.Scene.EnumerateHierarchy())
        {
            if (gameObject.GetComponent<NetworkStatistics>() is { } counters)
                statistics.Add(counters);
            RegisterEntity(gameObject);
        }
        _statistics = statistics.ToArray();
        PublishStatistics();

        if (Mode is NetworkMode.Server or NetworkMode.Host)
        {
            _listener = _transport.Listen(manager.Address, port, _settings);
            try
            {
                if (Mode == NetworkMode.Host)
                    manager.LocalPlayerId = 1;
                foreach (var (id, entity) in _entities)
                    if (entity.Body is { } body)
                        BindBody(body);
                if (Mode == NetworkMode.Host)
                {
                    manager.BindInputSender(QueueInput);
                    SpawnPlayer(1);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
            _ = AcceptAsync(_stop.Token);
        }
        else
        {
            foreach (var entity in _entities.Values.Where(entity => entity.OwnerOnly))
            {
                var gameObject = entity.Transform.Owner;
                _initialObserverActivity.Add(gameObject, gameObject.Active);
                gameObject.Active = false;
            }
            manager.BindInputSender(QueueInput);
            _ = ReceiveAsync(manager.Address, port, _stop.Token);
        }
    }

    private void RegisterEntity(GameObject gameObject)
    {
        NetworkTransform? transform = Enabled<NetworkTransform>(gameObject);
        NetworkRigidbody? body = Enabled<NetworkRigidbody>(gameObject);
        NetworkAnimator? animator = Enabled<NetworkAnimator>(gameObject);
        NetworkVisibility? visibility = Enabled<NetworkVisibility>(gameObject);
        if (visibility?.SynchronizeActiveState != true)
            visibility = null;
        bool ownerOnly = Enabled<NetworkObserver>(gameObject)?.OwnerOnly == true;
        bool replicates = transform is not null || body is not null || animator is not null || visibility is not null || ownerOnly;
        if (Enabled<NetworkIdentity>(gameObject) is not { } identity)
        {
            if (replicates)
                throw new InvalidOperationException($"'{gameObject.Name}' needs an enabled NetworkIdentity.");
            return;
        }

        int id = GetNetworkId(identity);
        if (id < 0 || !_identities.TryAdd(id, identity))
            throw new InvalidOperationException($"Invalid or duplicate NetworkIdentity ID {id} on '{gameObject.Name}'.");
        if (!replicates)
            return;

        AnimationMixer? mixer = animator is not null
            ? (AnimationMixer?)gameObject.GetComponent<AnimationPlayer>() ?? gameObject.GetComponent<AnimationTree>()
            : null;
        if (animator is not null && mixer is null)
            throw new InvalidOperationException($"'{gameObject.Name}' needs an AnimationPlayer or AnimationTree.");
        _entities.Add(id, new Entity(gameObject.Transform, transform, body, visibility, animator, mixer, ownerOnly));
    }

    public NetworkManager Manager { get; }
    public NetworkMode Mode { get; }
    public int RemotePeerCount => Mode == NetworkMode.Client
        ? (Volatile.Read(ref _assignedPlayer) > 0 && Volatile.Read(ref _disconnected) == 0 ? 1 : 0)
        : _spawnedPeers.Count;

    public void Advance(float deltaSeconds)
    {
        PublishStatistics();
        if (Mode == NetworkMode.Client && Volatile.Read(ref _disconnected) != 0 && !_offlineTransitionRequested)
            _offlineTransitionRequested = Manager.LoadOfflineScene();
        if (Volatile.Read(ref _error) is { } error)
        {
            Manager.LocalPlayerId = 0;
            Manager.Status = error;
            return;
        }

        if (Mode == NetworkMode.Client)
        {
            Manager.LocalPlayerId = Volatile.Read(ref _assignedPlayer);
            ApplyClientSnapshot();
            AdvanceBlends(deltaSeconds);
            PublishOwnerStates(deltaSeconds);
            Manager.Status = _hasSnapshot ? $"Connected · player {Manager.LocalPlayerId} · tick {_tick}" : "Connecting";
            return;
        }

        SynchronizePlayers();
        double interval = 1.0 / _settings.TickRate;
        _elapsed = Math.Min(8 * interval, _elapsed + deltaSeconds);
        int steps = 0;
        while (_elapsed + 1e-8 >= interval && steps++ < 8)
        {
            DrainInputs();
            _tick++;
            _elapsed -= interval;
        }
        AdvanceBlends(deltaSeconds);
        if (steps > 0 && !_peers.IsEmpty)
        {
            var states = CaptureSnapshot();
            var players = _players.ToDictionary(entry => entry.Key, entry => entry.Value.NetworkId);
            bool perPlayer = _entities.Values.Any(entity => entity.OwnerOnly);
            byte[]? shared = perPlayer ? null : SceneNetworkSnapshot.Encode(states, players, _settings.MaxStateBytes);
            foreach (var (player, peer) in _peers)
            {
                var payload = shared ?? SceneNetworkSnapshot.Encode(
                    states.Where(entry => !_entities[entry.Key].OwnerOnly || _identities[entry.Key].OwnerId == player)
                        .ToDictionary(), players, _settings.MaxStateBytes);
                peer.Outgoing.Writer.TryWrite(new NetworkPacket(NetworkPacketKind.Snapshot, _tick, payload));
            }
        }
        Manager.Status = $"{Mode} · {_peers.Count + (Mode == NetworkMode.Host ? 1 : 0)}/{_settings.MaxPlayers}";
    }

    private void ApplyClientSnapshot()
    {
        if (Interlocked.Exchange(ref _received, null) is not { } snapshot || _hasSnapshot && snapshot.Tick <= _tick)
            return;

        ApplyPlayerRoster(snapshot.Players);
        foreach (var (id, entity) in _entities)
        {
            if (!snapshot.States.TryGetValue(id, out var state))
            {
                if (entity.OwnerOnly)
                {
                    entity.Transform.Owner.Active = false;
                    _blends.Remove(id);
                    entity.Transform.ClearRenderPose();
                }
                continue;
            }

            var transform = entity.Transform;
            if ((entity.Visibility is not null || entity.OwnerOnly) && state.Active is { } active)
                transform.Owner.Active = active;
            if (entity.Settings?.SynchronizeScale == true && state.Scale is { } scale)
                transform.LocalScale = scale;

            bool localOwner = entity.OwnerSimulates && OwnsSimulation(id, entity);
            if (localOwner && state.Pose is { } initial && _localOwnerReady.Add(id))
            {
                ApplyPose(id, entity, initial, interpolate: false);
                if (entity.Body is { } body && !_generatedBodies.ContainsKey(body))
                    BindBody(body);
            }

            if (localOwner)
                continue;
            _localOwnerReady.Remove(id);
            if (entity.OwnerSimulates && entity.Body is { } remoteBody)
                UnbindBody(remoteBody);
            _identities[id].SetPresentationState(state.PresentationState.Span);
            if (entity.Mixer is { } mixer && state.Animation is { } animation)
                animation.Apply(mixer, entity.Animator!.SynchronizePlaybackTime);
            if (entity.HasPose && state.Pose is { } pose)
                ApplyPose(id, entity, pose, interpolate: _hasSnapshot);
        }

        _tick = snapshot.Tick;
        _hasSnapshot = true;
    }

    private bool OwnsSimulation(int id, Entity entity)
    {
        if (!entity.OwnerSimulates)
            return Mode != NetworkMode.Client;
        int owner = _identities[id].OwnerId;
        return owner == 0 ? Mode != NetworkMode.Client : owner == Manager.LocalPlayerId;
    }

    private void PublishOwnerStates(float deltaSeconds)
    {
        double interval = 1.0 / _settings.TickRate;
        _ownerElapsed += deltaSeconds;
        if (_ownerElapsed + 1e-8 < interval)
            return;
        _ownerElapsed %= interval;
        foreach (int id in _localOwnerReady)
        {
            var entity = _entities[id];
            if (!OwnsSimulation(id, entity) || !_identities[id].IsActiveInHierarchy)
                continue;
            var transform = entity.Transform;
            var pose = new SceneNetworkPose(transform.Position, entity.Rotation ? transform.Rotation : Quaternion.Identity);
            var states = new Dictionary<int, SceneNetworkEntityState>
            {
                [id] = new(pose, null, null, null, _identities[id].PresentationState)
            };
            var payload = SceneNetworkSnapshot.Encode(states, NoPlayers, Math.Min(_settings.MaxStateBytes, NetworkConnection.MaxOwnerStateBytes));
            _clientInputs.Writer.TryWrite(new NetworkPacket(NetworkPacketKind.OwnerState, ++_ownerSequence, payload));
        }
    }

    private void DrainInputs()
    {
        for (int i = 0; i < 256 && _inbound.Reader.TryRead(out var input); i++)
        {
            if (!IsCurrentInput(input) || !_identities.TryGetValue(input.EntityId, out var identity)
                || !identity.IsActiveInHierarchy || identity.OwnerId != input.PlayerId)
                continue;

            if (input.OwnerState is null)
            {
                Manager.DispatchInput(identity, input.Payload);
                continue;
            }

            if (_entities.GetValueOrDefault(input.EntityId) is not { OwnerSimulates: true } entity)
            {
                continue;
            }

            if (input.OwnerState is not { Pose: { } pose } state || input.Source is null)
                continue;
            if (_ownerSequences.TryGetValue(input.EntityId, out var last)
                && ReferenceEquals(last.Source, input.Source) && input.Sequence <= last.Sequence)
                continue;

            _ownerSequences[input.EntityId] = (input.Source, input.Sequence);
            identity.SetPresentationState(state.PresentationState.Span);
            ApplyPose(input.EntityId, entity, pose, interpolate: true);
        }
    }

    private void ApplyPose(int id, Entity entity, SceneNetworkPose pose, bool interpolate)
    {
        var transform = entity.Transform;
        if (!entity.Rotation)
            pose = pose with { Rotation = transform.Rotation };
        if (interpolate)
        {
            var from = _blends.TryGetValue(id, out var previous) ? Interpolate(previous)
                : new SceneNetworkPose(transform.Position, transform.Rotation);
            _blends[id] = new Blend(from, pose);
        }
        else
        {
            _blends.Remove(id);
            transform.ClearRenderPose();
        }

        transform.Position = pose.Position;
        if (entity.Rotation)
            transform.Rotation = pose.Rotation;
    }

    private void AdvanceBlends(float deltaSeconds)
    {
        foreach (var (id, initial) in _blends.ToArray())
        {
            var transform = _entities[id].Transform;
            var blend = initial with { Progress = Math.Clamp(initial.Progress + deltaSeconds * _settings.TickRate, 0f, 1f) };
            if (blend.Progress >= 1f)
            {
                transform.ClearRenderPose();
                _blends.Remove(id);
                continue;
            }

            var pose = Interpolate(blend);
            transform.SetRenderPose(pose.Position, pose.Rotation, overridesCurrent: true);
            _blends[id] = blend;
        }
    }

    private static SceneNetworkPose Interpolate(Blend blend) =>
        new(Vector3.Lerp(blend.From.Position, blend.To.Position, blend.Progress),
            Quaternion.Slerp(blend.From.Rotation, blend.To.Rotation, blend.Progress));

    private static int GetNetworkId(NetworkIdentity identity) =>
        identity.NetworkId != 0 ? identity.NetworkId : (identity.Id.GetHashCode() & int.MaxValue) | 1;

    private bool QueueInput(NetworkIdentity identity, ReadOnlyMemory<byte> input)
    {
        int playerId = Manager.LocalPlayerId;
        if (Volatile.Read(ref _error) is not null || playerId == 0 || identity.OwnerId != playerId
            || input.Length > _settings.MaxInputBytes - sizeof(int))
            return false;

        int id = GetNetworkId(identity);
        if (!_identities.TryGetValue(id, out var registered) || !ReferenceEquals(registered, identity))
            return false;

        if (Mode == NetworkMode.Host)
            return _inbound.Writer.TryWrite(new PlayerInput(playerId, null, id, input.ToArray()));

        var payload = new byte[sizeof(int) + input.Length];
        BinaryPrimitives.WriteInt32LittleEndian(payload, id);
        input.CopyTo(payload.AsMemory(sizeof(int)));
        return _clientInputs.Writer.TryWrite(new NetworkPacket(NetworkPacketKind.Input, _tick, payload));
    }

    private bool IsCurrentInput(PlayerInput input) => input.Source is null
        ? Mode == NetworkMode.Host && input.PlayerId == 1
        : _peers.TryGetValue(input.PlayerId, out var peer) && ReferenceEquals(peer, input.Source);

    private void SynchronizePlayers()
    {
        foreach (var (id, previous) in _spawnedPeers.ToArray())
        {
            if (_peers.TryGetValue(id, out var current) && ReferenceEquals(previous, current))
                continue;
            _spawnedPeers.Remove(id);
            RemovePlayer(id);
            if (_starts.Length > 0)
                foreach (var identity in _identities.Values.Where(identity => identity.OwnerId == id))
                    identity.Owner.Active = false;
        }
        foreach (var (id, peer) in _peers)
            if (_spawnedPeers.TryAdd(id, peer))
                SpawnPlayer(id);
    }

    private void SpawnPlayer(int id)
    {
        if (_playerPrefab is not null)
        {
            do { _nextPlayerEntity = checked(_nextPlayerEntity + 1); }
            while (_identities.ContainsKey(_nextPlayerEntity));
            CreatePlayer(id, _nextPlayerEntity);
            return;
        }

        if (_starts.Length == 0)
            return;
        var start = _starts[(id - 1) % _starts.Length].Transform;
        foreach (var (networkId, identity) in _identities)
        {
            if (identity.OwnerId != id)
                continue;
            identity.Transform.Position = start.Position;
            identity.Transform.Rotation = start.Rotation;
            identity.Owner.Active = true;
            if (_entities.GetValueOrDefault(networkId)?.Body is { IsStatic: false } body)
                ApplyVelocity(body, body.InitialVelocity, required: false);
        }
    }

    private void ApplyPlayerRoster(Dictionary<int, int> players)
    {
        foreach (var (player, instance) in _players.ToArray())
            if (!players.TryGetValue(player, out int id) || id != instance.NetworkId)
                RemovePlayer(player);

        foreach (var (player, id) in players)
            if (!_players.ContainsKey(player))
                CreatePlayer(player, id);
    }

    private void CreatePlayer(int player, int id)
    {
        if (_playerPrefab is null || _identities.ContainsKey(id))
            throw new InvalidDataException("A matching player prefab and unique network ID are required.");

        GameObject root = _playerPrefab.Instantiate(Manager.Scene);
        try
        {
            var identity = root.GetComponent<NetworkIdentity>()
                ?? throw new InvalidOperationException("The player prefab root needs a NetworkIdentity.");
            if (!identity.Enabled || Enabled<NetworkTransform>(root) is null && Enabled<NetworkRigidbody>(root) is null)
                throw new InvalidOperationException("The player prefab root needs an enabled identity and network transform or rigidbody.");
            identity.NetworkId = id;
            identity.OwnerId = player;
            if (_starts.Length > 0)
            {
                var start = _starts[(player - 1) % _starts.Length].Transform;
                root.Transform.Position = start.Position;
                root.Transform.Rotation = start.Rotation;
            }
            if (player == Manager.LocalPlayerId && !string.IsNullOrWhiteSpace(Manager.LocalPlayerTag))
                root.Tag = Manager.LocalPlayerTag;
            else if (root.Tag == Manager.LocalPlayerTag)
                root.Tag = "Untagged";

            root.Active = true;
            RegisterEntity(root);
            if (Mode != NetworkMode.Client && _entities.GetValueOrDefault(id) is { Body: { } body } entity && OwnsSimulation(id, entity))
                BindBody(body);

            _players.Add(player, new PlayerInstance(id, root));
        }
        catch
        {
            _identities.Remove(id);
            if (_entities.Remove(id, out var entity) && entity.Body is { } body)
                UnbindBody(body);
            Manager.Scene.Remove(root);
            throw;
        }
    }

    private void RemovePlayer(int player)
    {
        if (!_players.Remove(player, out var instance))
            return;
        int id = instance.NetworkId;
        if (_entities.Remove(id, out var entity) && entity.Body is { } body)
            UnbindBody(body);
        _identities.Remove(id);
        _localOwnerReady.Remove(id);
        _ownerSequences.Remove(id);
        _blends.Remove(id);
        Manager.Scene.Remove(instance.Root);
    }

    private async Task AcceptAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                INetworkConnection connection = await _listener!.AcceptAsync(cancellationToken);
                int firstSlot = Mode == NetworkMode.Host ? 2 : 1;
                int id = firstSlot;
                while (id <= _settings.MaxPlayers && _peers.ContainsKey(id))
                    id++;
                if (id > _settings.MaxPlayers)
                {
                    connection.Dispose();
                    continue;
                }

                var channel = Channel.CreateBounded<NetworkPacket>(new BoundedChannelOptions(1)
                {
                    SingleReader = true,
                    SingleWriter = true,
                    FullMode = BoundedChannelFullMode.DropOldest
                });
                var peer = new Peer(channel);
                _peers.TryAdd(id, peer);
                _ = ServeAsync(id, connection, peer, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is SocketException or IOException or InvalidOperationException or OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                Volatile.Write(ref _error, exception.Message);
        }
    }

    private async Task ServeAsync(int id, INetworkConnection connection, Peer peer, CancellationToken cancellationToken)
    {
        using (connection)
        using (var disconnected = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            var inbound = ReadInputsAsync(id, connection, peer, disconnected.Token);
            var outbound = SendPeerAsync(id, connection, peer.Outgoing.Reader, disconnected.Token);
            try
            {
                await Task.WhenAny(inbound, outbound);
            }
            finally
            {
                _peers.TryRemove(id, out _);
                disconnected.Cancel();
                try { await Task.WhenAll(inbound, outbound); }
                catch (Exception exception) when (exception is IOException or InvalidDataException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            }
        }
    }

    private async Task ReadInputsAsync(int playerId, INetworkConnection connection, Peer peer, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var packet = await connection.ReceiveAsync(cancellationToken);
            if (packet.Kind == NetworkPacketKind.OwnerState)
            {
                if (packet.Tick <= 0 || packet.Payload.Length > Math.Min(_settings.MaxStateBytes, NetworkConnection.MaxOwnerStateBytes))
                    throw new InvalidDataException("Invalid owner state packet.");
                var (states, players) = SceneNetworkSnapshot.Decode(packet.Payload);
                if (states.Count != 1 || players.Count != 0)
                    throw new InvalidDataException("Expected one owner entity state.");
                var (entityId, state) = states.Single();
                if (state.Pose is not { } pose || state.Active.HasValue || state.Scale.HasValue || state.Animation is not null
                    || !IsValidRotation(pose.Rotation))
                    throw new InvalidDataException("Invalid owner pose.");
                await _inbound.Writer.WriteAsync(new PlayerInput(playerId, peer, entityId, default, state, packet.Tick), cancellationToken);
                continue;
            }
            if (packet.Kind != NetworkPacketKind.Input || packet.Payload.Length < sizeof(int) || packet.Payload.Length > _settings.MaxInputBytes)
                throw new InvalidDataException("Expected a network input.");
            int id = BinaryPrimitives.ReadInt32LittleEndian(packet.Payload.Span);
            await _inbound.Writer.WriteAsync(new PlayerInput(playerId, peer, id, packet.Payload[sizeof(int)..].ToArray()), cancellationToken);
        }
    }

    private static bool IsValidRotation(Quaternion rotation)
    {
        float lengthSquared = rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z + rotation.W * rotation.W;
        return lengthSquared is > 0.99f and < 1.01f;
    }

    private async Task SendPeerAsync(int id, INetworkConnection connection, ChannelReader<NetworkPacket> reader, CancellationToken cancellationToken)
    {
        var payload = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(payload, id);
        await connection.SendAsync(new NetworkPacket(NetworkPacketKind.Welcome, 0, payload), cancellationToken);
        await foreach (var packet in reader.ReadAllAsync(cancellationToken))
        {
            await connection.SendAsync(packet, cancellationToken);
            Interlocked.Increment(ref _snapshotsSent);
            Interlocked.Add(ref _bytesSent, packet.Payload.Length);
        }
    }

    private static async Task SendAsync(INetworkConnection connection, ChannelReader<NetworkPacket> reader, CancellationToken cancellationToken)
    {
        await foreach (var packet in reader.ReadAllAsync(cancellationToken))
            await connection.SendAsync(packet, cancellationToken);
    }

    private async Task ReceiveAsync(string address, int port, CancellationToken cancellationToken)
    {
        bool connected = false;
        try
        {
            using var connection = await ConnectWithRetryAsync(address, port, cancellationToken);
            var welcome = await connection.ReceiveAsync(cancellationToken);
            if (welcome.Kind != NetworkPacketKind.Welcome || welcome.Payload.Length != sizeof(int))
                throw new InvalidDataException("Expected a network welcome packet.");
            int playerId = BinaryPrimitives.ReadInt32LittleEndian(welcome.Payload.Span);
            if (playerId <= 0)
                throw new InvalidDataException("Invalid network player ID.");

            Volatile.Write(ref _assignedPlayer, playerId);
            connected = true;
            using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var outbound = SendAsync(connection, _clientInputs.Reader, disconnected.Token);
            var inbound = ReceiveSnapshotsAsync(connection, disconnected.Token);
            try
            {
                await await Task.WhenAny(inbound, outbound);
            }
            finally
            {
                disconnected.Cancel();
                try { await Task.WhenAll(inbound, outbound); }
                catch (Exception exception) when (exception is IOException or InvalidDataException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or SocketException or ArgumentException or TimeoutException or InvalidOperationException or OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                Volatile.Write(ref _error, exception.Message);
        }
        finally
        {
            if (connected && !cancellationToken.IsCancellationRequested)
                Volatile.Write(ref _disconnected, 1);
        }
    }

    private async ValueTask<INetworkConnection> ConnectWithRetryAsync(string address, int port, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await _transport.ConnectAsync(address, port, _settings, cancellationToken);
            }
            catch (Exception exception) when (attempt < 120 && exception is SocketException or IOException or TimeoutException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }
    }

    private async Task ReceiveSnapshotsAsync(INetworkConnection connection, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var packet = await connection.ReceiveAsync(cancellationToken);
            if (packet.Kind != NetworkPacketKind.Snapshot || packet.Payload.Length > _settings.MaxStateBytes || packet.Tick < 0)
                throw new InvalidDataException("Expected a scene snapshot.");
            var (states, players) = SceneNetworkSnapshot.Decode(packet.Payload);
            Interlocked.Increment(ref _snapshotsReceived);
            Interlocked.Add(ref _bytesReceived, packet.Payload.Length);
            Interlocked.Exchange(ref _received, new Update(packet.Tick, states, players));
        }
    }

    private static T? Enabled<T>(GameObject gameObject) where T : Component =>
        gameObject.GetComponent<T>() is { Enabled: true } component ? component : null;

    private Dictionary<int, SceneNetworkEntityState> CaptureSnapshot()
    {
        var states = new Dictionary<int, SceneNetworkEntityState>(_entities.Count);
        foreach (var (id, entity) in _entities)
        {
            var transform = entity.Transform;
            states.Add(id, new SceneNetworkEntityState(
                entity.HasPose ? new SceneNetworkPose(transform.Position, entity.Rotation ? transform.Rotation : Quaternion.Identity) : null,
                entity.Settings?.SynchronizeScale == true ? transform.LocalScale : null,
                entity.Visibility is not null || entity.OwnerOnly ? transform.Owner.Active : null,
                entity.Mixer is { } mixer ? SceneNetworkAnimation.Capture(mixer) : null,
                _identities[id].PresentationState));
        }
        return states;
    }

    private void PublishStatistics()
    {
        foreach (var statistics in _statistics)
        {
            statistics.SnapshotsSent = Interlocked.Read(ref _snapshotsSent);
            statistics.SnapshotsReceived = Interlocked.Read(ref _snapshotsReceived);
            statistics.PayloadBytesSent = Interlocked.Read(ref _bytesSent);
            statistics.PayloadBytesReceived = Interlocked.Read(ref _bytesReceived);
        }
    }

    private void BindBody(NetworkRigidbody networkBody)
    {
        GameObject owner = networkBody.Owner;
        Rigidbody? generatedBody = null;
        BoxCollider? generatedCollider = null;
        if (owner.GetComponent<Rigidbody>() is null)
        {
            generatedBody = owner.AddComponent(new Rigidbody
            {
                Kind = networkBody.IsStatic ? RigidBodyKind.Static : RigidBodyKind.Dynamic
            });
        }
        try
        {
            if (!owner.Components.OfType<Collider>().Any(collider => collider.Enabled))
            {
                Vector3 halfSize = networkBody.HalfSize;
                if (!float.IsFinite(halfSize.X) || !float.IsFinite(halfSize.Y) || !float.IsFinite(halfSize.Z)
                    || halfSize.X <= 0f || halfSize.Y <= 0f || halfSize.Z <= 0f)
                    throw new InvalidOperationException("NetworkRigidbody box half-size must be finite and positive.");
                generatedCollider = owner.AddComponent(new BoxCollider { Size = halfSize * 2f });
            }
            _generatedBodies.Add(networkBody, (generatedBody, generatedCollider));
            networkBody.BindVelocity(velocity => ApplyVelocity(networkBody, velocity, required: true));
            if (!networkBody.IsStatic && (generatedBody is not null || networkBody.InitialVelocity != Vector3.Zero))
                ApplyVelocity(networkBody, networkBody.InitialVelocity, required: false);
        }
        catch
        {
            _generatedBodies.Remove(networkBody);
            networkBody.BindVelocity(null);
            if (generatedCollider is not null)
                owner.RemoveComponent(generatedCollider);
            if (generatedBody is not null)
                owner.RemoveComponent(generatedBody);
            throw;
        }
    }

    private void ApplyVelocity(NetworkRigidbody networkBody, Vector3 velocity, bool required)
    {
        if (_physics.TryGetBodyHandle(networkBody.Owner, out var handle))
        {
            var angularVelocity = _physics.World.GetBodyAngularVelocity(handle);
            _physics.World.SetBodyVelocity(handle, velocity, angularVelocity);
        }
        else if (required)
            throw new InvalidOperationException("No active dynamic or kinematic Bepu body is available.");
    }

    private void UnbindBody(NetworkRigidbody body)
    {
        if (!_generatedBodies.Remove(body, out var generated))
            return;
        body.BindVelocity(null);
        if (generated.Collider?.Owner is { } colliderOwner)
            colliderOwner.RemoveComponent(generated.Collider);
        if (generated.Body?.Owner is { } bodyOwner)
            bodyOwner.RemoveComponent(generated.Body);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Dispose();
        foreach (int player in _players.Keys.ToArray())
            RemovePlayer(player);
        foreach (var entity in _entities.Values)
        {
            if (entity.Body is { } body)
                UnbindBody(body);
            if (Mode == NetworkMode.Client)
                entity.Transform.ClearRenderPose();
        }
        foreach (var (gameObject, active) in _initialObserverActivity)
            gameObject.Active = active;
        _stop.Dispose();
        Manager.BindInputSender(null);
        Manager.LocalPlayerId = 0;
        Manager.Status = "Offline";
    }
}
