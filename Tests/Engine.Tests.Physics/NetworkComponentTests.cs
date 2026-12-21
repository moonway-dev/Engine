using Engine.Mathematics;
using Engine.Scene;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;

namespace Engine.Tests.Physics;

internal sealed class NetworkDepthProbe
{
    public NetworkDepthProbe? Child;
}

[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(NetworkDepthProbe))]
internal partial class NetworkTestJsonContext : JsonSerializerContext;

public sealed class NetworkComponentTests
{
    private sealed record TestCommand(int Direction, string Username);
    private sealed record OtherCommand(int Direction, string Username);
    private sealed record TestState(string Username, float Speed);

    [Fact]
    public void GeneratedNetworkMetadataPreservesEnvelopeDepthAndWireFormat()
    {
        var value = new NetworkDepthProbe { Child = new() };
        string Envelope(int payloadDepth) => "{\"Type\":\"" + typeof(NetworkDepthProbe).FullName + "\",\"Value\":"
            + string.Concat(Enumerable.Repeat("{\"Child\":", payloadDepth - 1)) + "{}" + new string('}', payloadDepth);
        byte[] accepted = Encoding.UTF8.GetBytes(Envelope(15));
        byte[] rejected = Encoding.UTF8.GetBytes(Envelope(16));
        byte[] before = NetworkData.Serialize(value);
        NetworkDepthProbe deep = new();
        for (int i = 1; i < 15; i++) deep = new() { Child = deep };
        byte[] deepBefore = NetworkData.Serialize(deep);
        Assert.Throws<System.Text.Json.JsonException>(() => NetworkData.Serialize(new NetworkDepthProbe { Child = deep }));
        Assert.True(NetworkData.TryDeserialize(accepted, out NetworkDepthProbe? _));
        Assert.False(NetworkData.TryDeserialize(rejected, out NetworkDepthProbe? _));
        NetworkData.RegisterTypeInfo(NetworkTestJsonContext.Default.NetworkDepthProbe);
        Assert.Equal(before, NetworkData.Serialize(value));
        Assert.Equal(deepBefore, NetworkData.Serialize(deep));
        Assert.True(Record.Exception(() => NetworkData.Serialize(new NetworkDepthProbe { Child = deep }))
            is System.Text.Json.JsonException or InvalidOperationException);
        Assert.True(NetworkData.TryDeserialize(accepted, out NetworkDepthProbe? _));
        Assert.False(NetworkData.TryDeserialize(rejected, out NetworkDepthProbe? _));
        Assert.True(NetworkData.TryDeserialize(before, out NetworkDepthProbe? decoded));
        Assert.NotNull(decoded!.Child);
    }

    [Theory]
    [InlineData(NetworkMode.Offline, false, false, false, false)]
    [InlineData(NetworkMode.Server, false, true, false, false)]
    [InlineData(NetworkMode.Client, true, false, false, true)]
    [InlineData(NetworkMode.Host, true, true, true, true)]
    public void NetworkRolesAndLocalOwnershipReflectCurrentMode(NetworkMode mode, bool client, bool server, bool host, bool local)
    {
        var scene = new Scene.Scene();
        var identity = scene.CreateObject("Player").AddComponent<NetworkIdentity>();
        identity.OwnerId = 7;
        Assert.False(identity.IsLocalPlayer);
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = mode;
        manager.LocalPlayerId = 7;
        Assert.Equal(client, manager.IsClient);
        Assert.Equal(server, manager.IsServer);
        Assert.Equal(host, manager.IsHost);
        Assert.Equal(mode == NetworkMode.Client, manager.IsClientOnly);
        Assert.Equal(mode == NetworkMode.Server, manager.IsServerOnly);
        Assert.Equal(mode == NetworkMode.Offline, manager.IsOffline);
        Assert.Equal(local, identity.IsLocalPlayer);
        manager.LocalPlayerId = 0;
        Assert.False(identity.IsLocalPlayer);
        manager.LocalPlayerId = 8;
        Assert.False(identity.IsLocalPlayer);
        manager.LocalPlayerId = 7;
        manager.Mode = NetworkMode.Offline;
        Assert.False(identity.IsLocalPlayer);
    }

