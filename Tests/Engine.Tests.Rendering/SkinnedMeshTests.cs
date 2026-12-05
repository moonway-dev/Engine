using System.Runtime.InteropServices;
using Engine.Animation;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.RHI;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class SkinnedMeshTests
{
    private static (IDevice Device, IRHI Rhi) CreateDevice()
    {
        NullRHIFactory factory = new();
        IRHI rhi = factory.Create(new LoggerFactory(new MemoryLogSink()).CreateLogger("Skinned"));
        return (rhi.Device, rhi);
    }

    private static (Vertex[] Vertices, uint[] Indices) Triangle()
    {
        Vertex[] vertices =
        [
            new() { Position = new Vector3(0f, 0f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(1f, 1f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(0f, 1f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0f, 0f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
        ];
        return (vertices, [0u, 1u, 2u]);
    }

    [Fact]
    public void StaticMeshHasNoSkinningSource()
    {
        (IDevice device, IRHI rhi) = CreateDevice();
        using (rhi)
        {
            (Vertex[] vertices, uint[] indices) = Triangle();
            using Mesh mesh = new(device, vertices, indices, "static");
            Assert.False(mesh.IsSkinned);
            Assert.Null(mesh.SkinningSourceBuffer);
        }
    }

    [Fact]
    public void SkinnedMeshAllocatesSourceBuffer()
    {
        (IDevice device, IRHI rhi) = CreateDevice();
        using (rhi)
        {
            (Vertex[] vertices, uint[] indices) = Triangle();
            SkinWeights skin = new(
                [0, 1, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0],
                [0.5f, 0.5f, 0f, 0f, 1f, 0f, 0f, 0f, 0.25f, 0.75f, 0f, 0f]);
            SkinnedVertexSource[] source = Mesh.PackSkinningSource(vertices, skin);
            using Mesh mesh = new(device, vertices, indices, source, "skinned");

            Assert.True(mesh.IsSkinned);
            Assert.NotNull(mesh.SkinningSourceBuffer);
            Assert.Equal(3, mesh.VertexCount);
            Assert.Equal(3u, mesh.IndexCount);
        }
    }

    [Fact]
    public void PackSkinningSourceCarriesPositionsUvBonesAndWeights()
    {
        (Vertex[] vertices, _) = Triangle();
        SkinWeights skin = new(
            [0, 1, 2, 0, 1, 0, 0, 0, 2, 2, 0, 0],
            [0.5f, 0.25f, 0.25f, 0f, 1f, 0f, 0f, 0f, 0.6f, 0.4f, 0f, 0f]);

        SkinnedVertexSource[] source = Mesh.PackSkinningSource(vertices, skin);

        Assert.Equal(3, source.Length);
        Assert.Equal(0f, source[0].PositionUv.X);
        Assert.Equal(0f, source[0].PositionUv.W);
        Assert.Equal(1f, source[0].NormalUv.W);
        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), source[0].Tangent);
        Assert.Equal(new Vector4(0f, 1f, 2f, 0f), source[0].BoneIndices);
        Assert.Equal(0.5f, source[0].BoneWeights.X);
        Assert.Equal(0.25f, source[0].BoneWeights.Y);
        Assert.Equal(0.25f, source[0].BoneWeights.Z);
        Assert.Equal(new Vector4(1f, 0f, 0f, 0f), source[1].BoneIndices);
        Assert.Equal(1f, source[1].BoneWeights.X);
        Assert.Equal(new Vector4(2f, 2f, 0f, 0f), source[2].BoneIndices);
    }

    [Fact]
    public void PackSkinningSourceRemapsExtractedPartVertices()
    {
        (Vertex[] vertices, _) = Triangle();
        SkinWeights skin = new(
            [7, 0, 0, 0, 5, 0, 0, 0, 3, 0, 0, 0],
            [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f]);
        Vertex[] part = [vertices[2], vertices[0]];

        SkinnedVertexSource[] source = Mesh.PackSkinningSource(part, skin, [2, 0]);

        Assert.Equal(2, source.Length);
        Assert.Equal(3f, source[0].BoneIndices.X);
        Assert.Equal(7f, source[1].BoneIndices.X);
        Assert.Equal(vertices[2].Position, new Vector3(source[0].PositionUv.X, source[0].PositionUv.Y, source[0].PositionUv.Z));
    }

    [Fact]
    public void PackSkinningSourceValidatesInputs()
    {
        (Vertex[] vertices, _) = Triangle();
        SkinWeights skin = SkinWeights.BindSingle(2, 0);

        Assert.Throws<ArgumentException>(() => Mesh.PackSkinningSource(vertices, skin));
        Assert.Throws<ArgumentException>(() => Mesh.PackSkinningSource(vertices, SkinWeights.BindSingle(3, 0), [0, 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => Mesh.PackSkinningSource(vertices, SkinWeights.BindSingle(3, 5), [0, 1, 9]));
        Assert.Throws<ArgumentNullException>(() => Mesh.PackSkinningSource(vertices, null!));
    }

    [Fact]
    public void SkinningAbiMatchesTheShaderLayout()
    {
        Assert.Equal(80, SkinnedVertexSource.SizeInBytes);
        Assert.Equal(16, Marshal.SizeOf<SkinningConstants>());
        Assert.Equal(64, Marshal.SizeOf<Matrix4x4>());
        Assert.Equal(0, (int)Marshal.OffsetOf<SkinnedVertexSource>(nameof(SkinnedVertexSource.PositionUv)));
        Assert.Equal(16, (int)Marshal.OffsetOf<SkinnedVertexSource>(nameof(SkinnedVertexSource.NormalUv)));
        Assert.Equal(32, (int)Marshal.OffsetOf<SkinnedVertexSource>(nameof(SkinnedVertexSource.Tangent)));
        Assert.Equal(48, (int)Marshal.OffsetOf<SkinnedVertexSource>(nameof(SkinnedVertexSource.BoneIndices)));
        Assert.Equal(64, (int)Marshal.OffsetOf<SkinnedVertexSource>(nameof(SkinnedVertexSource.BoneWeights)));
    }

    [Fact]
    public void SkinPaletteStartsDirtyAndTracksChanges()
    {
        (IDevice device, IRHI rhi) = CreateDevice();
        using (rhi)
        {
            using SkinPalette palette = new(device, 4);
            Assert.Equal(4, palette.JointCount);
            Assert.True(palette.Dirty);
            Assert.False(palette.HasValues);
            Assert.Equal(4ul * 64ul, palette.ByteSize);

            Matrix4x4[] matrices = new Matrix4x4[4];
            matrices[1] = Matrix4x4.CreateTranslation(new Vector3(0f, 2f, 0f));
            palette.SetMatrices(matrices);
            Assert.True(palette.HasValues);
            Assert.Equal(2f, palette.PeekMatrix(1).M24);
            Assert.Equal(65536, SkinPalette.MaxJoints);
            Assert.Throws<ArgumentOutOfRangeException>(() => new SkinPalette(device, SkinPalette.MaxJoints + 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SkinPalette(device, 0));
        }
    }

    [Fact]
    public void SkinPaletteSupportsMoreThanTwoHundredAndFiftySixJoints()
    {
        (IDevice device, IRHI rhi) = CreateDevice();
        using (rhi)
        {
            using SkinPalette palette = new(device, 300);
            Assert.Equal(300, palette.JointCount);
            Assert.Equal(300ul * 64ul, palette.ByteSize);

            Matrix4x4[] matrices = new Matrix4x4[300];
            matrices[299] = Matrix4x4.CreateTranslation(new Vector3(0f, 299f, 0f));
            palette.SetMatrices(matrices);

            Assert.Equal(299f, palette.PeekMatrix(299).M24);
            Assert.Equal(64, Marshal.SizeOf<Matrix4x4>());
            Assert.Equal(80, SkinnedVertexSource.SizeInBytes);
        }
    }

    [Fact]
    public void SkinnedMeshRendererKeepsPaletteUntilPoseArrives()
    {
        (IDevice device, IRHI rhi) = CreateDevice();
        using (rhi)
        {
            SkinnedMeshRenderer renderer = new();
            Skeleton skeleton = new(
                "rig",
                ["Root", "Bone"],
                [-1, 0],
                [JointRestPose.Identity, new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One)]);
            renderer.Skeleton = skeleton;
            Assert.Equal(2, renderer.JointCount);
            Assert.Equal("", renderer.ModelKey);

            Matrix4x4[] pose = new Matrix4x4[2];
            pose[1] = Matrix4x4.CreateTranslation(new Vector3(0f, 3f, 0f));
            renderer.ApplyPose(pose);
            Assert.True(renderer.HasPose);
            Assert.Null(renderer.Palette);

            SkinPalette? palette = renderer.EnsurePalette(device);

            Assert.NotNull(palette);
            Assert.Equal(3f, palette!.PeekMatrix(1).M24);
            Assert.True(palette.HasValues);
        }
    }
}
