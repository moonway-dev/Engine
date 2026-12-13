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
    public void MultipleLateAuthoritativeFramesReplayFromTheirOwnTicks()
    {
        var simulation = new SumSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 });
        Assert.Equal(3, timeline.Advance(TimeSpan.FromMilliseconds(300), tick =>
            new NetworkFrame(tick, new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { (byte)tick } })));
        Assert.Equal(6, simulation.Value);

        Assert.True(timeline.ApplyAuthoritativeFrame(new NetworkFrame(2,
            new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 10 } })));
        Assert.Equal(14, simulation.Value);
        Assert.True(timeline.ApplyAuthoritativeFrame(new NetworkFrame(1,
            new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 5 } })));
        Assert.Equal(18, simulation.Value);
        Assert.True(timeline.ApplyAuthoritativeFrame(new NetworkFrame(2,
            new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 4 } })));
        Assert.Equal(12, simulation.Value);
        Assert.Equal(3, timeline.Tick);

        Assert.True(timeline.ApplyAuthoritativeFrame(new NetworkFrame(2,
            new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 4 } })));
        Assert.Equal(12, simulation.Value);
    }

    [Fact]
    public void FutureAuthoritativeFrameWaitsForItsTargetTick()
    {
        var simulation = new SumSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10, InputDelay = 0 });
        var future = new NetworkFrame(2, new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new byte[] { 5 } });

        Assert.True(timeline.ApplyAuthoritativeFrame(future));
        Assert.Equal(0, simulation.Value);
        Assert.Equal(1, timeline.Advance(TimeSpan.FromMilliseconds(100), tick => InputFrame(tick, 1)));
        Assert.Equal(1, simulation.Value);
        Assert.Equal(1, timeline.Tick);
        Assert.Equal(1, timeline.Advance(TimeSpan.FromMilliseconds(100), tick => InputFrame(tick, 1)));

        Assert.Equal(6, simulation.Value);
        Assert.Equal(2, timeline.Tick);
    }

    [Fact]
    public void AuthoritativeFramesOutsideHistoryWindowAreRejected()
    {
        var simulation = new SumSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10, InputDelay = 0, HistoryTicks = 3 });
        timeline.Advance(TimeSpan.FromMilliseconds(300), tick => InputFrame(tick, 1));
        timeline.Advance(TimeSpan.FromMilliseconds(200), tick => InputFrame(tick, 1));

        Assert.Equal(5, timeline.Tick);
        Assert.False(timeline.ApplyAuthoritativeFrame(new NetworkFrame(1, new Dictionary<int, ReadOnlyMemory<byte>>())));
        Assert.False(timeline.ApplyAuthoritativeFrame(new NetworkFrame(9, new Dictionary<int, ReadOnlyMemory<byte>>())));
        Assert.Equal(5, simulation.Value);
    }

    [Fact]
    public void ClientInputDelaySchedulesInputAtFutureTick()
    {
        var simulation = new SumSimulation();
        var client = new NetworkClient(simulation, new NetworkSettings { TickRate = 10, InputDelay = 2 });
        client.Apply(new NetworkPacket(NetworkPacketKind.Welcome, 0, BitConverter.GetBytes(1)));

        NetworkPacket input = client.CreateInput(new byte[] { 7 });

        Assert.Equal(3, input.Tick);
        Assert.Equal(2, client.Advance(TimeSpan.FromMilliseconds(200)));
        Assert.Equal(0, simulation.Value);
        Assert.Equal(1, client.Advance(TimeSpan.FromMilliseconds(100)));

        Assert.Equal(7, simulation.Value);
        Assert.Equal(3, client.Timeline.Tick);
    }

    [Fact]
    public void LateJoiningClientWaitsForInitialSnapshotBeforeSchedulingInput()
    {
        var settings = new NetworkSettings { TickRate = 10, InputDelay = 2, HistoryTicks = 20 };
        var serverSimulation = new SumSimulation();
        var clientSimulation = new SumSimulation();
        var server = new NetworkServer(serverSimulation, settings);
        var client = new NetworkClient(clientSimulation, settings);
        server.Advance(TimeSpan.FromMilliseconds(500));
        NetworkPacket welcome = server.Join(out int playerId);
        client.Apply(welcome);

        Assert.Throws<InvalidOperationException>(() => client.CreateInput(new byte[] { 9 }));
        Assert.Throws<InvalidOperationException>(() => client.Advance(TimeSpan.FromMilliseconds(200)));
        Assert.Equal(0, client.Timeline.Tick);

        client.Apply(server.Snapshot());
        Assert.Equal(server.Timeline.Tick, client.Timeline.Tick);
        NetworkPacket input = client.CreateInput(new byte[] { 9 });

        Assert.Equal(server.Timeline.Tick + settings.InputDelay + 1, input.Tick);
        Assert.True(server.Submit(playerId, input));
    }

    [Fact]
    public void VariableRenderElapsedAdvancesOnlyWholeFixedTicks()
    {
        var simulation = new RecordingSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10, InputDelay = 0 });

        Assert.Equal(0, timeline.Advance(TimeSpan.FromMilliseconds(40), TickFrame));
        Assert.Equal(1, timeline.Advance(TimeSpan.FromMilliseconds(60), TickFrame));
        Assert.Equal(2, timeline.Advance(TimeSpan.FromMilliseconds(250), TickFrame));
        Assert.Equal(1, timeline.Advance(TimeSpan.FromMilliseconds(50), TickFrame));

        Assert.Equal(new long[] { 1, 2, 3, 4 }, simulation.Ticks);
        Assert.Equal(4, timeline.Tick);
    }

    [Fact]
    public void AdvanceFixedExecutesExactlyOneValidatedSimulationStep()
    {
        var simulation = new LocalStateSimulation();
        var localState = new LocalStateStore(simulation);
        simulation.LocalState = localState;
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 }, localState);

        timeline.AdvanceFixed(InputFrame(1, 4));

        Assert.Equal(1, timeline.Tick);
        Assert.Equal(5, simulation.Value);
        Assert.Equal(1, localState.Value);
        Assert.Throws<ArgumentException>(() => timeline.AdvanceFixed(InputFrame(3, 9)));
        Assert.Equal(1, timeline.Tick);
        Assert.Equal(5, simulation.Value);
        Assert.Equal(1, localState.Value);
    }

    [Fact]
    public void LateAuthoritativeFrameRestoresAndReplaysLocalSnapshotObjects()
    {
        var simulation = new LocalStateSimulation();
        var localState = new LocalStateStore(simulation);
        simulation.LocalState = localState;
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 }, localState);
        timeline.AdvanceFixed(InputFrame(1, 1));
        timeline.AdvanceFixed(InputFrame(2, 1));

        Assert.True(timeline.ApplyAuthoritativeFrame(InputFrame(1, 5)));

        Assert.Equal(2, timeline.Tick);
        Assert.Equal(9, simulation.Value);
        Assert.Equal(2, localState.Value);
    }

    [Fact]
    public void FailedAuthoritativeReplayRestoresWireAndLocalStateTransactionally()
    {
        var simulation = new LocalStateSimulation();
        var localState = new LocalStateStore(simulation);
        simulation.LocalState = localState;
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 }, localState);
        timeline.AdvanceFixed(InputFrame(1, 1));
        timeline.AdvanceFixed(InputFrame(2, 1));
        simulation.ThrowOnTick = 2;

        Assert.Throws<InvalidOperationException>(() => timeline.ApplyAuthoritativeFrame(InputFrame(1, 5)));

        Assert.Equal(2, timeline.Tick);
        Assert.Equal(5, simulation.Value);
        Assert.Equal(2, localState.Value);
        Assert.False(timeline.IsReplaying);
    }

    [Fact]
    public void LateWireSnapshotRestoresHistoricalLocalStateAndReplaysPredictions()
    {
        var simulation = new LocalStateSimulation();
        var localState = new LocalStateStore(simulation);
        simulation.LocalState = localState;
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 }, localState);
        timeline.AdvanceFixed(InputFrame(1, 1));
        timeline.AdvanceFixed(InputFrame(2, 1));

        var cleanSimulation = new LocalStateSimulation();
        var cleanLocalState = new LocalStateStore(cleanSimulation);
        cleanSimulation.LocalState = cleanLocalState;
        var cleanTimeline = new NetworkTimeline(cleanSimulation, new NetworkSettings { TickRate = 10 }, cleanLocalState);
        cleanTimeline.AdvanceFixed(InputFrame(1, 1));
        cleanTimeline.ApplySnapshot(new NetworkSnapshot(1, BitConverter.GetBytes(50)));
        cleanTimeline.AdvanceFixed(InputFrame(2, 1));

        timeline.ApplySnapshot(new NetworkSnapshot(1, BitConverter.GetBytes(50)));

        Assert.Equal(2, timeline.Tick);
        Assert.Equal(cleanTimeline.Tick, timeline.Tick);
        Assert.Equal(53, simulation.Value);
        Assert.Equal(cleanSimulation.Value, simulation.Value);
        Assert.Equal(2, localState.Value);
        Assert.Equal(cleanLocalState.Value, localState.Value);
    }

    [Fact]
    public void FailedWireSnapshotReplayRestoresWireAndLocalStateTransactionally()
    {
        var simulation = new LocalStateSimulation();
        var localState = new LocalStateStore(simulation);
        simulation.LocalState = localState;
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 }, localState);
        timeline.AdvanceFixed(InputFrame(1, 1));
        timeline.AdvanceFixed(InputFrame(2, 1));
        simulation.ThrowOnTick = 2;

        Assert.Throws<InvalidOperationException>(() => timeline.ApplySnapshot(new NetworkSnapshot(1, BitConverter.GetBytes(50))));

        Assert.Equal(2, timeline.Tick);
        Assert.Equal(5, simulation.Value);
        Assert.Equal(2, localState.Value);
        Assert.False(timeline.IsReplaying);
    }

    [Fact]
    public void ReplayFlagAndNestedTimelineMutationAreScopedAndTransactional()
    {
        var simulation = new ReentrantSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 });
        simulation.Timeline = timeline;
        timeline.AdvanceFixed(InputFrame(1, 1));
        timeline.AdvanceFixed(InputFrame(2, 1));
        simulation.StepReplayFlags.Clear();
        simulation.TryNestedMutation = true;

        Assert.True(timeline.ApplyAuthoritativeFrame(InputFrame(1, 5)));

        Assert.Equal(new[] { true, true }, simulation.StepReplayFlags);
        Assert.IsType<InvalidOperationException>(simulation.NestedMutationException);
        Assert.False(timeline.IsReplaying);
        Assert.Equal(2, timeline.Tick);
        Assert.Equal(6, simulation.Value);
    }

    [Fact]
    public void NestedAdvanceFixedDuringNormalStepIsRejectedWithoutAdvancingTwice()
    {
        var simulation = new NestedStepSimulation();
        var timeline = new NetworkTimeline(simulation, new NetworkSettings { TickRate = 10 });
        simulation.Timeline = timeline;

        timeline.AdvanceFixed(InputFrame(1, 1));

        Assert.IsType<InvalidOperationException>(simulation.NestedMutationException);
        Assert.Equal(1, simulation.Value);
        Assert.Equal(1, timeline.Tick);
    }

    private static NetworkFrame InputFrame(long tick, byte input) =>
        new(tick, new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new[] { input } });

    private static NetworkFrame TickFrame(long tick) =>
        new(tick, new Dictionary<int, ReadOnlyMemory<byte>>());

    [Fact]
    public async Task LoopbackLateAuthoritativeFrameRollsBackAndReplaysPredictedInputs()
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

            _ = client.CreateInput(new byte[] { 2 });
            Assert.Equal(1, client.Advance(TimeSpan.FromMilliseconds(100)));
            Assert.Equal(2, clientSimulation.Value);
            var laterInput = client.CreateInput(new byte[] { 3 });
            await clientConnection.SendAsync(laterInput);
            Assert.True(server.Submit(playerId, await serverConnection.ReceiveAsync()));
            Assert.Equal(1, client.Advance(TimeSpan.FromMilliseconds(100)));
            Assert.Equal(5, clientSimulation.Value);

            IReadOnlyList<NetworkPacket> frames = server.Advance(TimeSpan.FromMilliseconds(100));
            Assert.Single(frames);
            Assert.Equal(NetworkPacketKind.Frame, frames[0].Kind);
            Assert.Equal(1, frames[0].Tick);
            Assert.Equal(0, frames[0].Payload.Length);
            await serverConnection.SendAsync(frames[0]);
            client.Apply(await clientConnection.ReceiveAsync());

            Assert.Equal(3, clientSimulation.Value);
            Assert.Equal(2, client.Timeline.Tick);
        }
        finally
        {
            listener.Stop();
        }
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

    private sealed class RecordingSimulation : INetworkSimulation
    {
        public readonly List<long> Ticks = [];
        public byte[] SaveState() => BitConverter.GetBytes(Ticks.Count);
        public void LoadState(ReadOnlySpan<byte> state)
        {
            int count = BitConverter.ToInt32(state);
            if (Ticks.Count > count)
                Ticks.RemoveRange(count, Ticks.Count - count);
        }
        public void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs) => Ticks.Add(tick);
    }

    private sealed class LocalStateStore : INetworkLocalStateStore
    {
        private readonly LocalStateSimulation _simulation;
        public int Value;

        public LocalStateStore(LocalStateSimulation simulation) => _simulation = simulation;
        public object Capture() => new LocalState(_simulation.Value, Value);
        public void Restore(object state)
        {
            LocalState snapshot = (LocalState)state;
            _simulation.RestoreWireValue(snapshot.WireValue);
            Value = snapshot.Value;
        }
        private sealed record LocalState(int WireValue, int Value);
    }

    private sealed class LocalStateSimulation : INetworkSimulation
    {
        public LocalStateStore? LocalState { get; set; }
        public int Value { get; private set; }
        public long ThrowOnTick { get; set; } = -1;

        public void RestoreWireValue(int value) => Value = value;
        public byte[] SaveState() => BitConverter.GetBytes(Value);
        public void LoadState(ReadOnlySpan<byte> state) => Value = BitConverter.ToInt32(state);
        public void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs)
        {
            LocalStateStore localState = LocalState ?? throw new InvalidOperationException();
            localState.Value++;
            Value += localState.Value;
            foreach (ReadOnlyMemory<byte> input in inputs.Values)
                Value += input.Span[0];
            if (tick == ThrowOnTick)
                throw new InvalidOperationException("step failure");
        }
    }

    private sealed class ReentrantSimulation : INetworkSimulation
    {
        public NetworkTimeline? Timeline { get; set; }
        public readonly List<bool> StepReplayFlags = [];
        public bool TryNestedMutation { get; set; }
        public Exception? NestedMutationException { get; private set; }
        public int Value { get; private set; }
        public byte[] SaveState() => BitConverter.GetBytes(Value);
        public void LoadState(ReadOnlySpan<byte> state) => Value = BitConverter.ToInt32(state);
        public void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs)
        {
            StepReplayFlags.Add(Timeline!.IsReplaying);
            if (TryNestedMutation && Timeline.IsReplaying)
            {
                try
                {
                    Timeline.AdvanceFixed(InputFrame(tick + 1, 9));
                }
                catch (Exception exception)
                {
                    NestedMutationException = exception;
                }
            }
            foreach (ReadOnlyMemory<byte> input in inputs.Values)
                Value += input.Span[0];
        }
    }

    private sealed class NestedStepSimulation : INetworkSimulation
    {
        public NetworkTimeline? Timeline { get; set; }
        public Exception? NestedMutationException { get; private set; }
        public int Value { get; private set; }
        public byte[] SaveState() => BitConverter.GetBytes(Value);
        public void LoadState(ReadOnlySpan<byte> state) => Value = BitConverter.ToInt32(state);
        public void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs)
        {
            try
            {
                Timeline!.AdvanceFixed(InputFrame(tick + 1, 7));
            }
            catch (Exception exception)
            {
                NestedMutationException = exception;
            }
            foreach (ReadOnlyMemory<byte> input in inputs.Values)
                Value += input.Span[0];
        }
    }
}
