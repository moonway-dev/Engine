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
        manager.Mode = NetworkMode.Host;
        manager.Port = port;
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
        serverManager.Port = port;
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
        clientManager.Port = port;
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
        clientObject.AddComponent<NetworkTransform>();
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
                server.FixedUpdate(frame);
                server.Update(frame);
                client.Update(frame);
                await Task.Delay(10);
            }
            for (int i = 0; i < 300 && clientManager.LocalPlayerId == 0; i++)
            {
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
        var hostManager = hostScene.CreateObject("Manager").AddComponent<NetworkManager>();
        hostManager.Mode = NetworkMode.Host;
        hostManager.Transport = new ComponentReference(hostTransport.Id);
        hostManager.Port = port;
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
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.Transport = new ComponentReference(clientTransport.Id);
        clientManager.Port = port;
        var clientObject = clientScene.CreateObject("Player 2");
        var clientId = clientObject.AddComponent<NetworkIdentity>();
        clientId.NetworkId = 102;
        clientId.OwnerId = 2;
        clientObject.AddComponent<NetworkTransform>();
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
    public async Task HostAndFourClientsSpawnPrefabPlayers()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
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
                manager.Port = port;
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
                modules[0].FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            Assert.Equal(new byte[] { 11 }, received);
            modules[1].Shutdown();
            modules.RemoveAt(1);
            for (int i = 0; i < 300 && scenes[0].EnumerateHierarchy().Count(o => o.GetComponent<NetworkIdentity>() is not null) != 4; i++)
            {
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
        hostManager.Port = port;
        var hostObject = hostScene.CreateObject("Owned body");
        var hostIdentity = hostObject.AddComponent<NetworkIdentity>();
        hostIdentity.NetworkId = 42;
        hostIdentity.OwnerId = 2;
        hostObject.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
        var clientScene = new Scene.Scene("Client");
        var clientManager = clientScene.CreateObject("Manager").AddComponent<NetworkManager>();
        clientManager.Mode = NetworkMode.Client;
        clientManager.Port = port;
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
        try
        {
            for (int i = 0; i < 3; i++)
            {
                var scene = new Scene.Scene("Peer");
                var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
                manager.Mode = i == 0 ? NetworkMode.Host : NetworkMode.Client;
                manager.Port = port;
                manager.MaxPlayers = 3;
                var obj = scene.CreateObject("Owned body");
                var identity = obj.AddComponent<NetworkIdentity>();
                identity.NetworkId = 42;
                identity.OwnerId = 2;
                obj.AddComponent<NetworkTransform>().OwnerSimulatesPhysics = true;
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
            modules[owner].World.SetBodyVelocity(body, new Vector3(3, 0, 0));
            objects[owner].GetComponent<NetworkIdentity>()!.SetPresentationState(new byte[] { 4, 5, 6 });
            for (int i = 0; i < 300 && objects.Where((o, index) => index != owner).Any(o => o.Transform.Position.X < 0.1f || !o.GetComponent<NetworkIdentity>()!.PresentationState.Span.SequenceEqual(new byte[] { 4, 5, 6 })); i++)
            {
                modules[owner].FixedUpdate(frame);
                foreach (var module in modules) module.Update(frame);
                await Task.Delay(10);
            }
            foreach (var obj in objects)
            {
                Assert.True(obj.Transform.Position.X > 0.1f);
                Assert.Equal(new byte[] { 4, 5, 6 }, obj.GetComponent<NetworkIdentity>()!.PresentationState.ToArray());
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
        manager.Port = port;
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
                writer.Write(0x354E4353u);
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

}