    [Fact]
    public void TypedCommandsDispatchOnlyMatchingTypesAndRespectReplayAndDisposal()
    {
        var scene = new Scene.Scene();
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        var identity = scene.CreateObject("Player").AddComponent<NetworkIdentity>();
        manager.BindInputSender((target, payload) => { manager.DispatchInput(target, payload); return true; });
        TestCommand? received = null;
        int otherCalls = 0;
        using var subscription = manager.SubscribeInput<TestCommand>((target, command) =>
        {
            Assert.Same(identity, target);
            received = command;
        });
        using var other = manager.SubscribeInput<OtherCommand>((_, _) => otherCalls++);
        Assert.True(manager.SendCommand(identity, new TestCommand(1, "moonway")));
        Assert.Equal(new TestCommand(1, "moonway"), received);
        Assert.Equal(0, otherCalls);
        received = null;
        manager.IsReplaying = true;
        Assert.False(manager.SendCommand(identity, new TestCommand(2, "ignored")));
        Assert.Null(received);
        manager.IsReplaying = false;
        subscription.Dispose();
        Assert.True(manager.SendCommand(identity, new TestCommand(3, "ignored")));
        Assert.Null(received);
        manager.DispatchInput(identity, new byte[] { 1, 2, 3 });
        Assert.Equal(0, otherCalls);
    }

    [Fact]
    public void TypedStateRoundTripsAndRejectsWrongTypeAndOversizedState()
    {
        var identity = new Scene.Scene().CreateObject("Player").AddComponent<NetworkIdentity>();
        identity.SetState(new TestState("moonway", 42f));
        Assert.True(identity.TryGetState(out TestState? state));
        Assert.Equal(new TestState("moonway", 42f), state);
        Assert.False(identity.TryGetState(out TestCommand? _));
        Assert.Throws<ArgumentOutOfRangeException>(() => identity.SetState(new TestState(new string('x', 2048), 0)));
        Assert.True(identity.TryGetState(out state));
        Assert.Equal("moonway", state!.Username);
    }

    [Fact]
    public void MovingManagerPreservesInstancesAndComponentReferences()
    {
        var source = new Scene.Scene("Menu");
        var target = new Scene.Scene("Game");
        var root = source.CreateObject("Manager");
        var manager = root.AddComponent<NetworkManager>();
        var child = source.CreateObject("Transport", root);
        var transport = child.AddComponent<TcpTransport>();
        manager.Transport = new ComponentReference(transport.Id);

        source.MoveRootTo(root, target);

        Assert.Null(source.FindById(root.Id));
        Assert.Null(source.FindById(child.Id));
        Assert.Same(root, target.FindById(root.Id));
        Assert.Same(child, target.FindById(child.Id));
        Assert.Same(manager, root.GetComponent<NetworkManager>());
        Assert.Same(transport, manager.Transport.Resolve<TcpTransport>(target));
        Assert.Same(target, child.Scene);
    }

    [Fact]
    public void NetworkSceneStarterReceivesRequestedMode()
    {
        var manager = new Scene.Scene().CreateObject("Manager").AddComponent<NetworkManager>();
        SceneLoadRequest? request = null;
        manager.Owner.Scene.SceneLoader = value => { request = value; return true; };

        Assert.True(manager.StartClientAndLoadScene("Scenes/Game.scene"));
        Assert.Equal("Scenes/Game.scene", request!.Path);
        request.Prepare?.Invoke(new Scene.Scene());
        request.Completed?.Invoke();
        Assert.True(manager.Owner.IsDontDestroyOnLoad);
        Assert.Equal(NetworkMode.Client, manager.Mode);
    }

    [Fact]
    public void PlayStartMarksOnlyRootManagerAndIsIdempotent()
    {
        var editScene = new Scene.Scene("Edit");
        var editManager = editScene.CreateObject("Manager").AddComponent<NetworkManager>();
        var playScene = editScene.Clone(CloneIdPolicy.PreserveIds);
        var playManager = playScene.FindById(editManager.Owner.Id)!.GetComponent<NetworkManager>()!;
        Assert.False(editManager.Owner.IsDontDestroyOnLoad);
        Assert.False(playManager.Owner.IsDontDestroyOnLoad);
        playManager.OnPlayStart();
        playManager.OnPlayStart();
        Assert.True(playManager.Owner.IsDontDestroyOnLoad);
        Assert.False(editManager.Owner.IsDontDestroyOnLoad);

        var child = playScene.CreateObject("Child", playScene.CreateObject("Parent"));
        child.AddComponent<NetworkManager>().OnPlayStart();
        Assert.False(child.IsDontDestroyOnLoad);
    }

