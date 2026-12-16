using System.Runtime.InteropServices;
using System.Threading.Channels;
using Steamworks;

namespace Engine.Core.Networking;

public sealed class SteamNetworkTransport : INetworkTransport
{
    public uint AppId { get; init; } = 480;
    public int VirtualPort { get; init; } = 7777;
    public int ConnectTimeoutSeconds { get; init; } = 30;
    public int Port => VirtualPort;
    public static ulong LocalSteamId => SteamEndpoint.LocalSteamId;

    public INetworkListener Listen(string address, int port, NetworkSettings settings)
    {
        settings.Validate();
        var endpoint = new SteamEndpoint(AppId, port, settings);
        try { endpoint.Listen(); return endpoint; }
        catch { endpoint.Dispose(); throw; }
    }

    public async ValueTask<INetworkConnection> ConnectAsync(string address, int port, NetworkSettings settings,
        CancellationToken cancellationToken = default)
    {
        settings.Validate();
        cancellationToken.ThrowIfCancellationRequested();
        if (!ulong.TryParse(address, out ulong steamId) || steamId == 0)
            throw new ArgumentException("Enter the host's 64-bit SteamID as the server address.", nameof(address));
        var endpoint = new SteamEndpoint(AppId, port, settings);
        try
        {
            endpoint.Connect(steamId);
            return await endpoint.Connected.WaitAsync(TimeSpan.FromSeconds(Math.Clamp(ConnectTimeoutSeconds, 1, 300)), cancellationToken).ConfigureAwait(false);
        }
        catch { endpoint.Dispose(); throw; }
    }
}

internal sealed class SteamEndpoint : INetworkListener
{
    private readonly object _gate = SteamPlatform.Gate;
    private readonly int _port;
    private readonly NetworkSettings _settings;
    private readonly Channel<SteamPacketConnection> _accepted;
    private readonly Dictionary<HSteamNetConnection, SteamPacketConnection> _connections = [];
    private readonly TaskCompletionSource<INetworkConnection> _connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly PeriodicTimer _timer = new(TimeSpan.FromMilliseconds(10));
    private readonly Callback<SteamNetConnectionStatusChangedCallback_t> _callback;
    private HSteamListenSocket _listener = HSteamListenSocket.Invalid;
    private HSteamNetConnection _outgoing = HSteamNetConnection.Invalid;
    private bool _closed;
    private Task? _pump;
    private readonly TaskCompletionSource _closeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closeScheduled;

    public static ulong LocalSteamId => SteamPlatform.LocalSteamId;
    public Task<INetworkConnection> Connected => _connected.Task;

