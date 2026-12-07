using System.Buffers.Binary;
using System.Net.Sockets;

namespace Engine.Core.Networking;

public enum NetworkPacketKind : byte
{
    Welcome = 1,
    Input,
    Frame,
    Snapshot,
    OwnerState
}

public readonly record struct NetworkPacket(NetworkPacketKind Kind, long Tick, ReadOnlyMemory<byte> Payload);

public sealed class NetworkConnection : INetworkConnection
{
    public const int MaxOwnerStateBytes = 1200;

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _send = new(1);
    private readonly SemaphoreSlim _receive = new(1);

    public NetworkConnection(TcpClient client, NetworkSettings? settings = null)
    {
        Settings = settings ?? new NetworkSettings();
        Settings.Validate();
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _client.NoDelay = true;
        _stream = _client.GetStream();
    }

    public NetworkSettings Settings { get; }

    public static async Task<NetworkConnection> ConnectAsync(string host, int port, NetworkSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            return new NetworkConnection(client, settings);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async ValueTask SendAsync(NetworkPacket packet, CancellationToken cancellationToken = default)
    {
        Validate(packet.Kind, packet.Tick, packet.Payload.Length);
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var header = new byte[13];
            header[0] = (byte)packet.Kind;
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), packet.Tick);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(9), packet.Payload.Length);
            await _stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(packet.Payload, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            _send.Release();
        }
    }

    public async ValueTask<NetworkPacket> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        await _receive.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var header = new byte[13];
            await _stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            var kind = (NetworkPacketKind)header[0];
            var tick = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(1));
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(9));
            Validate(kind, tick, length);
            var payload = new byte[length];
            await _stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            return new NetworkPacket(kind, tick, payload);
        }
        catch
        {
            Dispose();
            throw;
        }
        finally
        {
            _receive.Release();
        }
    }

    public void Dispose() => _client.Dispose();

    private void Validate(NetworkPacketKind kind, long tick, int length)
    {
        var maxLength = kind switch
        {
            NetworkPacketKind.Welcome => sizeof(int),
            NetworkPacketKind.Input => Settings.MaxInputBytes,
            NetworkPacketKind.Frame => Settings.MaxPlayers * (2 * sizeof(int) + Settings.MaxInputBytes),
            NetworkPacketKind.Snapshot => Settings.MaxStateBytes,
            NetworkPacketKind.OwnerState => Math.Min(Settings.MaxStateBytes, MaxOwnerStateBytes),
            _ => -1
        };
        if (tick < 0 || length < 0 || length > maxLength || kind == NetworkPacketKind.Welcome && length != sizeof(int))
            throw new InvalidDataException("Invalid network packet header.");
    }
}
