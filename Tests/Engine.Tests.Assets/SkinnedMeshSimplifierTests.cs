using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class SkinnedMeshSimplifierTests
{
    private static (Vertex[] Vertices, uint[] Indices, SkinWeights Skin) Torus(int segments = 24, int rings = 12)
    {
        Vertex[] vertices = new Vertex[segments * rings];
        ushort[] joints = new ushort[vertices.Length * SkinWeights.InfluencesPerVertex];
        float[] weights = new float[joints.Length];
        List<uint> indices = [];
        for (int x = 0; x < segments; x++)
        for (int y = 0; y < rings; y++)
        {
            float u = x * MathF.Tau / segments;
            float v = y * MathF.Tau / rings;
            int index = x * rings + y;
            vertices[index] = new Vertex
            {
                Position = new Vector3((2 + MathF.Cos(v)) * MathF.Cos(u), MathF.Sin(v), (2 + MathF.Cos(v)) * MathF.Sin(u)),
                Normal = new Vector3(MathF.Cos(v) * MathF.Cos(u), MathF.Sin(v), MathF.Cos(v) * MathF.Sin(u)),
                Tangent = new Vector4(1f, 0f, 0f, 1f),
            };
            int offset = index * SkinWeights.InfluencesPerVertex;
            joints[offset] = (ushort)(x % 4);
            weights[offset] = 0.7f;
            joints[offset + 1] = (ushort)((x + 1) % 4);
            weights[offset + 1] = 0.3f;
            uint a = (uint)index;
            uint b = (uint)(((x + 1) % segments) * rings + y);
            uint c = (uint)(((x + 1) % segments) * rings + (y + 1) % rings);
            uint d = (uint)(x * rings + (y + 1) % rings);
            indices.AddRange([a, b, c, a, c, d]);
        }
        return (vertices, [.. indices], new SkinWeights(joints, weights));
    }

    [Fact]
    public void Simplify_CarriesNormalizedSkinInRange()
    {
        (Vertex[] vertices, uint[] indices, SkinWeights skin) = Torus();

        SimplifiedMesh result = MeshSimplifier.Simplify(vertices, indices, 0.5f, skin: skin);

        Assert.NotNull(result.Skin);
        SkinWeights simplified = result.Skin!;
        Assert.Equal(result.Vertices.Length, simplified.VertexCount);
        for (int vertex = 0; vertex < simplified.VertexCount; vertex++)
        {
            float total = 0f;
            for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
            {
                int slot = vertex * SkinWeights.InfluencesPerVertex + influence;
                Assert.InRange(simplified.JointIndices[slot], 0, 3);
                Assert.InRange(simplified.Weights[slot], 0f, 1f);
                total += simplified.Weights[slot];
            }
            Assert.Equal(1f, total, 4);
        }
    }

    [Fact]
    public void Simplify_KeepsSkinDistinctJointsOfCollapsedVertices()
    {
        (Vertex[] vertices, uint[] indices, SkinWeights skin) = Torus();

        SimplifiedMesh result = MeshSimplifier.Simplify(vertices, indices, 0.5f, skin: skin);

        Assert.NotNull(result.Skin);
        HashSet<int> joints = [];
        for (int vertex = 0; vertex < result.Skin!.VertexCount; vertex++)
        for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
        {
            int slot = vertex * SkinWeights.InfluencesPerVertex + influence;
            if (result.Skin.Weights[slot] > 0f)
                joints.Add(result.Skin.JointIndices[slot]);
        }
        Assert.True(joints.Count > 1);
    }

    [Fact]
    public void Simplify_WithoutSkinProducesNoSkin()
    {
        (Vertex[] vertices, uint[] indices, _) = Torus();

        SimplifiedMesh result = MeshSimplifier.Simplify(vertices, indices, 0.5f);

        Assert.Null(result.Skin);
    }

    [Fact]
    public void Simplify_RejectsMismatchedSkin()
    {
        (Vertex[] vertices, uint[] indices, _) = Torus();

        Assert.Throws<ArgumentException>(() => MeshSimplifier.Simplify(vertices, indices, 0.5f, skin: SkinWeights.BindSingle(vertices.Length + 1, 0)));
    }

    [Fact]
    public void RepeatedSimplificationKeepsSkinOnEveryStage()
    {
        (Vertex[] vertices, uint[] indices, SkinWeights skin) = Torus(64, 32);

        SimplifiedMesh previous = MeshSimplifier.Simplify(vertices, indices, 0.5f, skin: skin);
        uint previousTriangles = (uint)(indices.Length / 3);
        for (int stage = 0; stage < 3; stage++)
        {
            Assert.NotNull(previous.Skin);
            Assert.Equal(previous.Vertices.Length, previous.Skin!.VertexCount);
            Assert.True(previous.Indices.Length / 3 < previousTriangles);
            previousTriangles = (uint)(previous.Indices.Length / 3);
            previous = MeshSimplifier.Simplify(previous.Vertices, previous.Indices, 0.5f, skin: previous.Skin);
        }
    }

    [Fact]
    public void SimplifyAllowsNearlyEqualUvsAndDenseUvLayouts()
    {
        (Vertex[] vertices, uint[] indices, SkinWeights skin) = Torus();
        for (int index = 0; index < vertices.Length; index++)
            vertices[index].UV = new Vector2(0.5f + index * 1e-6f, 0.25f - index * 1e-6f);

        SimplifiedMesh near = MeshSimplifier.Simplify(vertices, indices, 0.5f, skin: skin);
        Assert.True(near.Indices.Length < indices.Length, "nearly equal UVs must not block collapsing");

        for (int index = 0; index < vertices.Length; index++)
            vertices[index].UV = new Vector2(index * 0.01f, 1f - index * 0.01f);
        SimplifiedMesh dense = MeshSimplifier.Simplify(vertices, indices, 0.5f, skin: skin);
        Assert.True(dense.Indices.Length < indices.Length, "a dense UV atlas must not stall collapsing");
    }

    [Fact]
    public void SimplifyKeepsVerticesAcrossAUvSeam()
    {
        List<Vertex> vertices = [];
        List<uint> indices = [];
        int[] columnX = [0, 1, 2, 2, 3, 4];
        const int rows = 8;
        for (int row = 0; row <= rows; row++)
        {
            for (int column = 0; column < columnX.Length; column++)
            {
                float x = columnX[column] / 4f;
                float v = (float)row / rows;
                bool right = column == 3;
                float u = column <= 2 ? x * 0.5f : 0.5f + x * 0.5f;
                if (right)
                    u += 0.01f;
                vertices.Add(new Vertex
                {
                    Position = new Vector3(x, v, 0f),
                    Normal = Vector3.UnitZ,
                    UV = new Vector2(u, v),
                    Tangent = new Vector4(1f, 0f, 0f, 1f),
                });
            }
        }
        for (int row = 0; row < rows; row++)
        for (int column = 0; column < columnX.Length - 1; column++)
        {
            if (columnX[column] == columnX[column + 1])
                continue;
            uint a = (uint)(row * columnX.Length + column);
            uint b = a + 1;
            uint c = a + (uint)columnX.Length;
            uint d = c + 1;
            indices.AddRange([a, c, b, b, c, d]);
        }

        SimplifiedMesh result = MeshSimplifier.Simplify([.. vertices], [.. indices], 0.5f);
        Assert.True(result.Indices.Length < indices.Count, "the charts themselves must still simplify");
        Dictionary<float, int> seam = [];
        foreach (Vertex vertex in result.Vertices)
        {
            if (MathF.Abs(vertex.Position.X - 0.5f) > 1e-4f)
                continue;
            seam[vertex.Position.Y] = seam.GetValueOrDefault(vertex.Position.Y) + 1;
        }
        Assert.NotEmpty(seam);
        foreach ((float row, int count) in seam)
            Assert.Equal(2, count);
    }


    [Fact]
    public void WeldMergesSplitVerticesAndSkinInfluences()
    {
        Vertex[] vertices =
        [
            new() { Position = Vector3.Zero, Normal = Vector3.UnitZ, UV = new Vector2(0.25f, 0.25f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0.75f, 0.25f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(0f, 1f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0.25f, 0.75f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 1f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0.75f, 0.75f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = Vector3.Zero, Normal = Vector3.UnitZ, UV = new Vector2(0.25f, 0.25f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 1f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0.75f, 0.75f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
            new() { Position = new Vector3(1f, 0f, 0f), Normal = Vector3.UnitZ, UV = new Vector2(0.75f, 0.25f), Tangent = new Vector4(1f, 0f, 0f, 1f) },
        ];
        uint[] indices = [0, 1, 2, 4, 5, 6];
        ushort[] joints = new ushort[vertices.Length * SkinWeights.InfluencesPerVertex];
        float[] weights = new float[joints.Length];
        for (int vertex = 0; vertex < vertices.Length; vertex++)
        {
            int offset = vertex * SkinWeights.InfluencesPerVertex;
            joints[offset] = vertex < 3 ? (ushort)0 : (ushort)1;
            weights[offset] = 1f;
        }
        SkinWeights skin = new(joints, weights);

        SimplifiedMesh welded = MeshSimplifier.Weld(vertices, indices, skin);

        Assert.Equal(4, welded.Vertices.Length);
        Assert.Equal(6, welded.Indices.Length);
        Assert.NotNull(welded.Skin);
        Assert.Equal(4, welded.Skin!.VertexCount);
        for (int vertex = 0; vertex < welded.Skin.VertexCount; vertex++)
        {
            float total = 0f;
            for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
            {
                int slot = vertex * SkinWeights.InfluencesPerVertex + influence;
                total += welded.Skin.Weights[slot];
                Assert.InRange(welded.Skin.JointIndices[slot], 0, 1);
            }
            Assert.Equal(1f, total, 4);
        }
        uint firstShared = welded.Indices[0];
        Assert.Equal(2, welded.Indices.Count(index => index == firstShared));
    }

    [Fact]
    public void WeldedSoupGetsSimplified()
    {
        (Vertex[] vertices, uint[] indices, SkinWeights skin) = Torus();
        Vertex[] split = new Vertex[indices.Length];
        uint[] splitIndices = new uint[indices.Length];
        ushort[] splitJoints = new ushort[indices.Length * SkinWeights.InfluencesPerVertex];
        float[] splitWeights = new float[splitJoints.Length];
        for (int index = 0; index < indices.Length; index++)
        {
            int source = (int)indices[index];
            split[index] = vertices[source];
            splitIndices[index] = (uint)index;
            for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
            {
                splitJoints[index * SkinWeights.InfluencesPerVertex + influence] = skin.JointIndices[source * SkinWeights.InfluencesPerVertex + influence];
                splitWeights[index * SkinWeights.InfluencesPerVertex + influence] = skin.Weights[source * SkinWeights.InfluencesPerVertex + influence];
            }
        }

        SimplifiedMesh welded = MeshSimplifier.Weld(split, splitIndices, new SkinWeights(splitJoints, splitWeights));
        SimplifiedMesh simplified = MeshSimplifier.Simplify(welded.Vertices, welded.Indices, 0.5f, skin: welded.Skin);

        Assert.True(welded.Vertices.Length < split.Length);
        Assert.True(simplified.Indices.Length < welded.Indices.Length);
        Assert.NotNull(simplified.Skin);
        Assert.Equal(simplified.Vertices.Length, simplified.Skin!.VertexCount);
    }
}
