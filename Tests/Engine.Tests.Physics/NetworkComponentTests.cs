using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class NetworkComponentTests
{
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
