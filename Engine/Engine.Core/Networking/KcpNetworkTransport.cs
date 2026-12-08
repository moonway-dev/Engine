using System.Net;
using System.Net.Sockets;

namespace Engine.Core.Networking;

public sealed class KcpNetworkTransport : INetworkTransport
{
    public KcpNetworkTransport() : this(new KcpTransportSettings()) { }

    public KcpNetworkTransport(KcpTransportSettings settings)
    {
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        Settings.Validate();
    }

    public KcpTransportSettings Settings { get; }
    public int Port => Settings.Port;

    public INetworkListener Listen(string address, int port, NetworkSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        IPAddress ip = address is "*" or "0.0.0.0" ? IPAddress.Any
            : address.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback
            : IPAddress.Parse(address);
        var binding = new IPEndPoint(ip, port);
        var endpoint = new KcpEndpoint(Settings, settings);
        try
        {
            endpoint.Listen(binding);
            return endpoint;
        }
        catch
        {
            endpoint.Dispose();
            throw;
        }
    }

    public async ValueTask<INetworkConnection> ConnectAsync(string address, int port, NetworkSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IPAddress.TryParse(address, out IPAddress? ip))
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(address, cancellationToken).ConfigureAwait(false);
            ip = addresses.FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetworkV6)
                ?? throw new SocketException((int)SocketError.HostNotFound);
        }
        var endpoint = new KcpEndpoint(Settings, settings);
        try
        {
            endpoint.Connect(ip, (ushort)port);
            return await endpoint.Connected.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            endpoint.Dispose();
            throw;
        }
    }
}