    public SteamEndpoint(uint appId, int port, NetworkSettings settings)
    {
        if (appId == 0 || port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(appId), "Steam App ID and virtual port must be valid.");
        _port = port;
        _settings = settings;
        _accepted = Channel.CreateBounded<SteamPacketConnection>(settings.MaxPlayers);
        SteamPlatform.AcquireEndpoint(appId);
        try
        {
            lock (_gate) _callback = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnStatusChanged);
        }
        catch { SteamPlatform.ReleaseEndpoint(); throw; }
    }

    public void Listen()
    {
        lock (_gate)
        {
            _listener = SteamNetworkingSockets.CreateListenSocketP2P(_port, 0, []);
            if (_listener == HSteamListenSocket.Invalid) throw new IOException("Could not create the Steam P2P listener.");
            SteamPlatform.SetHost(_port);
            _pump = Task.Run(PumpAsync);
        }
    }

    public void Connect(ulong steamId)
    {
        lock (_gate)
        {
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID64(steamId);
            _outgoing = SteamNetworkingSockets.ConnectP2P(ref identity, _port, 0, []);
            if (_outgoing == HSteamNetConnection.Invalid) throw new IOException("Could not start the Steam P2P connection.");
            _pump = Task.Run(PumpAsync);
        }
    }

    public async ValueTask<INetworkConnection> AcceptAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            SteamPacketConnection peer;
            try { peer = await _accepted.Reader.ReadAsync(cancellationToken).ConfigureAwait(false); }
            catch (ChannelClosedException ex) { throw new IOException("The Steam listener is closed.", ex); }
            lock (_gate)
            {
                if (_closed) throw new IOException("The Steam listener is closed.");
                if (_connections.TryGetValue(peer.Handle, out var current) && current == peer) return peer;
            }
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
                    if (_closed) return;
                    foreach (var connection in _connections.Values.ToArray())
                        Receive(connection);
                }
            } while (await _timer.WaitForNextTickAsync().ConfigureAwait(false));
        }
        catch (Exception ex) { _ = Task.Run(() => Close(ex)); }
    }

    private void OnStatusChanged(SteamNetConnectionStatusChangedCallback_t status)
    {
        if (_closed) return;
        var handle = status.m_hConn;
        if (handle != _outgoing && !_connections.ContainsKey(handle) &&
            (_listener == HSteamListenSocket.Invalid || status.m_info.m_hListenSocket != _listener)) return;
        switch (status.m_info.m_eState)
        {
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting:
                if (status.m_info.m_hListenSocket == _listener && _listener != HSteamListenSocket.Invalid)
                {
                    if (_connections.Count >= _settings.MaxPlayers || SteamNetworkingSockets.AcceptConnection(handle) != EResult.k_EResultOK)
                        SteamNetworkingSockets.CloseConnection(handle, 0, "Server full or connection rejected", false);
                }
                break;
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected:
                if (_connections.ContainsKey(handle)) break;
                var peer = new SteamPacketConnection(this, handle, _settings, handle == _outgoing);
                _connections.Add(handle, peer);
                if (handle == _outgoing) _connected.TrySetResult(peer);
                else if (!_accepted.Writer.TryWrite(peer)) Disconnect(peer, new IOException("Steam accept queue is full."));
                break;
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer:
            case ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally:
                var error = new IOException($"Steam connection closed: {status.m_info.m_szEndDebug}");
                if (_connections.TryGetValue(handle, out var existing)) Disconnect(existing, error);
                else
                {
                    SteamNetworkingSockets.CloseConnection(handle, 0, "", false);
                    if (handle == _outgoing) _connected.TrySetException(error);
                }
                break;
        }
    }

    private void Receive(SteamPacketConnection connection)
    {
        var messages = new IntPtr[1];
        for (int i = 0; i < 32 && !connection.IsBackpressured; i++)
        {
            int count = SteamNetworkingSockets.ReceiveMessagesOnConnection(connection.Handle, messages, 1);
            if (count < 0) { Disconnect(connection, new IOException("Steam receive failed.")); return; }
            if (count == 0) return;
            try
            {
                if (!_connections.ContainsKey(connection.Handle)) continue;
                var message = SteamNetworkingMessage_t.FromIntPtr(messages[0]);
                if (message.m_cbSize <= 0 || message.m_cbSize > SteamPacketConnection.ChunkBytes)
                    throw new InvalidDataException("Invalid Steam packet chunk size.");
                var data = new byte[message.m_cbSize];
                Marshal.Copy(message.m_pData, data, 0, data.Length);
                connection.ReceiveChunk(data);
            }
            catch (InvalidDataException ex) { Disconnect(connection, ex); }
            finally { SteamNetworkingMessage_t.Release(messages[0]); }
        }
    }

    internal async ValueTask SendAsync(SteamPacketConnection connection, byte[] data, CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + 10000;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EResult result;
            lock (_gate)
            {
                if (_closed || !_connections.TryGetValue(connection.Handle, out var current) || current != connection)
                    throw new IOException("The Steam connection is closed.");
                var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
                try { result = SteamNetworkingSockets.SendMessageToConnection(connection.Handle, pinned.AddrOfPinnedObject(), (uint)data.Length, Constants.k_nSteamNetworkingSend_ReliableNoNagle, out _); }
                finally { pinned.Free(); }
            }
            if (result == EResult.k_EResultOK) return;
            if (result != EResult.k_EResultLimitExceeded) throw new IOException($"Steam send failed: {result}.");
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("Steam send queue remained full.");
            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }
    }

    internal void Disconnect(SteamPacketConnection peer, Exception? error = null)
    {
        if (!Monitor.TryEnter(_gate, TimeSpan.FromSeconds(2)))
        {
            _ = Task.Run(() => { lock (_gate) Disconnect(peer, error); });
            return;
        }
        bool closeEndpoint = false;
        try
        {
            if (_connections.Remove(peer.Handle))
            {
                SteamNetworkingSockets.CloseConnection(peer.Handle, 0, "", false);
                peer.Close(error);
                closeEndpoint = peer.OwnsEndpoint;
            }
        }
        finally { Monitor.Exit(_gate); }
        if (closeEndpoint)
        {
            if (Monitor.IsEntered(_gate)) _ = Task.Run(() => Close(error));
            else Close(error);
        }
    }

    private void Close(Exception? error)
    {
        if (Interlocked.Exchange(ref _closeScheduled, 1) == 0)
            _ = Task.Run(() => CloseCore(error));
        if (Monitor.IsEntered(_gate))
            return;
        _closeCompletion.Task.Wait(TimeSpan.FromSeconds(2));
    }

    private void CloseCore(Exception? error)
    {
        Task? pump;
        lock (_gate)
        {
            _closed = true;
            _timer.Dispose();
            _accepted.Writer.TryComplete(error);
            _connected.TrySetException(error ?? new IOException("Steam endpoint closed."));
            pump = _pump;
        }
        try
        {
            if (pump is not null)
            {
                try { pump.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { }
            }
            lock (_gate)
            {
                foreach (var peer in _connections.Values)
                {
                    SteamNetworkingSockets.CloseConnection(peer.Handle, 0, "", false);
                    peer.Close(error);
                }
                _connections.Clear();
                if (_outgoing != HSteamNetConnection.Invalid) SteamNetworkingSockets.CloseConnection(_outgoing, 0, "", false);
                if (_listener != HSteamListenSocket.Invalid)
                {
                    SteamPlatform.ClearHost();
                    SteamNetworkingSockets.CloseListenSocket(_listener);
                }
                _callback.Dispose();
            }
            SteamPlatform.ReleaseEndpoint();
        }
        finally { _closeCompletion.TrySetResult(); }
    }

    internal void FlushPending(SteamPacketConnection peer)
    {
        lock (_gate)
        {
            if (!_closed && _connections.TryGetValue(peer.Handle, out var current) && current == peer)
                peer.FlushPending();
        }
    }

    public void Dispose() => Close(null);
}

