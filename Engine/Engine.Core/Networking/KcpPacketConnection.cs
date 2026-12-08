using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace Engine.Core.Networking;

internal sealed class KcpPacketConnection(KcpEndpoint endpoint, int id, NetworkSettings settings) : INetworkConnection
{
    private const int ChunkBytes = 1024;
    private readonly SemaphoreSlim _send = new(1);
    private readonly Channel<NetworkPacket> _incoming = Channel.CreateBounded<NetworkPacket>(32);
    private readonly long _maxQueuedBytes = 2L * Math.Max(settings.MaxStateBytes,
        settings.MaxPlayers * (2 * sizeof(int) + settings.MaxInputBytes));
    private long _queuedBytes;
    private NetworkPacketHeader _header;
    private byte[]? _payload;
    private int _received;

    public int Id { get; } = id;

    public async ValueTask SendAsync(NetworkPacket packet, CancellationToken cancellationToken = default)
    {
        byte[] header = NetworkPacketHeader.Encode(packet, settings);
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await endpoint.SendAsync(this, new ArraySegment<byte>(header), cancellationToken).ConfigureAwait(false);
            for (int offset = 0; offset < packet.Payload.Length; offset += ChunkBytes)
            {
                ReadOnlyMemory<byte> chunk = packet.Payload.Slice(offset, Math.Min(ChunkBytes, packet.Payload.Length - offset));
                if (!MemoryMarshal.TryGetArray(chunk, out ArraySegment<byte> data))
                    data = new ArraySegment<byte>(chunk.ToArray());
                await endpoint.SendAsync(this, data, cancellationToken).ConfigureAwait(false);
            }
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
        try
        {
            NetworkPacket packet = await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Add(ref _queuedBytes, -packet.Payload.Length);
            return packet;
        }
        catch (ChannelClosedException exception)
        {
            throw new EndOfStreamException("The KCP connection is closed.", exception.InnerException);
        }
    }

    internal void ReceiveChunk(ArraySegment<byte> data)
    {
        if (_payload is null)
        {
            _header = NetworkPacketHeader.Decode(data.AsSpan(), settings);
            if (_header.Length == 0)
                Publish([]);
            else
                _payload = new byte[_header.Length];
            return;
        }

        if (data.Count == 0 || data.Count > ChunkBytes || data.Count > _payload.Length - _received)
            throw new InvalidDataException("Invalid KCP packet chunk.");
        data.AsSpan().CopyTo(_payload.AsSpan(_received));
        _received += data.Count;
        if (_received == _payload.Length)
        {
            byte[] payload = _payload;
            _payload = null;
            _received = 0;
            Publish(payload);
        }
    }

    private void Publish(byte[] bytes)
    {
        if (Interlocked.Add(ref _queuedBytes, bytes.Length) > _maxQueuedBytes
            || !_incoming.Writer.TryWrite(new NetworkPacket(_header.Kind, _header.Tick, bytes)))
        {
            Interlocked.Add(ref _queuedBytes, -bytes.Length);
            throw new InvalidDataException("The KCP receive queue is full.");
        }
    }

    internal void Close(Exception? error)
    {
        _payload = null;
        _incoming.Writer.TryComplete(error);
    }

    public void Dispose() => endpoint.Disconnect(this);
}
