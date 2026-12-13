using System.Buffers.Binary;
using System.Collections.ObjectModel;

namespace Engine.Core.Networking;

public sealed class NetworkServer
{
    private readonly HashSet<int> _players = new();
    private readonly SortedDictionary<long, Dictionary<int, ReadOnlyMemory<byte>>> _pending = new();
    private int _nextPlayer;

    public NetworkServer(INetworkSimulation simulation, NetworkSettings? settings = null)
    {
        Timeline = new NetworkTimeline(simulation, settings);
    }

    public NetworkTimeline Timeline { get; }

    public NetworkPacket Join(out int playerId)
    {
        if (_players.Count >= Timeline.Settings.MaxPlayers)
            throw new InvalidOperationException("The session is full.");
        playerId = checked(++_nextPlayer);
        _players.Add(playerId);
        var payload = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(payload, playerId);
        return new NetworkPacket(NetworkPacketKind.Welcome, Timeline.Tick, payload);
    }

    public bool Leave(int playerId)
    {
        foreach (var inputs in _pending.Values)
            inputs.Remove(playerId);
        return _players.Remove(playerId);
    }

    public bool Submit(int playerId, NetworkPacket packet)
    {
        if (packet.Kind != NetworkPacketKind.Input || !_players.Contains(playerId)
            || packet.Tick <= Timeline.Tick || packet.Tick - Timeline.Tick > Timeline.Settings.HistoryTicks
            || packet.Payload.Length > Timeline.Settings.MaxInputBytes)
            return false;

        if (!_pending.TryGetValue(packet.Tick, out var inputs))
            _pending.Add(packet.Tick, inputs = new());
        return inputs.TryAdd(playerId, packet.Payload.ToArray());
    }

    public IReadOnlyList<NetworkPacket> Advance(TimeSpan elapsed)
    {
        var packets = new List<NetworkPacket>();
        Timeline.Advance(elapsed, tick =>
        {
            var inputs = _pending.GetValueOrDefault(tick) ?? new();
            packets.Add(NetworkFrameCodec.Encode(tick, inputs));
            return new NetworkFrame(tick, inputs);
        });
        while (_pending.Count > 0 && _pending.First().Key <= Timeline.Tick)
            _pending.Remove(_pending.First().Key);
        return packets;
    }

    public NetworkPacket Snapshot()
    {
        var snapshot = Timeline.CaptureSnapshot();
        return new NetworkPacket(NetworkPacketKind.Snapshot, snapshot.Tick, snapshot.State);
    }
}

public sealed class NetworkClient
{
    private readonly SortedDictionary<long, ReadOnlyMemory<byte>> _inputs = new();
    private long _joinTick;
    private bool _ready;

    public NetworkClient(INetworkSimulation simulation, NetworkSettings? settings = null)
    {
        Timeline = new NetworkTimeline(simulation, settings);
    }

    public NetworkTimeline Timeline { get; }
    public int PlayerId { get; private set; }
    public bool IsReady => _ready;

    public NetworkPacket CreateInput(ReadOnlySpan<byte> input)
    {
        if (PlayerId <= 0 || !_ready)
            throw new InvalidOperationException("The client needs the initial session snapshot before sending input.");
        if (input.Length > Timeline.Settings.MaxInputBytes)
            throw new ArgumentException("Input exceeds the configured size limit.", nameof(input));
        long tick = Timeline.InputTick;
        if (_inputs.ContainsKey(tick))
            throw new InvalidOperationException("An input has already been created for this tick.");
        byte[] payload = input.ToArray();
        _inputs.Add(tick, payload);
        return new NetworkPacket(NetworkPacketKind.Input, tick, payload);
    }

    public void Apply(NetworkPacket packet)
    {
        switch (packet.Kind)
        {
            case NetworkPacketKind.Welcome when PlayerId == 0 && packet.Payload.Length == sizeof(int):
                int playerId = BinaryPrimitives.ReadInt32LittleEndian(packet.Payload.Span);
                if (playerId <= 0 || packet.Tick < 0)
                    throw new InvalidDataException("Invalid player ID.");
                PlayerId = playerId;
                _joinTick = packet.Tick;
                _ready = packet.Tick == 0;
                break;
            case NetworkPacketKind.Frame when PlayerId > 0 && _ready:
                Timeline.ApplyAuthoritativeFrame(NetworkFrameCodec.Decode(packet, Timeline.Settings));
                break;
            case NetworkPacketKind.Snapshot when PlayerId > 0:
                if (!_ready && packet.Tick < _joinTick)
                    throw new InvalidDataException("The initial snapshot predates the session welcome.");
                Timeline.ApplySnapshot(new NetworkSnapshot(packet.Tick, packet.Payload));
                _ready = true;
                break;
            default:
                throw new InvalidDataException("Unexpected network packet.");
        }
    }

    public int Advance(TimeSpan elapsed)
    {
        if (PlayerId <= 0 || !_ready)
            throw new InvalidOperationException("The client needs the initial session snapshot before advancing.");
        int count = Timeline.Advance(elapsed, tick =>
        {
            var inputs = new Dictionary<int, ReadOnlyMemory<byte>>();
            if (_inputs.TryGetValue(tick, out var input))
                inputs.Add(PlayerId, input);
            return new NetworkFrame(tick, inputs);
        });
        while (_inputs.Count > 0 && _inputs.First().Key <= Timeline.Tick)
            _inputs.Remove(_inputs.First().Key);
        return count;
    }
}

internal static class NetworkFrameCodec
{
    private const int HeaderSize = 2 * sizeof(int);

    internal static NetworkPacket Encode(long tick, Dictionary<int, ReadOnlyMemory<byte>> inputs)
    {
        var payload = new byte[inputs.Values.Sum(input => HeaderSize + input.Length)];
        var destination = payload.AsSpan();
        foreach (var (player, input) in inputs.OrderBy(entry => entry.Key))
        {
            BinaryPrimitives.WriteInt32LittleEndian(destination, player);
            BinaryPrimitives.WriteInt32LittleEndian(destination[sizeof(int)..], input.Length);
            input.Span.CopyTo(destination[HeaderSize..]);
            destination = destination[(HeaderSize + input.Length)..];
        }
        return new NetworkPacket(NetworkPacketKind.Frame, tick, payload);
    }

    internal static NetworkFrame Decode(NetworkPacket packet, NetworkSettings settings)
    {
        var data = packet.Payload.Span;
        var inputs = new Dictionary<int, ReadOnlyMemory<byte>>();
        int offset = 0;
        while (offset < data.Length)
        {
            if (data.Length - offset < HeaderSize || inputs.Count >= settings.MaxPlayers)
                throw new InvalidDataException("Invalid frame payload.");
            int player = BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
            int length = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + sizeof(int))..]);
            offset += HeaderSize;
            if (player <= 0 || length < 0 || length > settings.MaxInputBytes || length > data.Length - offset
                || !inputs.TryAdd(player, packet.Payload.Slice(offset, length)))
                throw new InvalidDataException("Invalid frame input.");
            offset += length;
        }
        return new NetworkFrame(packet.Tick, new ReadOnlyDictionary<int, ReadOnlyMemory<byte>>(inputs));
    }
}
