using Engine.Mathematics;
using Engine.Physics.Networking;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class SceneNetworkSnapshotTests
{
    [Fact]
    public void EncodingIsIndependentOfPlayerEntityAndAnimationParameterInsertionOrder()
    {
        var playersForward = new Dictionary<int, int>
        {
            [2] = 200,
            [1] = 100,
        };
        var playersReverse = new Dictionary<int, int>
        {
            [1] = 100,
            [2] = 200,
        };
        var parametersForward = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["Throttle"] = 0.75f,
            ["Steering"] = -0.25f,
            ["Speed"] = 4f,
        };
        var parametersReverse = new Dictionary<string, float>(StringComparer.Ordinal)
        {
            ["Speed"] = 4f,
            ["Steering"] = -0.25f,
            ["Throttle"] = 0.75f,
        };
        var statesForward = new Dictionary<int, SceneNetworkEntityState>
        {
            [200] = new(new SceneNetworkPose(new Vector3(1f, 2f, 3f), Quaternion.Identity,
                new Vector3(4f, 0f, 0f), new Vector3(0f, 2f, 0f)), new Vector3(1f, 1f, 1f), true,
                new SceneNetworkAnimation("Drive", 2.5f, 1.25f, true, true, parametersForward), new byte[] { 1, 2 }),
            [100] = new(new SceneNetworkPose(new Vector3(-1f, 0.5f, 8f), Quaternion.Identity), null, false, null, default),
        };
        var statesReverse = new Dictionary<int, SceneNetworkEntityState>
        {
            [100] = new(new SceneNetworkPose(new Vector3(-1f, 0.5f, 8f), Quaternion.Identity), null, false, null, default),
            [200] = new(new SceneNetworkPose(new Vector3(1f, 2f, 3f), Quaternion.Identity,
                new Vector3(4f, 0f, 0f), new Vector3(0f, 2f, 0f)), new Vector3(1f, 1f, 1f), true,
                new SceneNetworkAnimation("Drive", 2.5f, 1.25f, true, true, parametersReverse), new byte[] { 1, 2 }),
        };

        byte[] first = SceneNetworkSnapshot.Encode(statesForward, playersForward, 4096);
        byte[] second = SceneNetworkSnapshot.Encode(statesReverse, playersReverse, 4096);

        Assert.Equal(first, second);
    }
}
