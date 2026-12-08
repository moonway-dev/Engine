using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using kcp2k;

namespace Engine.Core.Networking;

internal sealed class KcpEndpoint : INetworkListener
{
    private readonly object _gate = new();
    private readonly KcpTransportSettings _options;
    private readonly NetworkSettings _settings;
    private readonly Channel<KcpPacketConnection> _accepted;
    private readonly Dictionary<int, KcpPacketConnection> _peers = [];
    private readonly PeriodicTimer _timer;
    private readonly int _sendLimit;
    private readonly TaskCompletionSource<INetworkConnection> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource? _sendProgress;
    private BoundServer? _server;
    private KcpClient? _client;
    private bool _closed;

    public KcpEndpoint(KcpTransportSettings options, NetworkSettings settings)
    {
        _options = options;
        _settings = settings;
        _accepted = Channel.CreateBounded<KcpPacketConnection>(settings.MaxPlayers);
        _timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Min(options.Interval, 10)));
        _sendLimit = Math.Min(options.SendWindowSize, 256);
    }

    public Task<INetworkConnection> Connected => _connected.Task;

    public void Listen(IPEndPoint binding)
    {
        _server = new BoundServer(OnConnected, OnData, OnDisconnected, OnError,
            Configure(binding.AddressFamily == AddressFamily.InterNetworkV6));
        _server.Bind(binding);
        _ = Task.Run(PumpAsync);
    }

    public void Connect(IPAddress address, ushort port)
    {
        _client = new KcpClient(() => OnConnected(0), (data, channel) => OnData(0, data, channel),
            () => OnDisconnected(0), (error, reason) => OnError(0, error, reason), Configure(false));
        _client.Connect(address.ToString(), port);
        _ = Task.Run(PumpAsync);
    }

    private KcpConfig Configure(bool ipv6) => new(
        DualMode: ipv6,
        NoDelay: _options.NoDelay,
        Interval: (uint)_options.Interval,
        FastResend: _options.FastResend,
        CongestionWindow: _options.CongestionWindow,
        SendWindowSize: (uint)_options.SendWindowSize,
        ReceiveWindowSize: (uint)_options.ReceiveWindowSize,
        Timeout: _options.Timeout);

    public async ValueTask<INetworkConnection> AcceptAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            KcpPacketConnection peer;
            try
            {
                peer = await _accepted.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException exception)
            {
                throw new IOException("The KCP listener is closed.", exception.InnerException);
            }
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                if (IsActive(peer))
                    return peer;
            }
        }
    }

    internal async ValueTask SendAsync(KcpPacketConnection connection, ArraySegment<byte> data,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task progress;
            lock (_gate)
            {
                if (_closed || !IsActive(connection))
                    throw new IOException("The KCP connection is closed.");
                KcpPeer? peer = _client;
                if (peer is null && _server!.connections.TryGetValue(connection.Id, out KcpServerConnection? serverPeer))
                    peer = serverPeer;
                if (peer is null)
                    throw new IOException("The KCP connection is closed.");
                if (peer.SendQueueCount + peer.SendBufferCount < _sendLimit)
                {
                    peer.SendData(data, KcpChannel.Reliable);
                    return;
                }
                progress = (_sendProgress ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
            }
            await progress.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PumpAsync()
    {
        try
        {
            do
            {
                lock (_gate)
                {
                    if (_closed)
                        return;
                    _server?.Tick();
                    _client?.Tick();
                    SignalSendProgress();
                }
            }
            while (await _timer.WaitForNextTickAsync().ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            lock (_gate)
                Close(exception);
        }
    }

    private bool IsActive(KcpPacketConnection peer) =>
        _peers.TryGetValue(peer.Id, out KcpPacketConnection? current) && ReferenceEquals(peer, current);

    private void OnConnected(int id)
    {
        if (_peers.Count >= _settings.MaxPlayers)
        {
            _server!.Disconnect(id);
            return;
        }
        var connection = new KcpPacketConnection(this, id, _settings);
        _peers.Add(id, connection);
        if (_client is not null)
            _connected.TrySetResult(connection);
        else if (!_accepted.Writer.TryWrite(connection))
            DisconnectPeer(id, null);
    }

    private void OnData(int id, ArraySegment<byte> data, KcpChannel channel)
    {
        if (channel != KcpChannel.Reliable || !_peers.TryGetValue(id, out KcpPacketConnection? connection))
            return;
        try
        {
            connection.ReceiveChunk(data);
        }
        catch (InvalidDataException exception)
        {
            DisconnectPeer(id, exception);
        }
    }

    private void OnError(int id, ErrorCode error, string message)
    {
        var exception = new IOException($"KCP {error}: {message}");
        if (_client is not null)
            _connected.TrySetException(exception);
        if (_peers.ContainsKey(id))
            DisconnectPeer(id, exception);
    }

    private void OnDisconnected(int id)
    {
        if (_peers.Remove(id, out KcpPacketConnection? connection))
            connection.Close(null);
        if (_client is not null && !_closed)
        {
            _closed = true;
            _timer.Dispose();
            _connected.TrySetException(new EndOfStreamException("The KCP connection closed before completing the handshake."));
        }
        SignalSendProgress();
    }

    internal void Disconnect(KcpPacketConnection connection)
    {
        lock (_gate)
            if (IsActive(connection))
                DisconnectPeer(connection.Id, null);
    }

    private void DisconnectPeer(int id, Exception? error)
    {
        if (_peers.Remove(id, out KcpPacketConnection? connection))
            connection.Close(error);
        _server?.Disconnect(id);
        _client?.Disconnect();
        SignalSendProgress();
    }

    private void SignalSendProgress()
    {
        _sendProgress?.TrySetResult();
        _sendProgress = null;
    }

    private void Close(Exception? error)
    {
        if (_closed)
            return;
        _closed = true;
        _timer.Dispose();
        _accepted.Writer.TryComplete(error);
        if (_client is not null && error is not null)
            _connected.TrySetException(error);
        foreach (KcpPacketConnection connection in _peers.Values)
            connection.Close(error);
        _peers.Clear();
        SignalSendProgress();
        if (_server is not null)
        {
            foreach (int id in _server.connections.Keys)
                _server.Disconnect(id);
            _server.Stop();
        }
        _client?.Disconnect();
    }

    public void Dispose()
    {
        lock (_gate)
            Close(null);
    }

    private sealed class BoundServer(Action<int> connected, Action<int, ArraySegment<byte>, KcpChannel> received,
        Action<int> disconnected, Action<int, ErrorCode, string> error, KcpConfig options)
        : KcpServer(connected, received, disconnected, error, options)
    {
        public void Bind(IPEndPoint binding)
        {
            var listener = new Socket(binding.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            try
            {
                listener.Bind(binding);
                listener.Blocking = false;
                Common.ConfigureSocketBuffers(listener, config.RecvBufferSize, config.SendBufferSize);
                socket = listener;
            }
            catch
            {
                listener.Dispose();
                throw;
            }
        }
    }
}