    [Fact]
    public void OfflineTransitionStopsImmediatelyAndRestoresStateOnFailure()
    {
        var manager = new Scene.Scene().CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.OfflineScene = new AssetReference("menu.scene");
        SceneLoadRequest? request = null;
        manager.Owner.Scene.SceneLoader = value => { request = value; return true; };

        Assert.True(manager.LoadOfflineScene());
        Assert.Equal(NetworkMode.Offline, manager.Mode);
        Assert.False(manager.Enabled);
        Assert.Equal("Loading scene", manager.Status);
        Assert.False(manager.StartClientAndLoadScene("other.scene"));
        request!.Failed?.Invoke("Load failed");
        Assert.Equal(NetworkMode.Host, manager.Mode);
        Assert.True(manager.Enabled);
        Assert.Equal("Load failed", manager.Status);

        Assert.True(manager.LoadOfflineScene());
        request!.Completed?.Invoke();
        Assert.Equal(NetworkMode.Offline, manager.Mode);
        Assert.False(manager.Enabled);
        Assert.True(manager.StartClientAndLoadScene("game.scene"));
        request!.Completed?.Invoke();
        Assert.Equal(NetworkMode.Client, manager.Mode);
        Assert.True(manager.Enabled);
    }

    [Fact]
    public void RejectedAndSynchronousFailedOfflineLoadsRestoreStateAndPreserveError()
    {
        var manager = new Scene.Scene().CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.OfflineScene = new AssetReference("menu.scene");
        manager.Owner.Scene.SceneLoader = _ => false;
        Assert.False(manager.LoadOfflineScene());
        Assert.Equal(NetworkMode.Host, manager.Mode);
        Assert.True(manager.Enabled);

        manager.Owner.Scene.SceneLoader = request => { request.Failed?.Invoke("Missing scene"); return false; };
        Assert.False(manager.LoadOfflineScene());
        Assert.Equal(NetworkMode.Host, manager.Mode);
        Assert.True(manager.Enabled);
        Assert.Equal("Missing scene", manager.Status);
    }

    [Fact]
    public void LegacyTransportNameAndComponentReferenceLoadFromScene()
    {
        var scene = new Scene.Scene("Network");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        var transport = scene.CreateObject("Transport").AddComponent<TcpTransport>();
        JsonNode json = JsonNode.Parse(SceneSerializer.ToJson(scene))!;
        JsonNode managerNode = json["objects"]!.AsArray()
            .SelectMany(obj => obj!["components"]!.AsArray())
            .Single(component => (string?)component!["type"] == "NetworkManager")!;
        JsonObject properties = managerNode["properties"]!.AsObject();
        properties["Transport"] = "CustomTransport";
        properties["TransportComponent"] = transport.Id.ToString();
        properties.Remove("TransportName");
        managerNode["referenceKinds"] = new JsonObject { ["TransportComponent"] = "Component" };
        var loaded = SceneSerializer.FromJson(json.ToJsonString(), new ComponentRegistry());
        var restored = loaded.FindById(manager.Owner.Id)!.GetComponent<NetworkManager>()!;
        Assert.Equal("CustomTransport", restored.TransportName);
        Assert.Equal(transport.Id, restored.Transport.Id);
        Assert.Same(loaded.FindById(transport.Owner.Id)!.GetComponent<TcpTransport>(), restored.Transport.Resolve<TcpTransport>(loaded));
        var clone = loaded.Clone(CloneIdPolicy.GenerateNewIds);
        var clonedManager = clone.FindByName("Manager")!.GetComponent<NetworkManager>()!;
        var clonedTransport = clone.FindByName("Transport")!.GetComponent<TcpTransport>()!;
        Assert.NotEqual(transport.Id, clonedTransport.Id);
        Assert.Same(clonedTransport, clonedManager.Transport.Resolve<TcpTransport>(clone));
    }

