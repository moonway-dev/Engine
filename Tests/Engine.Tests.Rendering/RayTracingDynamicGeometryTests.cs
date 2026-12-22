using System.Runtime.InteropServices;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class RayTracingDynamicGeometryTests
{
    [Fact]
    public void Prepare_UsesValidatedInverseForGameplayTransformUpdates()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [item], true);
        item.Position = new Vector3(-7f, 2f, 11f);
        item.Scale = new Vector3(0.02f, 3f, 0.5f);
        item.Rotation = Quaternion.FromAxisAngle(Vector3.UnitY, 0.73f);

        fixture.Scene.Prepare(0, [item], true);

        RayTracingSurfaceData surface = fixture.Surface(0);
        Assert.Equal(item.ModelMatrix, surface.Model);
        Assert.Equal(item.ModelMatrix.Invert(), surface.InverseModel);
        Assert.Equal(1u, fixture.Scene.GetFrame(0).InstanceCount);
        Assert.Single(fixture.Scene.DynamicMeshes(0));
    }

    [Fact]
    public void Prepare_MarksSkinnedMeshesDynamicAndStaticMeshesNot()
    {
        using SceneFixture fixture = new();
        RenderItem staticItem = fixture.CreateItem();
        RenderItem skinnedItem = fixture.CreateSkinnedItem();

        fixture.Scene.Prepare(0, [staticItem, skinnedItem], true);

        Assert.Equal<Mesh>([skinnedItem.Mesh], fixture.Scene.DynamicMeshes(0));
        Assert.Equal(0, skinnedItem.Mesh.VertexGeneration);
    }

    [Fact]
    public void Prepare_BuildsSkinnedBottomLevelWithAllowUpdateAndStaticWithout()
    {
        using SceneFixture fixture = new();
        RenderItem staticItem = fixture.CreateItem();
        RenderItem skinnedItem = fixture.CreateSkinnedItem();

        fixture.Scene.Prepare(0, [staticItem, skinnedItem], true);

        Assert.Equal(2, fixture.Device.SubmittedBuilds.Count);
        Assert.All(fixture.Device.SubmittedBuilds, build => Assert.False(build.Update));
        AccelerationStructureBuildDescription staticBuild = fixture.Device.SubmittedBuilds[0].Description;
        AccelerationStructureBuildDescription skinnedBuild = fixture.Device.SubmittedBuilds[1].Description;
        Assert.False(staticBuild.Flags.HasFlag(AccelerationStructureBuildFlags.AllowUpdate));
        Assert.True(skinnedBuild.Flags.HasFlag(AccelerationStructureBuildFlags.AllowUpdate));
        Assert.Equal(2, fixture.Scene.BottomLevelBuildCount);
        Assert.Equal(0, fixture.Scene.BottomLevelRefitCount);
    }

    [Fact]
    public void Prepare_GivesEveryFrameSlotItsOwnDynamicBottomLevel()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateSkinnedItem();
        RenderItem second = fixture.CreateItem();

        fixture.Scene.Prepare(0, [first, second], true);
        fixture.Scene.Prepare(1, [first, second], true);

        Assert.Equal(3, fixture.Device.SubmittedBuilds.Count);
        Assert.Single(fixture.Scene.GetFrame(0).DynamicGeometry);
        Assert.Single(fixture.Scene.GetFrame(1).DynamicGeometry);
        Assert.NotSame(fixture.Scene.GetFrame(0).DynamicGeometry[first.Mesh], fixture.Scene.GetFrame(1).DynamicGeometry[first.Mesh]);
        Assert.NotEqual(fixture.Scene.GetFrame(0).DynamicGeometry[first.Mesh].Structure.DeviceAddress,
            fixture.Scene.GetFrame(1).DynamicGeometry[first.Mesh].Structure.DeviceAddress);
    }

    [Fact]
    public void Prepare_SharesStaticBottomLevelAcrossFrameSlots()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();

        fixture.Scene.Prepare(0, [item], true);
        fixture.Scene.Prepare(1, [item], true);

        Assert.Single(fixture.Device.SubmittedBuilds);
        Assert.Equal(1, fixture.Scene.BottomLevelBuildCount);
    }

    [Fact]
    public void RefitDynamicGeometry_RefitsOnlyTheRequestedSlot()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [item], true);
        fixture.Scene.Prepare(1, [item], true);
        item.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer commandBuffer = new();

        fixture.Scene.RefitDynamicGeometry(commandBuffer, 1);

        Assert.Single(commandBuffer.Builds);
        Assert.Equal(fixture.Scene.GetFrame(1).DynamicGeometry[item.Mesh].Structure.DeviceAddress, commandBuffer.Builds[0].Structure.DeviceAddress);
        Assert.True(fixture.Scene.NeedsDynamicUpdate(0, item.Mesh));
        Assert.False(fixture.Scene.NeedsDynamicUpdate(1, item.Mesh));
    }

    [Fact]
    public void RefitDynamicGeometry_UpdatesOnlyMeshesWithNewVertexGeneration()
    {
        using SceneFixture fixture = new();
        RenderItem skinnedItem = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [skinnedItem], true);
        skinnedItem.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer commandBuffer = new();

        bool refit = fixture.Scene.RefitDynamicGeometry(commandBuffer, 0);

        Assert.True(refit);
        (_, bool update, ulong scratchOffset, AccelerationStructureBuildDescription description) = Assert.Single(commandBuffer.Builds);
        Assert.True(update);
        Assert.Equal(0UL, scratchOffset % 256UL);
        Assert.Same(skinnedItem.Mesh.VertexBuffer, Assert.IsType<TriangleGeometry>(Assert.Single(description.Geometries)).VertexBuffer);
        Assert.Equal(1, fixture.Scene.BottomLevelRefitCount);
        Assert.Contains(commandBuffer.Barriers, barrier =>
            barrier.SourceStages == PipelineStages.AccelerationStructureBuild
            && barrier.DestinationStages.HasFlag(PipelineStages.RayTracingShader)
            && barrier.DestinationAccess.HasFlag(ResourceAccess.AccelerationStructureRead));
    }

    [Fact]
    public void RefitDynamicGeometry_SkipsUnchangedPose()
    {
        using SceneFixture fixture = new();
        RenderItem skinnedItem = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [skinnedItem], true);
        skinnedItem.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer first = new();
        fixture.Scene.RefitDynamicGeometry(first, 0);
        using RecordingCommandBuffer second = new();

        bool refit = fixture.Scene.RefitDynamicGeometry(second, 0);

        Assert.False(refit);
        Assert.Empty(second.Builds);
        Assert.Equal(1, fixture.Scene.BottomLevelRefitCount);
    }

    [Fact]
    public void RefitDynamicGeometry_IgnoresStaticMeshes()
    {
        using SceneFixture fixture = new();
        RenderItem staticItem = fixture.CreateItem();
        fixture.Scene.Prepare(0, [staticItem], true);
        staticItem.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer commandBuffer = new();

        bool refit = fixture.Scene.RefitDynamicGeometry(commandBuffer, 0);

        Assert.False(refit);
        Assert.Empty(commandBuffer.Builds);
        Assert.Empty(fixture.Scene.DynamicMeshes(0));
    }

    [Fact]
    public void RefitDynamicGeometry_DisabledLeavesBottomLevelsAtBindPose()
    {
        using SceneFixture fixture = new(dynamicGeometry: false);
        RenderItem skinnedItem = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [skinnedItem], true);
        skinnedItem.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer commandBuffer = new();

        bool refit = fixture.Scene.RefitDynamicGeometry(commandBuffer, 0);

        Assert.False(refit);
        Assert.Empty(commandBuffer.Builds);
        Assert.Equal(0, fixture.Scene.BottomLevelRefitCount);
    }

    [Fact]
    public void RefitDynamicGeometry_GivesEveryMeshItsOwnAlignedScratchRange()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateSkinnedItem();
        RenderItem second = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [first, second], true);
        first.Mesh.MarkVertexBufferWritten();
        second.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer commandBuffer = new();

        fixture.Scene.RefitDynamicGeometry(commandBuffer, 0);

        Assert.Equal(2, commandBuffer.Builds.Count);
        Assert.All(commandBuffer.Builds, build => Assert.True(build.Update));
        ulong[] offsets = commandBuffer.Builds.Select(build => build.ScratchOffset).Order().ToArray();
        Assert.Equal(offsets.Length, offsets.Distinct().Count());
        Assert.All(offsets, offset => Assert.Equal(0UL, offset % 256UL));
        Assert.True(offsets[1] - offsets[0] >= 256UL);
    }

    [Fact]
    public void RefitDynamicGeometry_TracksEachMeshGenerationIndependently()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateSkinnedItem();
        RenderItem second = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [first, second], true);
        first.Mesh.MarkVertexBufferWritten();
        second.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer initial = new();
        fixture.Scene.RefitDynamicGeometry(initial, 0);
        second.Mesh.MarkVertexBufferWritten();
        using RecordingCommandBuffer commandBuffer = new();

        bool refit = fixture.Scene.RefitDynamicGeometry(commandBuffer, 0);

        Assert.True(refit);
        Assert.Single(commandBuffer.Builds);
        Assert.Equal(3, fixture.Scene.BottomLevelRefitCount);
    }

    [Fact]
    public void Prepare_KeepsShadingGeometryForSkinnedMeshes()
    {
        using SceneFixture fixture = new();
        RenderItem skinnedItem = fixture.CreateSkinnedItem(4);
        fixture.Scene.Prepare(0, [skinnedItem], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);

        RayTracingVertexData[] vertices = MemoryMarshal
            .Cast<byte, RayTracingVertexData>(fixture.Device.Data(frame.Vertices!))
            .ToArray();

        Assert.Equal(4, vertices.Length);
        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), vertices[0].Tangent);
        Assert.Equal((0u, 0u), frame.ShadingOffsets[skinnedItem.Mesh]);
    }

    [Fact]
    public void RefitDynamicGeometry_RejectsUnknownFrameSlot()
    {
        using SceneFixture fixture = new();
        RenderItem skinnedItem = fixture.CreateSkinnedItem();
        fixture.Scene.Prepare(0, [skinnedItem], true);
        using RecordingCommandBuffer commandBuffer = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Scene.RefitDynamicGeometry(commandBuffer, 2));
    }
}
