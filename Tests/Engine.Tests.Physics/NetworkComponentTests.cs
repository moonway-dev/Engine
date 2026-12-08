using Engine.Mathematics;
using Engine.Scene;
using System.Text.Json.Nodes;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class NetworkComponentTests
{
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
        string? path = null;
        NetworkMode mode = NetworkMode.Offline;
        manager.BindSceneStarter((source, requestedPath, requestedMode) =>
        {
            Assert.Same(manager, source);
            path = requestedPath;
            mode = requestedMode;
            return true;
        });

        Assert.True(manager.StartClientAndLoadScene("Scenes/Game.scene"));
        Assert.Equal("Scenes/Game.scene", path);
        Assert.Equal(NetworkMode.Client, mode);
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
        var manager = Assert.IsType<NetworkManager>(obj.AddComponent("NetworkManager"));
        manager.Mode = NetworkMode.Server;
        manager.Port = 9000;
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
        Assert.Equal(9000, restored.GetComponent<NetworkManager>()!.Port);
        Assert.Equal("Offline", restored.GetComponent<NetworkManager>()!.Status);
    }
}
