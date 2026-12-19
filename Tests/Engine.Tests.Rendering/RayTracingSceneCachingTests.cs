using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using System.Runtime.InteropServices;
using Engine.Backends.Null;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class RayTracingSceneCachingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prepare_UnchangedSlotSkipsEveryBufferWrite(bool mapped)
    {
        using SceneFixture fixture = new(mapped);
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        IReadOnlyList<ITexture> textures = frame.Textures;
        int uploads = fixture.Device.Uploads.Count;
        int maps = fixture.Device.MapCalls;

        fixture.Scene.Prepare(0, [item], true);

        Assert.Equal(uploads, fixture.Device.Uploads.Count);
        Assert.Equal(maps, fixture.Device.MapCalls);
        Assert.Same(textures, frame.Textures);
        Assert.Equal(MemoryUsage.CpuToGpu, frame.Instances!.Memory);
        Assert.Equal(MemoryUsage.CpuToGpu, frame.Surfaces!.Memory);
        Assert.Equal(MemoryUsage.GpuOnly, frame.Vertices!.Memory);
        Assert.Equal(MemoryUsage.GpuOnly, frame.Indices!.Memory);
        Assert.Equal(1, fixture.Scene.BottomLevelBuildCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prepare_TransformChangeWritesOnlyInstancesAndSurfaces(bool mapped)
    {
        using SceneFixture fixture = new(mapped);
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        int vertexWrites = fixture.Device.Writes(frame.Vertices!);
        int indexWrites = fixture.Device.Writes(frame.Indices!);
        int instanceWrites = fixture.Device.Writes(frame.Instances!);
        int surfaceWrites = fixture.Device.Writes(frame.Surfaces!);
        item.Position = new Vector3(2f, 3f, 4f);
        item.Scale = new Vector3(2f, 1f, 3f);

        fixture.Scene.Prepare(0, [item], true);

        Assert.Equal(vertexWrites, fixture.Device.Writes(frame.Vertices!));
        Assert.Equal(indexWrites, fixture.Device.Writes(frame.Indices!));
        Assert.Equal(instanceWrites + 1, fixture.Device.Writes(frame.Instances!));
        Assert.Equal(surfaceWrites + 1, fixture.Device.Writes(frame.Surfaces!));
        RayTracingSurfaceData surface = fixture.Surface(0);
        Assert.Equal(item.ModelMatrix, surface.Model);
        Assert.Equal(item.ModelMatrix.Invert(), surface.InverseModel);
        RayTracingInstance instance = MemoryMarshal.Read<RayTracingInstance>(fixture.Device.Data(frame.Instances!));
        Assert.Equal(surface.Model.M14, instance.M14);
        Assert.Equal(surface.Model.M24, instance.M24);
        Assert.Equal(surface.Model.M34, instance.M34);
    }

    [Fact]
    public void Prepare_MaterialValuesRefreshWithoutParamsDirtyOrGeometryUploads()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        int uploads = fixture.Device.Uploads.Count;
        item.Material.ParamsDirty = false;
        item.Material.Roughness = 0.27f;
        item.Material.UvOffset = new Vector2(0.1f, 0.2f);
        item.Material.EmissionColor = new Vector3(0.3f, 0.4f, 0.5f);

        fixture.Scene.Prepare(0, [item], true);

        NullBufferUpload upload = Assert.Single(fixture.Device.Uploads.Skip(uploads));
        Assert.Same(frame.Surfaces, upload.Buffer);
        Assert.Equal(item.Material.ToData(), fixture.Surface(0).Material);
        Assert.False(item.Material.ParamsDirty);
    }

    [Fact]
    public void Prepare_TextureIdentityChangeRefreshesTableWithoutBufferUploads()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        IReadOnlyList<ITexture> previous = frame.Textures;
        int uploads = fixture.Device.Uploads.Count;
        using ITexture texture = fixture.Device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(1, 1), Format = TextureFormat.R8G8B8A8Srgb,
        });
        item.Material.AlbedoTexture = texture;
        item.Material.EmissionTexture = texture;

        fixture.Scene.Prepare(0, [item], true);

        Assert.Equal(uploads, fixture.Device.Uploads.Count);
        Assert.NotSame(previous, frame.Textures);
        Assert.Same(texture, frame.Textures[0]);
        Assert.Same(texture, frame.Textures[5]);
        Assert.Equal(24, frame.Textures.Count);
        Assert.Same(fixture.Defaults.WhiteSrgb, frame.Textures[18]);
        IReadOnlyList<ITexture> refreshed = frame.Textures;
        fixture.Scene.Prepare(0, [item], true);
        Assert.Same(refreshed, frame.Textures);
    }

    [Fact]
    public void Prepare_CacheIsIndependentForEveryFrameSlot()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        fixture.Scene.Prepare(1, [item], true);
        RayTracingScene.FrameResources first = fixture.Scene.GetFrame(0);
        RayTracingScene.FrameResources second = fixture.Scene.GetFrame(1);
        Assert.NotSame(first.Vertices, second.Vertices);
        Assert.Equal(1, fixture.Device.Writes(first.Vertices!));
        Assert.Equal(1, fixture.Device.Writes(second.Vertices!));
        item.Position = new Vector3(5f, 0f, 0f);
        fixture.Scene.Prepare(1, [item], true);
        Assert.Equal(0f, fixture.Surface(0).Model.M14);
        Assert.Equal(5f, fixture.Surface(1).Model.M14);
        int uploads = fixture.Device.Uploads.Count;

        fixture.Scene.Prepare(0, [item], true);

        Assert.Equal(2, fixture.Device.Uploads.Count - uploads);
        Assert.Equal(5f, fixture.Surface(0).Model.M14);
        Assert.Equal(1, fixture.Device.Writes(first.Vertices!));
        Assert.Equal(1, fixture.Device.Writes(second.Vertices!));
        uploads = fixture.Device.Uploads.Count;
        fixture.Scene.Prepare(1, [item], true);
        Assert.Equal(uploads, fixture.Device.Uploads.Count);
    }

    [Fact]
    public void Prepare_OrderedMeshChangeKeepsEverySurfaceOnItsOwnGeometry()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateItem();
        RenderItem second = fixture.CreateItem(vertexCount: 4);
        fixture.Scene.Prepare(0, [first, second], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        IBuffer vertices = frame.Vertices!;
        IBuffer indices = frame.Indices!;
        uint firstOffset = fixture.Surface(0).VertexOffset;
        uint secondOffset = fixture.Surface(0, 1).VertexOffset;
        int vertexWrites = fixture.Device.Writes(vertices);
        int indexWrites = fixture.Device.Writes(indices);

        fixture.Scene.Prepare(0, [second, first], true);

        Assert.Same(vertices, frame.Vertices);
        Assert.Same(indices, frame.Indices);
        Assert.Equal(vertexWrites, fixture.Device.Writes(vertices));
        Assert.Equal(indexWrites, fixture.Device.Writes(indices));
        Assert.Equal(secondOffset, fixture.Surface(0).VertexOffset);
        Assert.Equal(firstOffset, fixture.Surface(0, 1).VertexOffset);
        Assert.Equal(second.Mesh.RayTracingVertices![0].Position, VertexAt(fixture, frame, fixture.Surface(0).VertexOffset));
        Assert.Equal(first.Mesh.RayTracingVertices![0].Position, VertexAt(fixture, frame, fixture.Surface(0, 1).VertexOffset));
        Assert.Equal(2, fixture.Scene.BottomLevelBuildCount);
    }

    [Fact]
    public void Prepare_GeometrySwapRefitsTopLevelInsteadOfRebuildingIt()
    {
        using SceneFixture fixture = new();
        (RenderItem item, Mesh source, Mesh proxy) = fixture.CreateProxyItem();
        fixture.Scene.Prepare(0, [new RayTracingDrawItem(item, source)], true);
        using (RecordingCommandBuffer first = new())
        {
            fixture.Scene.BuildTopLevel(first, 0);
            fixture.Device.Submit(first);
        }
        long revision = fixture.Scene.GeometryRevision;
        int builds = fixture.Scene.TopLevelBuildCount;
        int updates = fixture.Scene.TopLevelUpdateCount;

        fixture.Scene.Prepare(0, [new RayTracingDrawItem(item, proxy)], true);
        using (RecordingCommandBuffer second = new())
        {
            fixture.Scene.BuildTopLevel(second, 0);
            fixture.Device.Submit(second);
        }

        Assert.Equal(2, fixture.Scene.BottomLevelBuildCount);
        Assert.Equal(builds, fixture.Scene.TopLevelBuildCount);
        Assert.True(fixture.Scene.TopLevelUpdateCount > updates, "the top level should be refitted, not rebuilt");
        Assert.Equal(revision, fixture.Scene.GeometryRevision);
        Assert.Same(fixture.Scene.GetFrame(0).ItemOrder[0], item);
    }

    [Fact]
    public void Prepare_BudgetedGeometryBuildsSpreadOverFrames()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateItem();
        RenderItem second = fixture.CreateItem(vertexCount: 4);
        fixture.Scene.GeometryBuildBudgetMs = 0.0001f;

        fixture.Scene.Prepare(0, [first, second], true);

        Assert.Equal(1, fixture.Scene.BottomLevelBuildCount);
        Assert.Equal(1, fixture.Scene.PendingGeometryBuilds);

        fixture.Scene.Prepare(0, [first, second], true);

        Assert.Equal(2, fixture.Scene.BottomLevelBuildCount);
        Assert.Equal(0, fixture.Scene.PendingGeometryBuilds);
        Assert.True(fixture.Scene.LastGeometryBuildMilliseconds >= 0.0);
        Assert.NotNull(fixture.Scene.GetFrame(0).Vertices);
    }

    [Fact]
    public void Prepare_SkipsRetiredProxyWhileBuildingItsReplacement()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateItem();
        (RenderItem item, Mesh source, Mesh proxy) = fixture.CreateProxyItem();
        fixture.Scene.GeometryBuildBudgetMs = 0.0001f;

        fixture.Scene.Prepare(0, [new RayTracingDrawItem(first, first.Mesh), new RayTracingDrawItem(item, proxy)], true);
        Assert.Equal(1, fixture.Scene.PendingGeometryBuilds);

        proxy.Dispose();
        fixture.Scene.Prepare(1, [new RayTracingDrawItem(first, first.Mesh), new RayTracingDrawItem(item, source)], true);

        Assert.Equal(0, fixture.Scene.PendingGeometryBuilds);
        Assert.Equal(2, fixture.Scene.BottomLevelBuildCount);
        Assert.True(fixture.Scene.HasGeometry(source));
        Assert.False(fixture.Scene.HasGeometry(proxy));
        Assert.Equal([first, item], fixture.Scene.GetFrame(1).ItemOrder);
    }

    private static Vector3 VertexAt(SceneFixture fixture, RayTracingScene.FrameResources frame, uint offset)
    {
        RayTracingVertexData[] vertices = MemoryMarshal.Cast<byte, RayTracingVertexData>(fixture.Device.Data(frame.Vertices!)).ToArray();
        return vertices[offset].Position.XYZ;
    }

    [Fact]
    public void Prepare_ReorderedInstancesOfSameMeshDoNotRepackGeometry()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateItem();
        RenderItem second = new() { Mesh = first.Mesh, Material = new Material { Metallic = 0.8f }, Position = Vector3.One };
        fixture.Scene.Prepare(0, [first, second], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        int uploads = fixture.Device.Uploads.Count;

        fixture.Scene.Prepare(0, [second, first], true);

        Assert.Equal(2, fixture.Device.Uploads.Count - uploads);
        Assert.Equal(1, fixture.Device.Writes(frame.Vertices!));
        Assert.Equal(1, fixture.Device.Writes(frame.Indices!));
        Assert.Equal(second.ModelMatrix, fixture.Surface(0).Model);
        Assert.Equal(second.Material.ToData(), fixture.Surface(0).Material);
        Assert.Equal(first.Material.ToData(), fixture.Surface(0, 1).Material);
    }

    [Fact]
    public void Prepare_DeferredMaterialsRefreshAfterUnshadedLayoutAndMaterialChanges()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateItem();
        RenderItem second = fixture.CreateItem(vertexCount: 4);
        fixture.Scene.Prepare(0, [first], false);
        Assert.Null(fixture.Scene.GetFrame(0).Vertices);
        fixture.Scene.Prepare(0, [first], true);
        fixture.Scene.Prepare(0, [second], false);
        second.Material.Roughness = 0.12f;

        fixture.Scene.Prepare(0, [second], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);

        Assert.Equal(second.Material.ToData(), fixture.Surface(0).Material);
        Assert.Equal(second.Mesh.RayTracingVertices![0].Position, VertexAt(fixture, frame, fixture.Surface(0).VertexOffset));
        RayTracingVertexData[] vertices = MemoryMarshal.Cast<byte, RayTracingVertexData>(fixture.Device.Data(frame.Vertices!)).ToArray();
        Assert.Equal(second.Mesh.RayTracingVertices![3].Position, vertices[fixture.Surface(0).VertexOffset + 3].Position.XYZ);
    }

    [Fact]
    public void Prepare_InterpolatedRenderPoseUpdatesBothDynamicBuffers()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();
        GameObject owner = new Engine.Scene.Scene().CreateObject("Animated");
        owner.Transform.Position = new Vector3(10f, 0f, 0f);
        owner.Transform.SetRenderPose(Vector3.Zero, Quaternion.Identity);
        item.BoundTransform = owner.Transform;
        item.RenderInterpolationAlpha = 0.25f;
        fixture.Scene.Prepare(0, [item], true);
        Assert.Equal(2.5f, fixture.Surface(0).Model.M14);
        item.RenderInterpolationAlpha = 0.75f;

        fixture.Scene.Prepare(0, [item], true);

        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        Assert.Equal(7.5f, fixture.Surface(0).Model.M14);
        Assert.Equal(7.5f, MemoryMarshal.Read<RayTracingInstance>(fixture.Device.Data(frame.Instances!)).M14);
        Assert.Equal(1, fixture.Device.Writes(frame.Vertices!));
    }

    [Fact]
    public void Prepare_EmptyAndRestoredSlotDoesNotReuseStaleContent()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        item.Scale = Vector3.Zero;
        fixture.Scene.Prepare(0, [item], true);
        Assert.Equal(0u, fixture.Scene.GetFrame(0).InstanceCount);
        item.Scale = Vector3.One;
        fixture.Scene.Prepare(0, [item], true);
        Assert.Equal(1u, fixture.Scene.GetFrame(0).InstanceCount);
        Assert.Equal(item.ModelMatrix, fixture.Surface(0).Model);
        int uploads = fixture.Device.Uploads.Count;

        fixture.Scene.Prepare(0, [item], true);

        Assert.Equal(uploads, fixture.Device.Uploads.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildTopLevel_PreservesBuildReadinessAndProvidesWriteVisibility(bool mapped)
    {
        using SceneFixture fixture = new(mapped);
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        Assert.False(frame.TopLevel!.IsBuilt);
        using RecordingCommandBuffer command = new();
        fixture.Scene.BuildTopLevel(command, 0);
        Assert.False(frame.TopLevel.IsBuilt);
        fixture.Device.Submit(command);
        Assert.True(frame.TopLevel.IsBuilt);
        Assert.Equal(1, fixture.Scene.TopLevelBuildCount);
        if (mapped)
        {
            Assert.Contains(command.Barriers, barrier => barrier.SourceStages == PipelineStages.Host
                && barrier.SourceAccess == ResourceAccess.HostWrite
                && barrier.DestinationStages == PipelineStages.AccelerationStructureBuild);
            Assert.Contains(command.Barriers, barrier => barrier.SourceAccess.HasFlag(ResourceAccess.HostWrite)
                && barrier.DestinationStages == PipelineStages.RayTracingShader);
            Assert.Equal(2, fixture.Device.MapCalls);
            Assert.Equal(2, fixture.Device.UnmapCalls);
        }
        else
        {
            Assert.DoesNotContain(command.Barriers, barrier => barrier.SourceAccess.HasFlag(ResourceAccess.HostWrite));
            Assert.Contains(command.Barriers, barrier => barrier.SourceAccess == ResourceAccess.TransferWrite
                && barrier.DestinationStages == PipelineStages.RayTracingShader);
        }
        IAccelerationStructure topLevel = frame.TopLevel;
        int uploads = fixture.Device.Uploads.Count;
        fixture.Scene.Prepare(0, [item], true);
        using RecordingCommandBuffer update = new();
        fixture.Scene.BuildTopLevel(update, 0);
        Assert.Same(topLevel, frame.TopLevel);
        Assert.Equal(uploads, fixture.Device.Uploads.Count);
        Assert.Equal(1, fixture.Scene.TopLevelUpdateCount);
        Assert.True(Assert.Single(update.Builds).Update);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Prepare_InstanceGrowthInitializesNewDynamicBuffersWithoutGeometryRepack(bool mapped)
    {
        using SceneFixture fixture = new(mapped);
        RenderItem first = fixture.CreateItem();
        fixture.Scene.Prepare(0, [first], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        IBuffer instances = frame.Instances!;
        IBuffer surfaces = frame.Surfaces!;
        using (RecordingCommandBuffer initial = new())
        {
            fixture.Scene.BuildTopLevel(initial, 0);
            fixture.Device.Submit(initial);
        }
        RayTracingInstance padding = MemoryMarshal.Read<RayTracingInstance>(fixture.Device.Data(instances).AsSpan(64));
        Assert.NotEqual(0ul, padding.AccelerationStructureReference);
        Assert.Equal(0u, padding.CustomIndexAndMask >> 24);
        RenderItem second = new() { Mesh = first.Mesh, Material = first.Material, Position = Vector3.One };

        fixture.Scene.Prepare(0, [first, second], true);

        Assert.Same(instances, frame.Instances);
        using RecordingCommandBuffer update = new();
        fixture.Scene.BuildTopLevel(update, 0);
        Assert.True(Assert.Single(update.Builds).Update);
        Assert.NotSame(surfaces, frame.Surfaces);
        Assert.Equal(2u, frame.InstanceCount);
        Assert.Equal(2, fixture.Device.Writes(frame.Instances!));
        Assert.Equal(1, fixture.Device.Writes(frame.Surfaces!));
        Assert.Equal(1, fixture.Device.Writes(frame.Vertices!));
        Assert.Equal(1, fixture.Device.Writes(frame.Indices!));
        Assert.Equal(second.ModelMatrix, fixture.Surface(0, 1).Model);
        int uploads = fixture.Device.Uploads.Count;
        int maps = fixture.Device.MapCalls;
        fixture.Scene.Prepare(0, [first, second], true);
        Assert.Equal(uploads, fixture.Device.Uploads.Count);
        Assert.Equal(maps, fixture.Device.MapCalls);
    }

    [Fact]
    public void Prepare_MaskChangeWritesOnlyInstances()
    {
        using SceneFixture fixture = new();
        RenderItem item = fixture.CreateItem();
        fixture.Scene.Prepare(0, [item], true);
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);
        int uploads = fixture.Device.Uploads.Count;
        item.RenderingMode = MeshRenderingMode.RenderOnly;

        fixture.Scene.Prepare(0, [item], true);

        Assert.Same(frame.Instances, Assert.Single(fixture.Device.Uploads.Skip(uploads)).Buffer);
        RayTracingInstance instance = MemoryMarshal.Read<RayTracingInstance>(fixture.Device.Data(frame.Instances!));
        Assert.Equal(item.RenderingMode.RayTracingMask(), (byte)(instance.CustomIndexAndMask >> 24));
    }

    [Fact]
    public void SurfaceData_PreservesPaddedLayout()
    {
        Assert.Equal(256, Marshal.SizeOf<RayTracingSurfaceData>());
        Assert.Equal(144, Marshal.OffsetOf<RayTracingSurfaceData>(nameof(RayTracingSurfaceData.Material)).ToInt32());
        Assert.Equal(240, Marshal.OffsetOf<RayTracingSurfaceData>(nameof(RayTracingSurfaceData.Padding1)).ToInt32());
    }

    [Fact]
    public void Prepare_SlotLayoutRefreshesEvenWhenGlobalGeometryRevisionIsUnchanged()
    {
        using SceneFixture fixture = new();
        RenderItem first = fixture.CreateItem();
        RenderItem second = fixture.CreateItem(vertexCount: 4);
        fixture.Scene.Prepare(0, [first], true);
        fixture.Scene.Prepare(1, [second], true);
        long revision = fixture.Scene.GeometryRevision;

        Assert.False(fixture.Scene.Prepare(0, [second], true));
        RayTracingScene.FrameResources frame = fixture.Scene.GetFrame(0);

        Assert.Equal(revision, fixture.Scene.GeometryRevision);
        Assert.Equal(second.Mesh.RayTracingVertices![0].Position, VertexAt(fixture, frame, fixture.Surface(0).VertexOffset));
        RayTracingVertexData[] vertices = MemoryMarshal.Cast<byte, RayTracingVertexData>(fixture.Device.Data(frame.Vertices!)).ToArray();
        Assert.Equal(second.Mesh.RayTracingVertices![3].Position, vertices[fixture.Surface(0).VertexOffset + 3].Position.XYZ);
    }
}
