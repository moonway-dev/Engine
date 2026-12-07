using Engine.Core.Networking;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Engine.Tests.Core;

public class NetworkTimelineTests
{
    [Fact]
    public void LateAuthoritativeFrameReplaysSubsequentPredictions()
    {
        var simulation = new SumSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 });
        Assert.Equal(2, timeline.Advance(TimeSpan.FromMilliseconds(200), tick => new NetworkFrame(tick, new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 1 } })));
        Assert.Equal(2, simulation.Value);
        Assert.True(timeline.ApplyAuthoritativeFrame(new NetworkFrame(1, new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 5 } })));
        Assert.Equal(6, simulation.Value);
        Assert.Equal(2, timeline.Tick);
    }

    [Fact]
    public async Task LoopbackExchangesSessionPackets()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var socket = new TcpClient();
            var connect = socket.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var accepted = await listener.AcceptTcpClientAsync();
            await connect;
            var settings = new NetworkSettings { TickRate = 10, InputDelay = 0 };
            using var clientConnection = new NetworkConnection(socket, settings);
            using var serverConnection = new NetworkConnection(accepted, settings);
            var serverSimulation = new SumSimulation();
            var clientSimulation = new SumSimulation();
            var server = new NetworkServer(serverSimulation, settings);
            var client = new NetworkClient(clientSimulation, settings);
            await serverConnection.SendAsync(server.Join(out int playerId));
            client.Apply(await clientConnection.ReceiveAsync());
            Assert.Equal(playerId, client.PlayerId);
            await serverConnection.SendAsync(server.Snapshot());
            client.Apply(await clientConnection.ReceiveAsync());
            await clientConnection.SendAsync(client.CreateInput(new byte[] { 4 }));
            Assert.True(server.Submit(playerId, await serverConnection.ReceiveAsync()));
            var frames = server.Advance(TimeSpan.FromMilliseconds(100));
            Assert.Single(frames);
            await serverConnection.SendAsync(frames[0]);
            client.Apply(await clientConnection.ReceiveAsync());
            Assert.Equal(1, client.Advance(TimeSpan.FromMilliseconds(100)));
            Assert.Equal(4, serverSimulation.Value);
            Assert.Equal(serverSimulation.Value, clientSimulation.Value);
        }
        finally
        {
            listener.Stop();
        }
    }
    private sealed class SumSimulation : INetworkSimulation
    {
        public int Value { get; private set; }
        public byte[] SaveState() => BitConverter.GetBytes(Value);
        public void LoadState(ReadOnlySpan<byte> state) => Value = BitConverter.ToInt32(state);
        public void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs)
        {
            foreach (var input in inputs.Values)
                Value += input.Span[0];
        }
    }
}