    [Fact]
    public void TransportComponentReferenceRoundTripsThroughSceneSerialization()
    {
        var scene = new Scene.Scene("Network");
        var manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        var transport = scene.CreateObject("Transport").AddComponent<TcpTransport>();
        manager.Transport = new ComponentReference(transport.Id);

        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene), new ComponentRegistry());
        var restoredManager = loaded.FindById(manager.Owner.Id)!.GetComponent<NetworkManager>()!;
        var restoredTransport = loaded.FindById(transport.Owner.Id)!.GetComponent<TcpTransport>()!;

        Assert.Equal(transport.Id, restoredManager.Transport.Id);
        Assert.Same(restoredTransport, restoredManager.Transport.Resolve<TcpTransport>(loaded));
    }

    [Fact]
    public void KcpTransportSettingsRoundTripAndConfigureRuntimeTransport()
    {
        var scene = new Scene.Scene("Network");
        var root = scene.CreateObject("Network");
        var manager = root.AddComponent<NetworkManager>();
        var transport = Assert.IsType<KcpTransport>(root.AddComponent("KcpTransport"));
        Assert.Equal(new Engine.Core.Networking.KcpTransportSettings(),
            Assert.IsType<Engine.Core.Networking.KcpNetworkTransport>(transport.CreateTransport()).Settings);
        transport.Port = 9000;
        transport.NoDelay = false;
        transport.Interval = 30;
        transport.Timeout = 15000;
        transport.FastResend = 1;
        transport.CongestionWindow = true;
        transport.SendWindowSize = 512;
        transport.ReceiveWindowSize = 1024;
        manager.Transport = new ComponentReference(transport.Id);

        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene), new ComponentRegistry());
        var restoredManager = loaded.FindById(root.Id)!.GetComponent<NetworkManager>()!;
        var restoredTransport = Assert.IsType<KcpTransport>(restoredManager.Transport.Resolve<NetworkTransportComponent>(loaded));
        Assert.Equal(transport.Id, restoredTransport.Id);
        Assert.Equal(new Engine.Core.Networking.KcpTransportSettings
        {
            Port = 9000,
            NoDelay = false,
            Interval = 30,
            Timeout = 15000,
            FastResend = 1,
            CongestionWindow = true,
            SendWindowSize = 512,
            ReceiveWindowSize = 1024,
        }, Assert.IsType<Engine.Core.Networking.KcpNetworkTransport>(restoredTransport.CreateTransport()).Settings);
        Assert.Null(typeof(NetworkManager).GetProperty("Port"));
    }

    [Fact]
    public void BuiltInComponentsRoundTripThroughSceneSerialization()
    {
        var scene = new Scene.Scene("Network");
        var obj = scene.CreateObject("Body");
        var identity = Assert.IsType<NetworkIdentity>(obj.AddComponent("NetworkIdentity"));
        identity.NetworkId = 12;
        identity.OwnerId = 3;
        var transform = Assert.IsType<NetworkTransform>(obj.AddComponent("NetworkTransform"));
        transform.SynchronizeRotation = false;
        transform.SynchronizeScale = false;
        obj.AddComponent<NetworkAnimator>().SynchronizePlaybackTime = false;
        obj.AddComponent<NetworkVisibility>().SynchronizeActiveState = false;
        obj.AddComponent<NetworkStatistics>().SnapshotsSent = 42;
        obj.AddComponent<NetworkObserver>().OwnerOnly = false;
        var body = Assert.IsType<NetworkRigidbody>(obj.AddComponent("NetworkRigidbody"));
        body.HalfSize = new Vector3(1, 2, 3);
        body.InitialVelocity = new Vector3(4, 5, 6);
        var transport = Assert.IsType<TcpTransport>(obj.AddComponent("TcpTransport"));
        transport.Port = 9000;
        var manager = Assert.IsType<NetworkManager>(obj.AddComponent("NetworkManager"));
        manager.Mode = NetworkMode.Server;
        manager.Status = "Running";
        var loaded = SceneSerializer.FromJson(SceneSerializer.ToJson(scene), new ComponentRegistry());
        var restored = loaded.FindById(obj.Id)!;
        Assert.Equal(12, restored.GetComponent<NetworkIdentity>()!.NetworkId);
        Assert.Equal(3, restored.GetComponent<NetworkIdentity>()!.OwnerId);
        Assert.False(restored.GetComponent<NetworkTransform>()!.SynchronizeRotation);
        Assert.False(restored.GetComponent<NetworkTransform>()!.SynchronizeScale);
        Assert.False(restored.GetComponent<NetworkAnimator>()!.SynchronizePlaybackTime);
        Assert.False(restored.GetComponent<NetworkVisibility>()!.SynchronizeActiveState);
        Assert.Equal(0, restored.GetComponent<NetworkStatistics>()!.SnapshotsSent);
        Assert.False(restored.GetComponent<NetworkObserver>()!.OwnerOnly);
        Assert.Equal(new Vector3(1, 2, 3), restored.GetComponent<NetworkRigidbody>()!.HalfSize);
        Assert.Equal(new Vector3(4, 5, 6), restored.GetComponent<NetworkRigidbody>()!.InitialVelocity);
        Assert.Equal(NetworkMode.Server, restored.GetComponent<NetworkManager>()!.Mode);
        var restoredTransport = restored.GetComponent<TcpTransport>()!;
        Assert.Equal(9000, restoredTransport.Port);
        Assert.Equal(9000, restoredTransport.CreateTransport().Port);
        Assert.Equal("Offline", restored.GetComponent<NetworkManager>()!.Status);
    }
}
