using Engine.Core.Networking;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Engine.Tests.Core;

public class KcpNetworkTransportTests
{
    [Fact]
    public async Task LoopbackPreservesPacketOrderInBothDirectionsWithMaxSizeSnapshot()
    {
        var endpoint = GetFreeLoopbackEndpoint();
        string address = endpoint.Address.ToString();
        var settings = new NetworkSettings();
        INetworkTransport serverTransport = new KcpNetworkTransport(new KcpTransportSettings { Port = endpoint.Port });
        INetworkTransport clientTransport = new KcpNetworkTransport();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        CancellationToken token = timeout.Token;
        using var listener = serverTransport.Listen(address, endpoint.Port, settings);
        var accept = listener.AcceptAsync(token).AsTask();
        using var client = await clientTransport.ConnectAsync(address, endpoint.Port, settings, token).AsTask().WaitAsync(token);
        using var server = await accept.WaitAsync(token);

        var snapshot = new byte[settings.MaxStateBytes];
        new Random(42).NextBytes(snapshot);
        const long tick = 1L << 33;
        NetworkPacket[] fromServer =
        [
            new(NetworkPacketKind.Welcome, 0, new byte[] { 7, 0, 0, 0 }),
            new(NetworkPacketKind.Snapshot, tick, snapshot),
            new(NetworkPacketKind.Frame, tick + 1, ReadOnlyMemory<byte>.Empty)
        ];
        NetworkPacket[] fromClient =
        [
            new(NetworkPacketKind.Input, tick + 3, new byte[] { 9, 8, 7 }),
            new(NetworkPacketKind.Input, tick + 2, new byte[] { 6, 5 })
        ];

        await Task.WhenAll(
            AssertPacketsReceivedAsync(client, fromServer, token),
            AssertPacketsReceivedAsync(server, fromClient, token),
            SendPacketsAsync(server, fromServer, token),
            SendPacketsAsync(client, fromClient, token)).WaitAsync(token);
    }

    [Fact]
    public async Task PendingAcceptHonorsCancellation()
    {
        var endpoint = GetFreeLoopbackEndpoint();
        INetworkTransport transport = new KcpNetworkTransport();
        using var listener = transport.Listen(endpoint.Address.ToString(), endpoint.Port, new NetworkSettings());
        using var cancellation = new CancellationTokenSource();
        var pending = listener.AcceptAsync(cancellation.Token).AsTask();

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task RemoteDisconnectCompletesPendingReceive()
    {
        IPEndPoint endpoint = GetFreeLoopbackEndpoint();
        var settings = new NetworkSettings();
        INetworkTransport transport = NetworkTransports.Create("kcp");
        using var listener = transport.Listen(endpoint.Address.ToString(), endpoint.Port, settings);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = await transport.ConnectAsync(endpoint.Address.ToString(), endpoint.Port, settings, timeout.Token);
        using var server = await listener.AcceptAsync(timeout.Token);
        Task<NetworkPacket> pending = client.ReceiveAsync(timeout.Token).AsTask();

        server.Dispose();

        await Assert.ThrowsAsync<EndOfStreamException>(() => pending);
    }

    [Fact]
    public void ListenBindsAndDisposalReleasesRequestedUdpPort()
    {
        var endpoint = GetFreeLoopbackEndpoint();
        INetworkTransport transport = new KcpNetworkTransport();
        using (var listener = transport.Listen(endpoint.Address.ToString(), endpoint.Port, new NetworkSettings()))
        using (var probe = CreateUdpSocket())
            Assert.Throws<SocketException>(() => probe.Bind(endpoint));

        using var rebound = CreateUdpSocket();
        rebound.Bind(endpoint);
    }

    private static async Task SendPacketsAsync(INetworkConnection connection, NetworkPacket[] packets, CancellationToken token)
    {
        foreach (var packet in packets)
            await connection.SendAsync(packet, token);
    }

    private static async Task AssertPacketsReceivedAsync(INetworkConnection connection, NetworkPacket[] packets, CancellationToken token)
    {
        foreach (var expected in packets)
        {
            var actual = await connection.ReceiveAsync(token);
            Assert.Equal(expected.Kind, actual.Kind);
            Assert.Equal(expected.Tick, actual.Tick);
            Assert.Equal(expected.Payload.Span, actual.Payload.Span);
        }
    }

    private static IPEndPoint GetFreeLoopbackEndpoint()
    {
        using var socket = CreateUdpSocket();
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return (IPEndPoint)socket.LocalEndPoint!;
    }

    private static Socket CreateUdpSocket() => new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
    {
        ExclusiveAddressUse = true
    };
}
