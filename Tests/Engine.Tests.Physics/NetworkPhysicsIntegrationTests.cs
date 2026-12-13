using System.Net;
using System.Net.Sockets;
using Engine.Core;
using Engine.Core.Networking;
using Engine.Animation;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class NetworkPhysicsIntegrationTests
{
    private sealed record PlayerNameCommand(string Username);
    private sealed record PlayerNameState(string Username);
    [Fact]
    public void HostUsesTransportComponentAndReportsInvalidReference()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var scene = new Scene.Scene("Host");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        var transport = scene.CreateObject("Transport").AddComponent<CountingTransportComponent>();
        transport.Transport.Port = port;
        manager.Mode = NetworkMode.Host;
        manager.Transport = new ComponentReference(transport.Id);
        var physics = new PhysicsModule();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        physics.AttachScene(scene);
        var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
        try
        {
            physics.Update(frame);
            Assert.Equal(1, transport.Created);
            Assert.Equal(1, transport.Transport.Listens);
            Assert.Equal(1, manager.LocalPlayerId);
            manager.Mode = NetworkMode.Offline;
            physics.Update(frame);
            manager.Transport = new ComponentReference(Guid.NewGuid());
            manager.Mode = NetworkMode.Host;
            physics.Update(frame);
            Assert.Equal("NetworkManager requires an active network transport component.", manager.Status);
            Assert.Equal(1, transport.Created);
        }
        finally
        {
            physics.Shutdown();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RuntimePortOverrideTakesPrecedence(bool useTransportComponent)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var scene = new Scene.Scene("Host");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        if (useTransportComponent)
            ConfigureTcpTransport(manager, 0);
        var physics = new PhysicsModule { NetworkPortOverride = port };
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        physics.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            physics.Update(frame);
            Assert.Equal(1, manager.LocalPlayerId);
            using var client = new TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
        }
        finally
        {
            physics.Shutdown();
        }
    }

    private sealed class CountingTransportComponent : NetworkTransportComponent
    {
        public readonly CountingTransport Transport = new();
        public int Created;
        public override INetworkTransport CreateTransport()
        {
            Created++;
            return Transport;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ReturningToMenuDisconnectsAndDoesNotSpawnPlayer(int disconnectKind)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var prefabScene = new Scene.Scene("Prefab");
        var prefabObject = prefabScene.CreateObject("Car");
        prefabObject.AddComponent<NetworkIdentity>();
        prefabObject.AddComponent<NetworkTransform>();
        var prefab = PrefabAsset.Capture(prefabObject, "car.prefab");
        var serverScene = new Scene.Scene("Server");
        var serverManager = serverScene.CreateObject("Manager").AddComponent<NetworkManager>();
        serverManager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(serverManager, port);
        serverManager.PlayerPrefab = "car.prefab";
        serverManager.OfflineScene = "Scenes/Menu.scene";
        SceneLoadRequest? hostRequest = null;
        serverScene.SceneLoader = value => { hostRequest = value; return true; };
        var clientScene = new Scene.Scene("Client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        ConfigureTcpTransport(clientManager, port);
        clientManager.PlayerPrefab = "car.prefab";
        clientManager.OfflineScene = "Scenes/Menu.scene";
        SceneLoadRequest? request = null;
        clientScene.SceneLoader = value => { request = value; return true; };
        var server = new PhysicsModule { PlayerPrefabResolver = _ => prefab };
        var client = new PhysicsModule { PlayerPrefabResolver = _ => prefab };
        server.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        server.AttachScene(serverScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId == 0 || !clientScene.EnumerateHierarchy().Any(o => o.Name == "Car")); i++)
            {
                server.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.NotEqual(0, clientManager.LocalPlayerId);
            Assert.Contains(clientScene.EnumerateHierarchy(), o => o.Name == "Car");
            if (disconnectKind == 2)
                server.Shutdown();
            else if (disconnectKind == 1)
            {
                Assert.True(serverManager.LoadOfflineScene());
                server.Update(frame);
                var hostMenu = new Scene.Scene("Menu");
                hostRequest!.Prepare?.Invoke(hostMenu);
                serverScene.MoveDontDestroyOnLoadTo(hostMenu);
                hostRequest.Completed?.Invoke();
                server.AttachScene(hostMenu);
                server.Update(frame);
                Assert.DoesNotContain(hostMenu.EnumerateHierarchy(), o => o.Name == "Car");
            }
            else
                Assert.True(clientManager.LoadOfflineScene());
            for (int i = 0; i < 300 && request is null; i++)
            {
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.NotNull(request);
            Assert.Equal("Scenes/Menu.scene", request.Path);
            Assert.False(clientManager.Enabled);
            Assert.Equal(NetworkMode.Offline, clientManager.Mode);
            client.Update(frame);
            Assert.Equal(0, clientManager.LocalPlayerId);
            var menu = new Scene.Scene("Menu");
            request.Prepare?.Invoke(menu);
            clientScene.MoveDontDestroyOnLoadTo(menu);
            request.Completed?.Invoke();
            client.AttachScene(menu);
            for (int i = 0; i < 4; i++)
                client.Update(frame);
            Assert.Same(clientManager, Assert.Single(menu.AllComponents.OfType<NetworkManager>()));
            Assert.DoesNotContain(menu.EnumerateHierarchy(), o => o.Name == "Car");
        }
        finally
        {
            server.Shutdown();
            client.Shutdown();
        }
    }

    [Fact]
    public async Task ServerReplicatesMovingBodyToClient()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var serverScene = new Scene.Scene("Server");
        var serverManager = serverScene.CreateObject("Manager").AddComponent<NetworkManager>();
        serverManager.Mode = NetworkMode.Server;
        ConfigureTcpTransport(serverManager, port);
        var serverStats = serverManager.Owner.AddComponent<NetworkStatistics>();
        var serverObject = serverScene.CreateObject("Body");
        var serverIdentity = serverObject.AddComponent<NetworkIdentity>();
        serverIdentity.NetworkId = 42;
        serverIdentity.OwnerId = 1;
        serverIdentity.SetPresentationState(new byte[] { 1, 2, 3, 4 });
        serverObject.AddComponent<NetworkTransform>();
        serverObject.AddComponent<NetworkVisibility>();
        serverObject.AddComponent<NetworkAnimator>();
        var serverAnimation = serverObject.AddComponent<AnimationPlayer>();
        var serverLibrary = new AnimationLibrary();
        serverLibrary.AddAnimation("Run", new AnimationData { Name = "Run", Length = 10f });
        serverAnimation.AddLibrary(string.Empty, serverLibrary);
        serverAnimation.Play("Run");
        serverAnimation.Seek(2f);
        serverAnimation.SpeedScale = 1.5f;
        serverAnimation.Parameters["Speed"] = 2.5f;
        serverObject.Transform.LocalScale = new Vector3(2, 3, 4);
        serverObject.AddComponent<Rigidbody>();
        serverObject.AddComponent<BoxCollider>();
        var networkBody = serverScene.CreateObject("Network body");
        networkBody.AddComponent<NetworkIdentity>().NetworkId = 44;
        networkBody.AddComponent<NetworkTransform>();
        networkBody.AddComponent<NetworkRigidbody>().InitialVelocity = new Vector3(2, 0, 0);
        var privateServer = serverScene.CreateObject("Private");
        var privateIdentity = privateServer.AddComponent<NetworkIdentity>();
        privateIdentity.NetworkId = 43;
        privateIdentity.OwnerId = 2;
        privateServer.AddComponent<NetworkObserver>();
        privateServer.AddComponent<NetworkVisibility>();
        privateServer.AddComponent<NetworkTransform>();
        privateServer.Transform.Position = new Vector3(20, 0, 0);
        var clientScene = new Scene.Scene("Client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        ConfigureTcpTransport(clientManager, port);
        var clientStats = clientManager.Owner.AddComponent<NetworkStatistics>();
        var clientObject = clientScene.CreateObject("Body");
        var clientIdentity = clientObject.AddComponent<NetworkIdentity>();
        clientIdentity.NetworkId = 42;
        clientIdentity.OwnerId = 1;
        var remoteBody = clientScene.CreateObject("Network body");
        remoteBody.AddComponent<NetworkIdentity>().NetworkId = 44;
        remoteBody.AddComponent<NetworkTransform>();
        remoteBody.AddComponent<NetworkRigidbody>();
        var privateClient = clientScene.CreateObject("Other");
        var other = privateClient.AddComponent<NetworkIdentity>();
        other.NetworkId = 43;
        other.OwnerId = 2;
        privateClient.AddComponent<NetworkObserver>();
        privateClient.AddComponent<NetworkVisibility>();
        privateClient.AddComponent<NetworkTransform>();
        privateClient.Active = false;
        byte[]? received = null;
        serverManager.InputReceived += (identity, input) => { if (identity == serverIdentity) received = input.ToArray(); };
        NetworkTransform clientNetworkTransform = clientObject.AddComponent<NetworkTransform>();
        clientObject.AddComponent<NetworkVisibility>();
        clientObject.AddComponent<NetworkAnimator>();
        var clientAnimation = clientObject.AddComponent<AnimationPlayer>();
        var clientLibrary = new AnimationLibrary();
        clientLibrary.AddAnimation("Run", new AnimationData { Name = "Run", Length = 10f });
        clientAnimation.AddLibrary(string.Empty, clientLibrary);
        clientObject.Active = false;
        var server = new PhysicsModule { Gravity = Vector3.Zero };
        var client = new PhysicsModule { Gravity = Vector3.Zero };
        server.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        server.AttachScene(serverScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            server.Update(frame);
            server.World.SetBodyVelocity(server.TryGetBodyHandle(serverObject, out var body) ? body : throw new InvalidOperationException(), new Vector3(3, 0, 0));
            for (int i = 0; i < 300 && clientObject.Transform.Position.X <= 0; i++)
            {
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            for (int i = 0; i < 300 && clientManager.LocalPlayerId == 0; i++)
            {
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(1, clientManager.LocalPlayerId);
            Assert.False(clientManager.SendInput(other, new byte[] { 9 }));
            Assert.True(clientManager.SendInput(clientIdentity, new byte[] { 7, 8 }));
            for (int i = 0; i < 300 && received is null; i++)
            {
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(new byte[] { 7, 8 }, received);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, clientIdentity.PresentationState.ToArray());
            Assert.True(clientObject.Active);
            Assert.Equal(new Vector3(2, 3, 4), clientObject.Transform.LocalScale);
            Assert.Equal(2.5f, clientAnimation.Parameters["Speed"]);
            Assert.Equal("Run", clientAnimation.CurrentAnimation);
            Assert.True(clientAnimation.IsPlaying);
            Assert.Equal(1.5f, clientAnimation.SpeedScale);
            Assert.Equal(2f, clientAnimation.CurrentAnimationPosition, 3);
            server.Update(frame);
            client.Update(frame);
            Assert.False(privateClient.Active);
            Assert.Equal(Vector3.Zero, privateClient.Transform.Position);
            Assert.True(serverStats.SnapshotsSent > 0);
            Assert.True(serverStats.PayloadBytesSent > 0);
            Assert.True(clientStats.SnapshotsReceived > 0);
            Assert.True(clientStats.PayloadBytesReceived > 0);
            Assert.True(server.TryGetBodyHandle(networkBody, out _));
            Assert.False(client.TryGetBodyHandle(remoteBody, out _));
            Assert.True(networkBody.Transform.Position.X > 0);
            Assert.True(serverObject.Transform.Position.X > 0);
            Assert.True(clientObject.Transform.Position.X > 0, $"Client: {clientManager.Status}; server: {serverManager.Status}");
            Assert.True(clientNetworkTransform.LinearVelocity.X > 0f, $"Replicated velocity was {clientNetworkTransform.LinearVelocity}");
        }
        finally
        {
            client.Shutdown();
            server.Shutdown();
        }
    }
    [Fact]
    public async Task HostUsesTransportComponentAndSpawnsOwnedPlayers()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var hostScene = new Scene.Scene("Host");
        var hostTransport = hostScene.CreateObject("Transport").AddComponent<CountingTransportComponent>();
        hostTransport.Transport.Port = port;
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        hostManager.Transport = new ComponentReference(hostTransport.Id);
        hostManager.MaxPlayers = 2;
        var start2 = hostScene.CreateObject("Second");
        start2.Transform.Position = new Vector3(20, 0, 0);
        start2.AddComponent<NetworkPlayerStart>().Order = 2;
        var start1 = hostScene.CreateObject("First");
        start1.Transform.Position = new Vector3(10, 0, 0);
        start1.AddComponent<NetworkPlayerStart>().Order = 1;
        var first = hostScene.CreateObject("Player 1");
        var firstId = first.AddComponent<NetworkIdentity>();
        firstId.NetworkId = 101;
        firstId.OwnerId = 1;
        first.AddComponent<NetworkTransform>();
        first.AddComponent<NetworkVisibility>();
        first.Active = false;
        var second = hostScene.CreateObject("Player 2");
        var secondId = second.AddComponent<NetworkIdentity>();
        secondId.NetworkId = 102;
        secondId.OwnerId = 2;
        second.AddComponent<NetworkTransform>();
        second.AddComponent<NetworkVisibility>();
        second.Active = false;
        var clientScene = new Scene.Scene("Client");
        var clientTransport = clientScene.CreateObject("Transport").AddComponent<CountingTransportComponent>();
        clientTransport.Transport.Port = port;
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.Transport = new ComponentReference(clientTransport.Id);
        var clientObject = clientScene.CreateObject("Player 2");
        var clientId = clientObject.AddComponent<NetworkIdentity>();
        clientId.NetworkId = 102;
        clientId.OwnerId = 2;
        NetworkTransform clientNetworkTransform = clientObject.AddComponent<NetworkTransform>();
        clientObject.AddComponent<NetworkVisibility>();
        clientObject.Active = false;
        byte[]? received = null;
        hostManager.InputReceived += (identity, input) => { if (identity == secondId) received = input.ToArray(); };
        var host = new PhysicsModule { Gravity = Vector3.Zero };
        var client = new PhysicsModule { Gravity = Vector3.Zero };
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId != 2 || !second.Active || !clientObject.Active); i++)
            {
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                host.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(1, hostManager.LocalPlayerId);
            Assert.Equal(2, clientManager.LocalPlayerId);
            Assert.True(first.Active);
            Assert.True(second.Active);
            Assert.True(clientObject.Active);
            Assert.Equal(new Vector3(10, 0, 0), first.Transform.Position);
            Assert.Equal(new Vector3(20, 0, 0), second.Transform.Position);
            Assert.Equal(new Vector3(20, 0, 0), clientObject.Transform.Position);
            Assert.True(hostTransport.Transport.Listens > 0);
            Assert.True(clientTransport.Transport.Connects > 0);
            Assert.True(clientManager.SendInput(clientId, new byte[] { 42 }));
            for (int i = 0; i < 300 && received is null; i++)
            {
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                host.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(new byte[] { 42 }, received);
        }
        finally
        {
            client.Shutdown();
            host.Shutdown();
        }
    }

    private sealed class CountingTransport : INetworkTransport
    {
        private readonly TcpNetworkTransport _tcp = new();
        public int Port { get; set; } = NetworkTransports.DefaultPort;
        public int Listens;
        public int Connects;
        public INetworkListener Listen(string address, int port, NetworkSettings settings)
        {
            Interlocked.Increment(ref Listens);
            return _tcp.Listen(address, port, settings);
        }
        public ValueTask<INetworkConnection> ConnectAsync(string address, int port, NetworkSettings settings, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Connects);
            return _tcp.ConnectAsync(address, port, settings, cancellationToken);
        }
    }

    [Fact]
    public async Task TcpScheduledInputDispatchesOnTargetFixedStepAndLegacyInputStillDispatches()
    {
        int port = GetAvailablePort();
        var serverScene = new Scene.Scene("Scheduled input server");
        var serverManager = serverScene.CreateObject("Manager").AddComponent<NetworkManager>();
        serverManager.Mode = NetworkMode.Server;
        serverManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(serverManager, port);
        var serverEntity = serverScene.CreateObject("Entity");
        var serverIdentity = serverEntity.AddComponent<NetworkIdentity>();
        serverIdentity.NetworkId = 42;
        serverIdentity.OwnerId = 1;
        serverEntity.AddComponent<NetworkTransform>();
        var serverStatistics = serverManager.Owner.AddComponent<NetworkStatistics>();
        List<(byte Command, long TargetTick)> received = [];
        serverManager.InputReceived += (_, input) => received.Add((input.Span[0], serverManager.SimulationTick));

        var clientScene = new Scene.Scene("Scheduled input client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(clientManager, port);
        var clientEntity = clientScene.CreateObject("Entity");
        var clientIdentity = clientEntity.AddComponent<NetworkIdentity>();
        clientIdentity.NetworkId = 42;
        clientIdentity.OwnerId = 1;
        clientEntity.AddComponent<NetworkTransform>();
        var clientStatistics = clientManager.Owner.AddComponent<NetworkStatistics>();

        var server = new PhysicsModule();
        var client = new PhysicsModule();
        server.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        server.AttachScene(serverScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            server.Update(frame);
            client.Update(frame);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId == 0 || clientStatistics.SnapshotsReceived == 0); i++)
            {
                server.Update(frame);
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                client.Update(frame);
                await Task.Delay(10);
            }

            Assert.Equal(1, clientManager.LocalPlayerId);
            Assert.True(clientStatistics.SnapshotsReceived > 0);
            long targetTick = serverManager.SimulationTick + 4;
            Assert.True(clientManager.SendInputAtTick(clientIdentity, targetTick, new byte[] { 17 }));
            await Task.Delay(50);

            while (serverManager.SimulationTick < targetTick)
            {
                long nextTick = serverManager.SimulationTick + 1;
                server.PrepareFixedStep(frame);
                if (nextTick < targetTick)
                    Assert.Empty(received);
                else
                    Assert.Equal(new[] { ((byte)17, targetTick) }, received);
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                await Task.Delay(2);
            }

            Assert.Equal(new[] { ((byte)17, targetTick) }, received);
            Assert.True(serverStatistics.PayloadBytesSent > 0);
            received.Clear();
            Assert.True(clientManager.SendInput(clientIdentity, new byte[] { 23 }));
            await Task.Delay(50);
            long legacyTargetTick = serverManager.SimulationTick + 1;
            server.PrepareFixedStep(frame);
            Assert.Equal(new[] { ((byte)23, legacyTargetTick) }, received);
            server.FixedUpdate(frame);
        }
        finally
        {
            client.Shutdown();
            server.Shutdown();
        }
    }

    [Fact]
    public async Task TcpAuthoritativeInputFramesFollowCapabilitiesAndIncludeEmptyTicks()
    {
        int port = GetAvailablePort();
        var serverScene = new Scene.Scene("Input frame server");
        var serverManager = serverScene.CreateObject("Manager").AddComponent<NetworkManager>();
        serverManager.Mode = NetworkMode.Server;
        serverManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(serverManager, port);
        var serverObject = serverScene.CreateObject("Entity");
        var serverIdentity = serverObject.AddComponent<NetworkIdentity>();
        serverIdentity.NetworkId = 42;
        serverIdentity.OwnerId = 1;
        serverObject.AddComponent<NetworkTransform>();
        serverManager.Owner.AddComponent<NetworkStatistics>();

        var clientScene = new Scene.Scene("Input frame client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(clientManager, port);
        var clientObject = clientScene.CreateObject("Entity");
        var clientIdentity = clientObject.AddComponent<NetworkIdentity>();
        clientIdentity.NetworkId = 42;
        clientIdentity.OwnerId = 1;
        clientObject.AddComponent<NetworkTransform>();
        var clientStatistics = clientManager.Owner.AddComponent<NetworkStatistics>();
        List<NetworkInputFrame> receivedFrames = [];
        clientManager.AuthoritativeInputReceived += receivedFrames.Add;

        var server = new PhysicsModule();
        var client = new PhysicsModule();
        server.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        server.AttachScene(serverScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            server.Update(frame);
            client.Update(frame);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId == 0 || clientStatistics.SnapshotsReceived == 0 || receivedFrames.Count == 0); i++)
            {
                server.Update(frame);
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                client.PrepareFixedStep(frame);
                await Task.Delay(5);
            }
            Assert.True(clientManager.LocalPlayerId == 1, $"client {clientManager.Status}; server {serverManager.Status}");
            Assert.True(clientStatistics.SnapshotsReceived > 0);
            Assert.NotEmpty(receivedFrames);

            for (int i = 0; i < 100 && receivedFrames[^1].Tick < serverManager.SimulationTick; i++)
            {
                client.Update(frame);
                client.PrepareFixedStep(frame);
                await Task.Delay(2);
            }
            Assert.Equal(serverManager.SimulationTick, receivedFrames[^1].Tick);
            receivedFrames.Clear();

            long targetTick = serverManager.SimulationTick + 3;
            Assert.True(clientManager.SendInputAtTick(clientIdentity, targetTick, new byte[] { 57, 58 }));
            await Task.Delay(30);
            while (serverManager.SimulationTick < targetTick)
            {
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
                {
                    client.Update(frame);
                    await Task.Delay(2);
                }
                Assert.Empty(receivedFrames);
                for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
                {
                    client.PrepareFixedStep(frame);
                    client.Update(frame);
                    await Task.Delay(2);
                }

                NetworkInputFrame inputFrame = Assert.Single(receivedFrames);
                Assert.Equal(serverManager.SimulationTick, inputFrame.Tick);
                if (inputFrame.Tick == targetTick)
                {
                    NetworkInputCommand command = Assert.Single(inputFrame.Commands);
                    Assert.Equal(1, command.PlayerId);
                    Assert.Equal(42, command.EntityId);
                    Assert.Equal(new byte[] { 57, 58 }, command.Input.ToArray());
                }
                else
                {
                    Assert.Empty(inputFrame.Commands);
                }
                receivedFrames.Clear();
            }
            Assert.True(clientStatistics.SnapshotsReceived > 0);
        }
        finally
        {
            client.Shutdown();
            server.Shutdown();
        }
    }

    [Fact]
    public async Task AuthoritativeInputFrameBudgetKeepsClientConnectedAndCapsAcceptedCommands()
    {
        int port = GetAvailablePort();
        const int maxStateBytes = 128;
        var serverScene = new Scene.Scene("Input frame budget server");
        var serverManager = serverScene.CreateObject("Manager").AddComponent<NetworkManager>();
        serverManager.Mode = NetworkMode.Server;
        serverManager.MaxStateBytes = maxStateBytes;
        serverManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(serverManager, port);
        NetworkIdentity serverFirst = AddNetworkInputEntity(serverScene, "First", 42);
        NetworkIdentity serverSecond = AddNetworkInputEntity(serverScene, "Second", 43);
        serverFirst.OwnerId = 1;
        serverSecond.OwnerId = 1;

        var clientScene = new Scene.Scene("Input frame budget client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.MaxStateBytes = maxStateBytes;
        clientManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(clientManager, port);
        NetworkIdentity clientFirst = AddNetworkInputEntity(clientScene, "First", 42);
        NetworkIdentity clientSecond = AddNetworkInputEntity(clientScene, "Second", 43);
        clientFirst.OwnerId = 1;
        clientSecond.OwnerId = 1;
        NetworkStatistics clientStatistics = clientManager.Owner.AddComponent<NetworkStatistics>();
        List<NetworkInputFrame> receivedFrames = [];
        clientManager.AuthoritativeInputReceived += receivedFrames.Add;

        var server = new PhysicsModule();
        var client = new PhysicsModule();
        server.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        server.AttachScene(serverScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            server.Update(frame);
            client.Update(frame);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId == 0 || clientStatistics.SnapshotsReceived == 0 || receivedFrames.Count == 0); i++)
            {
                server.Update(frame);
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                client.PrepareFixedStep(frame);
                await Task.Delay(5);
            }
            Assert.True(clientManager.LocalPlayerId == 1, $"client {clientManager.Status}; server {serverManager.Status}");
            Assert.True(clientStatistics.SnapshotsReceived > 0);
            for (int i = 0; i < 100 && receivedFrames[^1].Tick < serverManager.SimulationTick; i++)
            {
                client.Update(frame);
                client.PrepareFixedStep(frame);
                await Task.Delay(2);
            }
            Assert.Equal(serverManager.SimulationTick, receivedFrames[^1].Tick);
            receivedFrames.Clear();

            long targetTick = serverManager.SimulationTick + 3;
            byte[] oversizedPairInput = Enumerable.Repeat((byte)7, 60).ToArray();
            Assert.True(clientManager.SendInputAtTick(clientFirst, targetTick, oversizedPairInput));
            Assert.True(clientManager.SendInputAtTick(clientSecond, targetTick, oversizedPairInput));
            await Task.Delay(30);

            while (serverManager.SimulationTick < targetTick + 1)
            {
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
                for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
                {
                    client.Update(frame);
                    await Task.Delay(2);
                }
                if (receivedFrames.Count == 0)
                    for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
                    {
                        client.PrepareFixedStep(frame);
                        client.Update(frame);
                        await Task.Delay(2);
                    }

                NetworkInputFrame received = Assert.Single(receivedFrames);
                Assert.Equal(serverManager.SimulationTick, received.Tick);
                int encodedSize = sizeof(ushort) + received.Commands.Sum(command => sizeof(int) * 2 + sizeof(ushort) + command.Input.Length);
                Assert.InRange(encodedSize, sizeof(ushort), maxStateBytes);
                if (received.Tick == targetTick)
                {
                    NetworkInputCommand command = Assert.Single(received.Commands);
                    Assert.Contains(command.EntityId, new[] { 42, 43 });
                    Assert.Equal(1, command.PlayerId);
                    Assert.Equal(oversizedPairInput, command.Input.ToArray());
                }
                else
                {
                    Assert.Empty(received.Commands);
                }
                receivedFrames.Clear();
            }

            Assert.Empty(receivedFrames);
            Assert.Equal(1, clientManager.LocalPlayerId);
            Assert.True(clientStatistics.SnapshotsReceived > 0);
            Assert.DoesNotContain("exceeds the configured size limit", serverManager.Status, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            client.Shutdown();
            server.Shutdown();
        }
    }

    [Fact]
    public async Task MixedScheduledAndLegacyInputsUsePlayerEntityOrderInDispatchAndFrame()
    {
        int port = GetAvailablePort();
        var hostScene = new Scene.Scene("Mixed input order host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        hostManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(hostManager, port);
        NetworkIdentity hostIdentity = AddNetworkInputEntity(hostScene, "Host input", 43);
        NetworkIdentity clientIdentity = AddNetworkInputEntity(hostScene, "Client input", 42);
        clientIdentity.OwnerId = 2;
        List<(int PlayerId, int EntityId, byte Input, long Tick)> dispatched = [];
        hostManager.InputReceived += (identity, input) => dispatched.Add((identity.OwnerId, identity.NetworkId, input.Span[0], hostManager.SimulationTick));

        var clientScene = new Scene.Scene("Mixed input order client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(clientManager, port);
        NetworkIdentity clientOwnedIdentity = AddNetworkInputEntity(clientScene, "Client input", 42);
        clientOwnedIdentity.OwnerId = 2;
        clientScene.CreateObject("Host input").AddComponent<NetworkIdentity>().NetworkId = 43;
        clientScene.FindByName("Host input")!.AddComponent<NetworkTransform>();
        NetworkStatistics clientStatistics = clientManager.Owner.AddComponent<NetworkStatistics>();
        List<NetworkInputFrame> receivedFrames = [];
        clientManager.AuthoritativeInputReceived += receivedFrames.Add;

        var host = new PhysicsModule();
        var client = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            client.Update(frame);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId != 2 || clientStatistics.SnapshotsReceived == 0 || receivedFrames.Count == 0); i++)
            {
                host.Update(frame);
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                host.Update(frame);
                client.Update(frame);
                client.PrepareFixedStep(frame);
                await Task.Delay(5);
            }
            Assert.Equal(2, clientManager.LocalPlayerId);
            Assert.True(clientStatistics.SnapshotsReceived > 0);
            for (int i = 0; i < 100 && receivedFrames[^1].Tick < hostManager.SimulationTick; i++)
            {
                client.Update(frame);
                client.PrepareFixedStep(frame);
                await Task.Delay(2);
            }
            Assert.Equal(hostManager.SimulationTick, receivedFrames[^1].Tick);
            receivedFrames.Clear();

            long targetTick = hostManager.SimulationTick + 2;
            Assert.True(clientManager.SendInputAtTick(clientOwnedIdentity, targetTick, new byte[] { 22 }));
            await Task.Delay(30);
            host.PrepareFixedStep(frame);
            Assert.Empty(dispatched);
            host.FixedUpdate(frame);
            host.Update(frame);
            for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
            {
                client.Update(frame);
                await Task.Delay(2);
            }
            Assert.Empty(receivedFrames);
            for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
            {
                client.PrepareFixedStep(frame);
                client.Update(frame);
                await Task.Delay(2);
            }
            Assert.Empty(Assert.Single(receivedFrames).Commands);
            receivedFrames.Clear();
            Assert.Equal(targetTick - 1, hostManager.SimulationTick);

            Assert.True(hostManager.SendInput(hostIdentity, new byte[] { 11 }));
            host.PrepareFixedStep(frame);
            Assert.Equal(new[] { (1, 43, (byte)11, targetTick), (2, 42, (byte)22, targetTick) }, dispatched);
            host.FixedUpdate(frame);
            host.Update(frame);
            for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
            {
                client.Update(frame);
                await Task.Delay(2);
            }
            Assert.Empty(receivedFrames);
            for (int i = 0; i < 100 && receivedFrames.Count == 0; i++)
            {
                client.PrepareFixedStep(frame);
                client.Update(frame);
                await Task.Delay(2);
            }
            NetworkInputFrame targetFrame = Assert.Single(receivedFrames);
            Assert.Equal(targetTick, targetFrame.Tick);
            Assert.Collection(targetFrame.Commands,
                command =>
                {
                    Assert.Equal(1, command.PlayerId);
                    Assert.Equal(43, command.EntityId);
                    Assert.Equal(new byte[] { 11 }, command.Input.ToArray());
                },
                command =>
                {
                    Assert.Equal(2, command.PlayerId);
                    Assert.Equal(42, command.EntityId);
                    Assert.Equal(new byte[] { 22 }, command.Input.ToArray());
                });
        }
        finally
        {
            client.Shutdown();
            host.Shutdown();
        }
    }

    [Fact]
    public async Task ScheduledInputLimitForOnePlayerDoesNotBlockAnotherPlayer()
    {
        int port = GetAvailablePort();
        var hostScene = new Scene.Scene("Scheduled input queue host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        hostManager.InputHistoryTicks = 256;
        ConfigureTcpTransport(hostManager, port);
        NetworkIdentity hostOwned = AddNetworkInputEntity(hostScene, "Host owned", 42);
        NetworkIdentity clientOwned = AddNetworkInputEntity(hostScene, "Client owned", 43);
        clientOwned.OwnerId = 2;
        List<(int EntityId, byte Command, long Tick)> received = [];
        hostManager.InputReceived += (identity, input) => received.Add((identity.NetworkId, input.Span[0], hostManager.SimulationTick));

        var clientScene = new Scene.Scene("Scheduled input queue client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.InputHistoryTicks = 256;
        ConfigureTcpTransport(clientManager, port);
        var clientEntity = clientScene.CreateObject("Client owned");
        var clientIdentity = clientEntity.AddComponent<NetworkIdentity>();
        clientIdentity.NetworkId = 43;
        clientIdentity.OwnerId = 2;
        clientEntity.AddComponent<NetworkTransform>();
        clientManager.Owner.AddComponent<NetworkStatistics>();
        NetworkStatistics clientStatistics = clientManager.Owner.GetComponent<NetworkStatistics>()!;

        var host = new PhysicsModule();
        var client = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            client.Update(frame);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId != 2 || clientStatistics.SnapshotsReceived == 0); i++)
            {
                host.Update(frame);
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(2, clientManager.LocalPlayerId);
            Assert.True(clientStatistics.SnapshotsReceived > 0);

            long firstHostTick = hostManager.SimulationTick + 100;
            for (int i = 0; i < 128; i++)
                Assert.True(hostManager.SendInputAtTick(hostOwned, firstHostTick + i, new byte[] { 1 }));
            host.PrepareFixedStep(frame);
            host.FixedUpdate(frame);

            long clientTargetTick = hostManager.SimulationTick + 3;
            Assert.True(clientManager.SendInputAtTick(clientIdentity, clientTargetTick, new byte[] { 9 }));
            await Task.Delay(50);
            while (hostManager.SimulationTick < clientTargetTick)
            {
                long nextTick = hostManager.SimulationTick + 1;
                host.PrepareFixedStep(frame);
                if (nextTick < clientTargetTick)
                    Assert.Empty(received);
                else
                    Assert.Equal(new[] { (43, (byte)9, clientTargetTick) }, received);
                host.FixedUpdate(frame);
                host.Update(frame);
                client.Update(frame);
            }
        }
        finally
        {
            client.Shutdown();
            host.Shutdown();
        }
    }

    [Fact]
    public async Task ReconnectedPlayerDoesNotInheritScheduledInputFromDisconnectedPeer()
    {
        int port = GetAvailablePort();
        var hostScene = new Scene.Scene("Scheduled input reconnect host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        hostManager.InputHistoryTicks = 512;
        ConfigureTcpTransport(hostManager, port);
        NetworkIdentity hostIdentity = AddNetworkInputEntity(hostScene, "Owned", 42);
        hostIdentity.OwnerId = 2;
        List<(byte Command, long Tick)> received = [];
        hostManager.InputReceived += (_, input) => received.Add((input.Span[0], hostManager.SimulationTick));
        var host = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);

        var firstScene = CreateScheduledClientScene(port, 42);
        var firstClient = new PhysicsModule();
        firstClient.Initialize(ApplicationBuilder.Create().Build().Context);
        firstClient.AttachScene(firstScene.Scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            await ConnectScheduledClient(host, firstClient, firstScene.Manager, firstScene.Statistics, frame);
            Assert.Equal(2, firstScene.Manager.LocalPlayerId);
            long targetTick = hostManager.SimulationTick + 300;
            Assert.True(firstScene.Manager.SendInputAtTick(firstScene.Identity, targetTick, new byte[] { 41 }));
            await Task.Delay(50);
            host.PrepareFixedStep(frame);
            host.FixedUpdate(frame);

            firstClient.Shutdown();
            for (int i = 0; i < 200 && !hostManager.Status.Contains("1/16", StringComparison.Ordinal); i++)
            {
                host.Update(frame);
                await Task.Delay(5);
            }
            Assert.Contains("1/16", hostManager.Status, StringComparison.Ordinal);

            var secondScene = CreateScheduledClientScene(port, 42);
            var secondClient = new PhysicsModule();
            secondClient.Initialize(ApplicationBuilder.Create().Build().Context);
            secondClient.AttachScene(secondScene.Scene);
            try
            {
                await ConnectScheduledClient(host, secondClient, secondScene.Manager, secondScene.Statistics, frame);
                Assert.Equal(2, secondScene.Manager.LocalPlayerId);
                Assert.True(secondScene.Manager.SendInputAtTick(secondScene.Identity, targetTick, new byte[] { 82 }));
                await Task.Delay(50);

                while (hostManager.SimulationTick < targetTick)
                {
                    long nextTick = hostManager.SimulationTick + 1;
                    host.PrepareFixedStep(frame);
                    if (nextTick < targetTick)
                        Assert.Empty(received);
                    else
                        Assert.Equal(new[] { ((byte)82, targetTick) }, received);
                    host.FixedUpdate(frame);
                    host.Update(frame);
                    secondClient.Update(frame);
                    await Task.Delay(2);
                }

                Assert.Equal(new[] { ((byte)82, targetTick) }, received);
            }
            finally
            {
                secondClient.Shutdown();
            }
        }
        finally
        {
            firstClient.Shutdown();
            host.Shutdown();
        }
    }

    private static (Scene.Scene Scene, NetworkManager Manager, NetworkIdentity Identity, NetworkStatistics Statistics)
        CreateScheduledClientScene(int port, int networkId)
    {
        var scene = new Scene.Scene("Scheduled client");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Client;
        manager.InputHistoryTicks = 512;
        ConfigureTcpTransport(manager, port);
        var entity = scene.CreateObject("Owned");
        var identity = entity.AddComponent<NetworkIdentity>();
        identity.NetworkId = networkId;
        identity.OwnerId = 2;
        entity.AddComponent<NetworkTransform>();
        var statistics = manager.Owner.AddComponent<NetworkStatistics>();
        return (scene, manager, identity, statistics);
    }

    private static async Task ConnectScheduledClient(PhysicsModule host, PhysicsModule client, NetworkManager manager,
        NetworkStatistics statistics, FrameTime frame)
    {
        client.Update(frame);
        for (int i = 0; i < 300 && (manager.LocalPlayerId == 0 || statistics.SnapshotsReceived == 0); i++)
        {
            host.Update(frame);
            host.PrepareFixedStep(frame);
            host.FixedUpdate(frame);
            client.Update(frame);
            await Task.Delay(5);
        }
        Assert.NotEqual(0, manager.LocalPlayerId);
        Assert.True(statistics.SnapshotsReceived > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostAndFourClientsSpawnPrefabPlayers(bool useKcp)
    {
        using var probe = new Socket(AddressFamily.InterNetwork, useKcp ? SocketType.Dgram : SocketType.Stream,
            useKcp ? ProtocolType.Udp : ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)probe.LocalEndPoint!).Port;
        probe.Close();
        var source = new Scene.Scene("Prefab");
        var sourcePlayer = source.CreateObject("Player");
        sourcePlayer.AddComponent<NetworkIdentity>();
        sourcePlayer.AddComponent<NetworkTransform>();
        sourcePlayer.AddComponent<NetworkVisibility>();
        var prefab = PrefabAsset.Capture(sourcePlayer, "player.prefab");
        var modules = new List<PhysicsModule>();
        var scenes = new List<Scene.Scene>();
        var managers = new List<NetworkManager>();
        byte[]? received = null;
        try
        {
            for (int i = 0; i < 5; i++)
            {
                var scene = new Scene.Scene("Peer");
                var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
                manager.Mode = i == 0 ? NetworkMode.Host : NetworkMode.Client;
                if (useKcp)
                {
                    var transport = manager.Owner.AddComponent<KcpTransport>();
                    transport.Port = port;
                    manager.Transport = new ComponentReference(transport.Id);
                }
                else
                    ConfigureTcpTransport(manager, port);
                manager.MaxPlayers = 5;
                manager.PlayerPrefab = "player.prefab";
                manager.LocalPlayerTag = "Player";
                for (int k = 0; k < 5; k++)
                {
                    var start = scene.CreateObject("Start");
                    start.AddComponent<NetworkPlayerStart>().Order = k;
                    start.Transform.Position = new Vector3(k * 5, 0, 0);
                }
                var module = new PhysicsModule { Gravity = Vector3.Zero, PlayerPrefabResolver = _ => prefab };
                module.Initialize(ApplicationBuilder.Create().Build().Context);
                module.AttachScene(scene);
                scenes.Add(scene);
                managers.Add(manager);
                modules.Add(module);
            }
            managers[0].InputReceived += (_, data) => received = data.ToArray();
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 500 && scenes.Any(scene => scene.EnumerateHierarchy().Count(o => o.GetComponent<NetworkIdentity>() is not null) != 5); i++)
            {
                foreach (var module in modules) module.PrepareFixedStep(frame);
                modules[0].FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            foreach (var scene in scenes)
            {
                var players = scene.EnumerateHierarchy().Where(o => o.GetComponent<NetworkIdentity>() is not null).ToArray();
                Assert.Equal(5, players.Length);
                Assert.Equal(5, players.Select(o => o.GetComponent<NetworkIdentity>()!.NetworkId).Distinct().Count());
                Assert.Single(scene.FindAllWithTag("Player"));
            }
            Assert.Equal(5, managers.Select(m => m.LocalPlayerId).Distinct().Count());
            var local = scenes[1].FindWithTag("Player")!.GetComponent<NetworkIdentity>()!;
            Assert.True(managers[1].SendInput(local, new byte[] { 11 }));
            for (int i = 0; i < 300 && received is null; i++)
            {
                foreach (var module in modules) module.PrepareFixedStep(frame);
                modules[0].FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(new byte[] { 11 }, received);
            using var typed = managers[0].SubscribeInput<PlayerNameCommand>((identity, input) =>
                identity.SetState(new PlayerNameState(input.Username)));
            Assert.True(managers[1].SendCommand(local, new PlayerNameCommand("moonway")));
            var remote = scenes[2].EnumerateHierarchy().Select(o => o.GetComponent<NetworkIdentity>())
                .Single(identity => identity?.NetworkId == local.NetworkId)!;
            PlayerNameState? replicated = null;
            for (int i = 0; i < 300 && !remote.TryGetState(out replicated); i++)
            {
                foreach (var module in modules) module.PrepareFixedStep(frame);
                modules[0].FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal("moonway", replicated?.Username);
            modules[1].Shutdown();
            modules.RemoveAt(1);
            for (int i = 0; i < 300 && scenes[0].EnumerateHierarchy().Count(o => o.GetComponent<NetworkIdentity>() is not null) != 4; i++)
            {
                foreach (var module in modules) module.PrepareFixedStep(frame);
                modules[0].FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(4, scenes[0].EnumerateHierarchy().Count(o => o.GetComponent<NetworkIdentity>() is not null));
        }
        finally
        {
            foreach (var module in modules) module.Shutdown();
        }
    }

    [Fact]
    public async Task OwnerPhysicsClientInputReachesServer()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var hostScene = new Scene.Scene("Host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(hostManager, port);
        var hostObject = hostScene.CreateObject("Owned body");
        var hostIdentity = hostObject.AddComponent<NetworkIdentity>();
        hostIdentity.NetworkId = 42;
        hostIdentity.OwnerId = 2;
        hostObject.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        var clientScene = new Scene.Scene("Client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        ConfigureTcpTransport(clientManager, port);
        var clientObject = clientScene.CreateObject("Owned body");
        var clientIdentity = clientObject.AddComponent<NetworkIdentity>();
        clientIdentity.NetworkId = 42;
        clientIdentity.OwnerId = 2;
        clientObject.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        NetworkIdentity? receivedIdentity = null;
        byte[]? received = null;
        hostManager.InputReceived += (identity, input) => { receivedIdentity = identity; received = input.ToArray(); };
        var host = new PhysicsModule();
        var client = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 300 && clientManager.LocalPlayerId != 2; i++)
            {
                host.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(2, clientManager.LocalPlayerId);
            Assert.True(clientManager.SendInput(clientIdentity, new byte[] { 7, 8, 9 }));
            for (int i = 0; i < 300 && received is null; i++)
            {
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                host.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.Same(hostIdentity, receivedIdentity);
            Assert.Equal(new byte[] { 7, 8, 9 }, received);
        }
        finally
        {
            client.Shutdown();
            host.Shutdown();
        }
    }

    [Fact]
    public async Task RemoteOwnerBodyDoesNotFallOnServerWhileOwnerStateIsPaused()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var hostScene = new Scene.Scene("Host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(hostManager, port);
        var hostObject = hostScene.CreateObject("Owned body");
        hostObject.Transform.Position = new Vector3(0f, 12f, 0f);
        var hostIdentity = hostObject.AddComponent<NetworkIdentity>();
        hostIdentity.NetworkId = 42;
        hostIdentity.OwnerId = 2;
        hostObject.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        hostObject.AddComponent<Rigidbody>();
        hostObject.AddComponent<BoxCollider>();

        var ownerScene = new Scene.Scene("Owner");
        var ownerManager = ownerScene.CreateObject("Manager").AddComponent<NetworkManager>();
        ownerManager.Mode = NetworkMode.Client;
        ConfigureTcpTransport(ownerManager, port);
        var ownerObject = ownerScene.CreateObject("Owned body");
        ownerObject.Transform.Position = new Vector3(0f, 12f, 0f);
        var ownerIdentity = ownerObject.AddComponent<NetworkIdentity>();
        ownerIdentity.NetworkId = 42;
        ownerIdentity.OwnerId = 2;
        ownerObject.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        ownerObject.AddComponent<Rigidbody>();
        ownerObject.AddComponent<BoxCollider>();

        var host = new PhysicsModule { Gravity = new Vector3(0f, -9.81f, 0f) };
        var owner = new PhysicsModule { Gravity = new Vector3(0f, -9.81f, 0f) };
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        owner.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);
        owner.AttachScene(ownerScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 300 && ownerManager.LocalPlayerId != 2; i++)
            {
                host.Update(frame);
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                owner.Update(frame);
                owner.PrepareFixedStep(frame);
                owner.FixedUpdate(frame);
                await Task.Delay(10);
            }
            Assert.Equal(2, ownerManager.LocalPlayerId);

            owner.Update(frame);
            await Task.Delay(20);
            host.Update(frame);
            float serverPosition = hostObject.Transform.Position.Y;
            Assert.False(host.TryGetBodyHandle(hostObject, out _));

            for (int i = 0; i < 120; i++)
            {
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
            }

            Assert.Equal(serverPosition, hostObject.Transform.Position.Y);
        }
        finally
        {
            owner.Shutdown();
            host.Shutdown();
        }
    }

    [Fact]
    public async Task ServerNetworkTicksAdvanceOnlyWithFixedPhysicsSteps()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var hostScene = new Scene.Scene("Host");
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(hostManager, port);
        hostManager.MaxPlayers = 2;
        var hostStats = hostManager.Owner.AddComponent<NetworkStatistics>();
        var hostObject = hostScene.CreateObject("Body");
        hostObject.AddComponent<NetworkIdentity>().NetworkId = 42;
        hostObject.AddComponent<NetworkTransform>();

        var clientScene = new Scene.Scene("Client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        ConfigureTcpTransport(clientManager, port);
        var clientObject = clientScene.CreateObject("Body");
        clientObject.AddComponent<NetworkIdentity>().NetworkId = 42;
        clientObject.AddComponent<NetworkTransform>();

        var host = new PhysicsModule();
        var client = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(hostScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 300 && (clientManager.LocalPlayerId == 0 || host.RemoteNetworkPeerCount == 0); i++)
            {
                host.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            Assert.NotEqual(0, clientManager.LocalPlayerId);
            Assert.Equal(1, host.RemoteNetworkPeerCount);

            host.Update(frame);
            long sentBeforeRenderUpdates = hostStats.SnapshotsSent;
            for (int i = 0; i < 12; i++)
            {
                host.Update(frame);
                client.Update(frame);
                await Task.Delay(5);
            }
            host.Update(frame);
            Assert.Equal(sentBeforeRenderUpdates, hostStats.SnapshotsSent);

            for (int i = 0; i < 3; i++)
            {
                host.PrepareFixedStep(frame);
                host.FixedUpdate(frame);
                host.Update(frame);
            }
            await Task.Delay(50);
            host.Update(frame);
            Assert.True(hostStats.SnapshotsSent > sentBeforeRenderUpdates);
        }
        finally
        {
            client.Shutdown();
            host.Shutdown();
        }
    }

    [Fact]
    public void ServerInputIsDispatchedOnFixedPhysicsStep()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var scene = new Scene.Scene("Host");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(manager, port);
        var target = scene.CreateObject("Target");
        var identity = target.AddComponent<NetworkIdentity>();
        identity.NetworkId = 42;
        identity.OwnerId = 1;
        target.AddComponent<NetworkTransform>();
        byte[]? received = null;
        manager.InputReceived += (_, input) => received = input.ToArray();

        var host = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            Assert.True(manager.SendInput(identity, new byte[] { 4, 2 }));

            for (int i = 0; i < 12; i++)
                host.Update(frame);
            Assert.Null(received);

            host.PrepareFixedStep(frame);
            host.FixedUpdate(frame);

            Assert.Equal(new byte[] { 4, 2 }, received);
        }
        finally
        {
            host.Shutdown();
        }
    }

    [Fact]
    public void ServerProcessesAtMostOneQueuedCommandPerEntityOnEachFixedStep()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var scene = new Scene.Scene("Host");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(manager, port);
        var firstEntity = AddNetworkInputEntity(scene, "First", 42);
        var secondEntity = AddNetworkInputEntity(scene, "Second", 43);
        List<(int EntityId, byte Command)> received = [];
        manager.InputReceived += (identity, input) => received.Add((identity.NetworkId, input.Span[0]));

        var host = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            Assert.Equal(1, manager.LocalPlayerId);
            Assert.True(manager.SendInput(firstEntity, new byte[] { 1 }));
            Assert.True(manager.SendInput(secondEntity, new byte[] { 10 }));
            Assert.True(manager.SendInput(firstEntity, new byte[] { 2 }));
            Assert.True(manager.SendInput(secondEntity, new byte[] { 20 }));

            host.PrepareFixedStep(frame);
            Assert.Equal(2, received.Count);
            Assert.Equal((42, (byte)1), Assert.Single(received, command => command.EntityId == 42));
            Assert.Equal((43, (byte)10), Assert.Single(received, command => command.EntityId == 43));
            host.FixedUpdate(frame);

            host.PrepareFixedStep(frame);
            Assert.Equal(4, received.Count);
            Assert.Equal(new byte[] { 1, 2 }, received.Where(command => command.EntityId == 42).Select(command => command.Command).ToArray());
            Assert.Equal(new byte[] { 10, 20 }, received.Where(command => command.EntityId == 43).Select(command => command.Command).ToArray());
            host.FixedUpdate(frame);
        }
        finally
        {
            host.Shutdown();
        }
    }

    [Fact]
    public void ScheduledInputsApplyOnTargetTickAndKeepFirstDuplicatePerEntity()
    {
        int port = GetAvailablePort();
        var scene = new Scene.Scene("Scheduled host input");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.InputHistoryTicks = 16;
        ConfigureTcpTransport(manager, port);
        NetworkIdentity first = AddNetworkInputEntity(scene, "First", 42);
        NetworkIdentity second = AddNetworkInputEntity(scene, "Second", 43);
        List<(int EntityId, byte Command)> received = [];
        manager.InputReceived += (identity, input) => received.Add((identity.NetworkId, input.Span[0]));
        var host = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            long targetTick = manager.SimulationTick + 2;
            Assert.True(manager.SendInputAtTick(second, targetTick, new byte[] { 30 }));
            Assert.True(manager.SendInputAtTick(first, targetTick, new byte[] { 10 }));
            Assert.True(manager.SendInputAtTick(first, targetTick, new byte[] { 11 }));

            host.PrepareFixedStep(frame);
            Assert.Empty(received);
            host.FixedUpdate(frame);
            Assert.Equal(targetTick - 1, manager.SimulationTick);
            host.PrepareFixedStep(frame);

            Assert.Equal(new[] { (42, (byte)10), (43, (byte)30) }, received);
            host.FixedUpdate(frame);
            Assert.Equal(targetTick, manager.SimulationTick);
        }
        finally
        {
            host.Shutdown();
        }
    }

    [Fact]
    public void ScheduledInputsRejectZeroLateAndBeyondHistoryTicks()
    {
        int port = GetAvailablePort();
        var scene = new Scene.Scene("Scheduled host input bounds");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.InputHistoryTicks = 4;
        ConfigureTcpTransport(manager, port);
        NetworkIdentity identity = AddNetworkInputEntity(scene, "Entity", 42);
        List<byte> received = [];
        manager.InputReceived += (_, input) => received.Add(input.Span[0]);
        var host = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            Assert.False(manager.SendInputAtTick(identity, 0, new byte[] { 1 }));
            Assert.False(manager.SendInputAtTick(identity, manager.SimulationTick + manager.InputHistoryTicks + 1, new byte[] { 2 }));
            host.PrepareFixedStep(frame);
            host.FixedUpdate(frame);
            host.PrepareFixedStep(frame);
            host.FixedUpdate(frame);
            Assert.Equal(2, manager.SimulationTick);

            Assert.False(manager.SendInputAtTick(identity, 1, new byte[] { 3 }));
            host.PrepareFixedStep(frame);
            Assert.Empty(received);
            host.FixedUpdate(frame);
            Assert.Empty(received);
        }
        finally
        {
            host.Shutdown();
        }
    }

    [Fact]
    public void HostCanScheduleFromPreparedStepOnlyForTheFollowingStep()
    {
        int port = GetAvailablePort();
        var scene = new Scene.Scene("Scheduled input after preparation");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(manager, port);
        NetworkIdentity identity = AddNetworkInputEntity(scene, "Entity", 42);
        List<(byte Command, long Tick)> received = [];
        manager.InputReceived += (_, input) => received.Add((input.Span[0], manager.SimulationTick));
        var host = new PhysicsModule();
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            host.PrepareFixedStep(frame);
            long preparedTick = manager.SimulationTick;
            Assert.True(preparedTick > 0);
            Assert.False(manager.SendInputAtTick(identity, preparedTick, new byte[] { 1 }));
            Assert.True(manager.SendInputAtTick(identity, preparedTick + 1, new byte[] { 2 }));
            host.FixedUpdate(frame);
            Assert.Empty(received);

            host.PrepareFixedStep(frame);
            Assert.Equal(new[] { ((byte)2, preparedTick + 1) }, received);
            host.FixedUpdate(frame);
        }
        finally
        {
            host.Shutdown();
        }
    }

    [Fact]
    public async Task ClientPredictionDispatchesScheduledInputAndReplaysLateCorrection()
    {
        int port = GetAvailablePort();
        var serverScene = new Scene.Scene("Prediction server");
        NetworkManager serverManager = serverScene.CreateObject("Manager").AddComponent<NetworkManager>();
        serverManager.Mode = NetworkMode.Host;
        serverManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(serverManager, port);
        NetworkIdentity serverIdentity = AddNetworkInputEntity(serverScene, "Entity", 42);
        serverIdentity.OwnerId = 1;
        var serverBody = serverIdentity.Owner.AddComponent<NetworkRigidbody>();
        serverManager.InputReceived += (_, _) => serverBody.SetVelocity(new Vector3(6, 0, 0));

        var clientScene = new Scene.Scene("Prediction client");
        NetworkManager clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.ClientPrediction = true;
        clientManager.InputHistoryTicks = 32;
        ConfigureTcpTransport(clientManager, port);
        NetworkIdentity clientIdentity = AddNetworkInputEntity(clientScene, "Entity", 42);
        clientIdentity.OwnerId = 1;
        var clientBody = clientIdentity.Owner.AddComponent<NetworkRigidbody>();
        long received = 0;
        clientManager.AuthoritativeInputReceived += input => received = input.Tick;
        NetworkIdentity predictedOnlyIdentity = AddNetworkInputEntity(clientScene, "Predicted only", 43);
        predictedOnlyIdentity.OwnerId = 2;
        List<(int EntityId, byte Value, long Tick, bool Replaying)> inputs = [];
        List<(string Username, bool Replaying)> typedInputs = [];
        using var typedSubscription = clientManager.SubscribeInput<PlayerNameCommand>((_, input) => typedInputs.Add((input.Username, clientManager.IsReplaying)));
        clientManager.InputReceived += (identity, input) =>
        {
            if (identity == predictedOnlyIdentity && input.Span[0] == 23)
                clientBody.SetVelocity(new Vector3(-3, 0, 0));
            inputs.Add((identity.NetworkId, input.Span[0], clientManager.SimulationTick, clientManager.IsReplaying));
        };

        PhysicsModule server = new();
        PhysicsModule client = new();
        server.Initialize(ApplicationBuilder.Create().Build().Context);
        client.Initialize(ApplicationBuilder.Create().Build().Context);
        server.AttachScene(serverScene);
        client.AttachScene(clientScene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            server.Update(frame);
            client.Update(frame);
            for (int i = 0; i < 300 && received == 0; i++)
            {
                AdvanceServer();
                AdvanceClient();
                await Task.Delay(5);
            }
            Assert.Equal(2, clientManager.LocalPlayerId);
            Assert.True(received > 0);
            long targetTick = clientManager.SimulationTick + clientManager.PredictionLeadTicks;
            Assert.True(serverManager.SendInputAtTick(serverIdentity, targetTick, new byte[] { 17 }));
            Assert.True(clientManager.SendInput(predictedOnlyIdentity, new byte[] { 23 }));
            Assert.False(clientManager.SendInputAtTick(predictedOnlyIdentity, targetTick, new byte[] { 25 }));
            Assert.True(clientManager.SendInputAtTick(predictedOnlyIdentity, targetTick + 2, new byte[] { 29 }));
            Assert.True(clientManager.SendCommandAtTick(predictedOnlyIdentity, targetTick + 4, new PlayerNameCommand("moonway")));
            while (clientManager.SimulationTick < targetTick + 5)
                AdvanceClient();

            Assert.Contains((43, (byte)23, targetTick, false), inputs);
            Assert.Contains((43, (byte)29, targetTick + 2, false), inputs);
            Assert.Contains(("moonway", false), typedInputs);
            Assert.True(clientIdentity.Transform.Position.X < 0);
            while (serverManager.SimulationTick < targetTick)
                AdvanceServer();
            for (int i = 0; i < 100 && (received < targetTick || clientIdentity.Transform.Position.X < 0); i++)
            {
                await Task.Delay(5);
                AdvanceClient();
            }

            Assert.Contains((42, (byte)17, targetTick, true), inputs);
            Assert.Contains((43, (byte)29, targetTick + 2, true), inputs);
            Assert.Contains(("moonway", true), typedInputs);
            Assert.True(clientIdentity.Transform.Position.X > 0);
            Assert.False(clientManager.IsReplaying);
            Assert.True(client.TryGetBodyHandle(clientIdentity.Owner, out var handle));
            Assert.InRange(client.World.GetBodyLinearVelocity(handle).X, 5.8f, 6.01f);
            Assert.Throws<InvalidOperationException>(() => client.FixedUpdate(frame));

            void AdvanceServer()
            {
                server.PrepareFixedStep(frame);
                server.FixedUpdate(frame);
                server.Update(frame);
            }

            void AdvanceClient()
            {
                client.Update(frame);
                client.PrepareFixedStep(frame);
                client.FixedUpdate(frame);
            }
        }
        finally
        {
            client.Shutdown();
            server.Shutdown();
        }
    }

    private static int GetAvailablePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static NetworkIdentity AddNetworkInputEntity(Scene.Scene scene, string name, int networkId)
    {
        var entity = scene.CreateObject(name);
        var identity = entity.AddComponent<NetworkIdentity>();
        identity.NetworkId = networkId;
        identity.OwnerId = 1;
        entity.AddComponent<NetworkTransform>();
        return identity;
    }

    [Fact]
    public async Task OwnerPhysicsReplicatesPoseAndPresentationToOtherPeers()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var scenes = new List<Scene.Scene>();
        var modules = new List<PhysicsModule>();
        var managers = new List<NetworkManager>();
        var objects = new List<GameObject>();
        var networkTransforms = new List<NetworkTransform>();
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var scene = new Scene.Scene("Peer");
                var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
                manager.Mode = i == 0 ? NetworkMode.Host : NetworkMode.Client;
                ConfigureTcpTransport(manager, port);
                manager.MaxPlayers = 3;
                var obj = scene.CreateObject("Owned body");
                var identity = obj.AddComponent<NetworkIdentity>();
                identity.NetworkId = 42;
                identity.OwnerId = 2;
                var networkTransform = obj.AddComponent<NetworkTransform>();
                networkTransform.OwnerSimulatesPhysics = true;
                networkTransforms.Add(networkTransform);
                obj.AddComponent<Rigidbody>();
                obj.AddComponent<BoxCollider>();
                var module = new PhysicsModule { Gravity = Vector3.Zero };
                module.Initialize(ApplicationBuilder.Create().Build().Context);
                module.AttachScene(scene);
                scenes.Add(scene);
                managers.Add(manager);
                objects.Add(obj);
                modules.Add(module);
            }
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            for (int i = 0; i < 300 && (managers[1].LocalPlayerId == 0 || managers[2].LocalPlayerId == 0); i++)
            {
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            int owner = managers.FindIndex(manager => manager.LocalPlayerId == 2);
            Assert.True(owner > 0);
            modules[owner].Update(frame);
            Assert.True(modules[owner].TryGetBodyHandle(objects[owner], out var body));
            for (int i = 0; i < modules.Count; i++)
                if (i != owner) Assert.False(modules[i].TryGetBodyHandle(objects[i], out _));
            modules[owner].World.SetBodyVelocity(body, new Vector3(3, 0, 0), new Vector3(0, 2, 0));
            objects[owner].GetComponent<NetworkIdentity>()!.SetPresentationState(new byte[] { 4, 5, 6 });
            for (int i = 0; i < 300 && objects.Where((o, index) => index != owner).Any(o => o.Transform.Position.X < 0.1f || !o.GetComponent<NetworkIdentity>()!.PresentationState.Span.SequenceEqual(new byte[] { 4, 5, 6 }) || networkTransforms[objects.IndexOf(o)].LinearVelocity.X <= 0.1f || networkTransforms[objects.IndexOf(o)].AngularVelocity.Length <= 0.1f); i++)
            {
                foreach (var module in modules) module.PrepareFixedStep(frame);
                foreach (var module in modules) module.FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            foreach (var obj in objects)
            {
                Assert.True(obj.Transform.Position.X > 0.1f);
                Assert.Equal(new byte[] { 4, 5, 6 }, obj.GetComponent<NetworkIdentity>()!.PresentationState.ToArray());
                if (objects.IndexOf(obj) != owner)
                {
                    Assert.True(networkTransforms[objects.IndexOf(obj)].LinearVelocity.X > 0.1f);
                    Assert.True(networkTransforms[objects.IndexOf(obj)].AngularVelocity.Length > 0.1f);
                }
            }
        }
        finally
        {
            foreach (var module in modules) module.Shutdown();
        }
    }

    [Fact]
    public async Task GuestCannotPublishAnotherPlayersOwnerState()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var scene = new Scene.Scene("Host");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        ConfigureTcpTransport(manager, port);
        manager.MaxPlayers = 3;
        var target = scene.CreateObject("Target");
        var identity = target.AddComponent<NetworkIdentity>();
        identity.NetworkId = 42;
        identity.OwnerId = 1;
        target.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        var host = new PhysicsModule { Gravity = Vector3.Zero };
        host.Initialize(ApplicationBuilder.Create().Build().Context);
        host.AttachScene(scene);
        try
        {
            var frame = new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
            host.Update(frame);
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, port);
            using var connection = new NetworkConnection(socket);
            var welcome = await connection.ReceiveAsync();
            Assert.Equal(NetworkPacketKind.Welcome, welcome.Kind);
            Assert.Equal(2, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(welcome.Payload.Span));
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(0x364E4353u);
                writer.Write((ushort)0);
                writer.Write(42);
                writer.Write((byte)1);
                writer.Write(100f); writer.Write(0f); writer.Write(0f);
                writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(1f);
            }
            await connection.SendAsync(new NetworkPacket(NetworkPacketKind.OwnerState, 1, stream.ToArray()));
            for (int i = 0; i < 80; i++)
            {
                host.Update(frame);
                await Task.Delay(5);
            }
            Assert.Equal(Vector3.Zero, target.Transform.Position);
            Assert.True(identity.PresentationState.IsEmpty);
        }
        finally
        {
            host.Shutdown();
        }
    }

    private static void ConfigureTcpTransport(NetworkManager manager, int port)
    {
        var transport = manager.Owner.AddComponent<TcpTransport>();
        transport.Port = port;
        manager.Transport = new ComponentReference(transport.Id);
    }
}