internal sealed class SteamPacketConnection(SteamEndpoint endpoint, HSteamNetConnection handle, NetworkSettings settings, bool ownsEndpoint) : INetworkConnection
{
    internal const int ChunkBytes = 64 * 1024;
    private readonly SemaphoreSlim _send = new(1);
    private readonly Channel<NetworkPacket> _incoming = Channel.CreateBounded<NetworkPacket>(32);
    private readonly long _queueLimit = 2L * Math.Max(settings.MaxStateBytes, settings.MaxPlayers * (2 * sizeof(int) + settings.MaxInputBytes));
    private long _queued;
    private NetworkPacketHeader _header;
    private byte[]? _payload;
    private int _received;
    private NetworkPacket? _pending;
    internal bool IsBackpressured => _pending is not null;
    internal HSteamNetConnection Handle { get; } = handle;
    internal bool OwnsEndpoint { get; } = ownsEndpoint;

    public async ValueTask SendAsync(NetworkPacket packet, CancellationToken cancellationToken = default)
    {
        byte[] header = NetworkPacketHeader.Encode(packet, settings);
        await _send.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await endpoint.SendAsync(this, header, cancellationToken).ConfigureAwait(false);
            for (int offset = 0; offset < packet.Payload.Length; offset += ChunkBytes)
                await endpoint.SendAsync(this, packet.Payload.Slice(offset, Math.Min(ChunkBytes, packet.Payload.Length - offset)).ToArray(), cancellationToken).ConfigureAwait(false);
        }
        catch { Dispose(); throw; }
        finally { _send.Release(); }
    }

    public async ValueTask<NetworkPacket> ReceiveAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var packet = await _incoming.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Add(ref _queued, -packet.Payload.Length);
            endpoint.FlushPending(this);
            return packet;
        }
        catch (ChannelClosedException ex) { throw new EndOfStreamException("The Steam connection is closed.", ex.InnerException); }
    }

    internal void ReceiveChunk(byte[] data)
    {
        if (_payload is null)
        {
            _header = NetworkPacketHeader.Decode(data, settings);
            if (_header.Length == 0) Publish([]);
            else _payload = new byte[_header.Length];
            return;
        }
        if (data.Length > _payload.Length - _received) throw new InvalidDataException("Invalid Steam packet chunk.");
        data.CopyTo(_payload, _received);
        _received += data.Length;
        if (_received == _payload.Length)
        {
            var payload = _payload;
            _payload = null;
            _received = 0;
            Publish(payload);
        }
    }

    private void Publish(byte[] data)
    {
        var packet = new NetworkPacket(_header.Kind, _header.Tick, data);
        if (Interlocked.Add(ref _queued, data.Length) > _queueLimit || !_incoming.Writer.TryWrite(packet))
        {
            Interlocked.Add(ref _queued, -data.Length);
            _pending = packet;
        }
    }

    internal void FlushPending()
    {
        if (_pending is not { } packet) return;
        if (Interlocked.Add(ref _queued, packet.Payload.Length) > _queueLimit || !_incoming.Writer.TryWrite(packet))
        {
            Interlocked.Add(ref _queued, -packet.Payload.Length);
            return;
        }
        _pending = null;
    }

    internal void Close(Exception? error) => _incoming.Writer.TryComplete(error);
    public void Dispose() => endpoint.Disconnect(this);
}
