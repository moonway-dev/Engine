using System.Runtime.InteropServices;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class ClusterAbiTests
{
    [Fact]
    public void ClusterStreamsMatchTheShaderAbi()
    {
        Assert.Equal(ClusterData.SizeInBytes, Marshal.SizeOf<ClusterData>());
        Assert.Equal(ClusterGroup.SizeInBytes, Marshal.SizeOf<ClusterGroup>());
        Assert.Equal(48, Marshal.SizeOf<ClusterData>());
        Assert.Equal(32, Marshal.SizeOf<ClusterGroup>());
        Assert.Equal(32, Marshal.SizeOf<MeshClusterConstants>());
    }
}
