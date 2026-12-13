using System.Net;
using System.Net.Sockets;

namespace Engine.Core.Networking;

public interface INetworkConnection : IDisposable
{
    ValueTask SendAsync(NetworkPacket packet, CancellationToken cancellationToken = default);
    ValueTask<NetworkPacket> ReceiveAsync(CancellationToken cancellationToken = default);
}

public interface INetworkListener : IDisposable
{
    ValueTask<INetworkConnection> AcceptAsync(CancellationToken cancellationToken = default);
}

public interface INetworkTransport
{
    int Port => NetworkTransports.DefaultPort;
    INetworkListener Listen(string address, int port, NetworkSettings settings);
    ValueTask<INetworkConnection> ConnectAsync(string address, int port, NetworkSettings settings, CancellationToken cancellationToken = default);
}

public static class NetworkTransports
{
    public const int DefaultPort = 7777;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Func<INetworkTransport>> Factories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Tcp"] = static () => new TcpNetworkTransport(),
        ["Kcp"] = static () => new KcpNetworkTransport(),
        ["Steam"] = static () => new SteamNetworkTransport(),
    };

    public static void Register(string name, Func<INetworkTransport> factory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);
        lock (Gate) Factories[name] = factory;
    }

    public static INetworkTransport Create(string name)
    {
        Func<INetworkTransport> factory;
        lock (Gate)
            if (!Factories.TryGetValue(name, out factory!))
                throw new ArgumentException($"Unknown network transport '{name}'.", nameof(name));
        return factory();
    }

    public static IReadOnlyList<string> Names
    {
        get { lock (Gate) return Factories.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray(); }
    }
}

public sealed class TcpNetworkTransport : INetworkTransport
{
    public int Port { get; init; } = NetworkTransports.DefaultPort;

    public INetworkListener Listen(string address, int port, NetworkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        IPAddress ip = address is "*" or "0.0.0.0" ? IPAddress.Any
            : address.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback
            : IPAddress.Parse(address);
        var listener = new TcpListener(ip, port);
        listener.Start(settings.MaxPlayers);
        return new TcpNetworkListener(listener, settings);
    }

    public async ValueTask<INetworkConnection> ConnectAsync(string address, int port, NetworkSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(address, port, cancellationToken).ConfigureAwait(false);
            return new NetworkConnection(client, settings);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private sealed class TcpNetworkListener(TcpListener listener, NetworkSettings settings) : INetworkListener
    {
        public async ValueTask<INetworkConnection> AcceptAsync(CancellationToken cancellationToken = default)
        {
            var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            try { return new NetworkConnection(client, settings); }
            catch { client.Dispose(); throw; }
        }

        public void Dispose() => listener.Stop();
    }
}
