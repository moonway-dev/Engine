using System.Net.Sockets;

namespace Engine.Core.Networking;

public enum NetworkPacketKind : byte
{
    Welcome = 1,
    Input,
    Frame,
    Snapshot,
    OwnerState,
    ScheduledInput,
    SceneInputFrame,
    SceneCapabilities,
    PlayerPrefabSelection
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
        byte[] header = NetworkPacketHeader.Encode(packet, Settings);
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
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
            var bytes = new byte[NetworkPacketHeader.Size];
            await _stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            var header = NetworkPacketHeader.Decode(bytes, Settings);
            var payload = new byte[header.Length];
            await _stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            return new NetworkPacket(header.Kind, header.Tick, payload);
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
}
