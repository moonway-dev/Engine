using Engine.Animation;
using Engine.Mathematics;
using Engine.Rendering;

namespace Engine.Assets;

public static class MeshTessellator
{
    public const float DicingRatePerSubdivision = 2f;
    public const int MaximumSubdivisions = 4;

    public static int SubdivisionsFor(float dicingRate)
    {
        if (!float.IsFinite(dicingRate) || dicingRate <= 1f)
            return 1;
        return Math.Clamp((int)MathF.Ceiling(dicingRate / DicingRatePerSubdivision), 1, MaximumSubdivisions);
    }

    public static (Vertex[] Vertices, uint[] Indices, SkinWeights? Skin) Subdivide(
        Vertex[] vertices,
        uint[] indices,
        SkinWeights? skin,
        int subdivisions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(indices);
        if (subdivisions <= 1 || indices.Length == 0)
            return (vertices, indices, skin);
        long projected = (long)(indices.Length / 3) * subdivisions * subdivisions;
        if (projected <= 0 || projected > MeshClusterOptions.MaximumDicedTriangles)
            return (vertices, indices, skin);
        bool skinned = skin is not null;
        List<Vertex> output = new(indices.Length);
        List<uint> outputIndices = new((int)projected * 3);
        List<ushort>? joints = skinned ? [] : null;
        List<float>? weights = skinned ? [] : null;
        ushort[] mergedJoints = new ushort[SkinWeights.InfluencesPerVertex];
        float[] mergedWeights = new float[SkinWeights.InfluencesPerVertex];
        for (int triangle = 0; triangle < indices.Length / 3; triangle++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint a = indices[triangle * 3];
            uint b = indices[triangle * 3 + 1];
            uint c = indices[triangle * 3 + 2];
            int first = output.Count;
            for (int row = 0; row <= subdivisions; row++)
            {
                for (int column = 0; column <= subdivisions - row; column++)
                {
                    float wa = (float)(subdivisions - row - column) / subdivisions;
                    float wb = (float)row / subdivisions;
                    float wc = (float)column / subdivisions;
                    output.Add(Interpolate(vertices[a], vertices[b], vertices[c], wa, wb, wc));
                    if (skinned)
                    {
                        MergeSkin(skin!, a, b, c, wa, wb, wc, mergedJoints, mergedWeights);
                        for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
                        {
                            joints!.Add(mergedJoints[influence]);
                            weights!.Add(mergedWeights[influence]);
                        }
                    }
                }
            }
            for (int row = 0; row < subdivisions; row++)
            {
                for (int column = 0; column < subdivisions - row; column++)
                {
                    uint top = (uint)(first + Offset(row, column, subdivisions));
                    uint right = (uint)(first + Offset(row + 1, column, subdivisions));
                    uint bottom = (uint)(first + Offset(row, column + 1, subdivisions));
                    outputIndices.Add(top);
                    outputIndices.Add(right);
                    outputIndices.Add(bottom);
                    if (row + column + 1 >= subdivisions)
                        continue;
                    uint corner = (uint)(first + Offset(row + 1, column + 1, subdivisions));
                    outputIndices.Add(right);
                    outputIndices.Add(corner);
                    outputIndices.Add(bottom);
                }
            }
        }
        return ([.. output], [.. outputIndices],
            skinned ? new SkinWeights([.. joints!], weights!.ToArray()) : null);
    }

    private static int Offset(int row, int column, int subdivisions)
    {
        int stride = 0;
        for (int index = 0; index < row; index++)
            stride += subdivisions - index + 1;
        return stride + column;
    }

    private static Vertex Interpolate(in Vertex a, in Vertex b, in Vertex c, float wa, float wb, float wc) => new()
    {
        Position = a.Position * wa + b.Position * wb + c.Position * wc,
        Normal = (a.Normal * wa + b.Normal * wb + c.Normal * wc).Normalized,
        UV = a.UV * wa + b.UV * wb + c.UV * wc,
        Tangent = new Vector4(
            (a.Tangent.XYZ * wa + b.Tangent.XYZ * wb + c.Tangent.XYZ * wc).Normalized,
            a.Tangent.W * wa + b.Tangent.W * wb + c.Tangent.W * wc),
    };

    private static void MergeSkin(
        SkinWeights skin,
        uint a,
        uint b,
        uint c,
        float wa,
        float wb,
        float wc,
        ushort[] joints,
        float[] weights)
    {
        int used = 0;
        float total = 0f;
        Accumulate(a, wa);
        Accumulate(b, wb);
        Accumulate(c, wc);
        for (int index = 0; index < SkinWeights.InfluencesPerVertex; index++)
        {
            bool valid = index < used && total > 0f;
            joints[index] = valid ? joints[index] : (ushort)0;
            weights[index] = valid ? weights[index] / total : 0f;
        }
        return;

        void Accumulate(uint vertex, float barycentric)
        {
            if (barycentric <= 0f)
                return;
            int offset = (int)vertex * SkinWeights.InfluencesPerVertex;
            for (int influence = 0; influence < SkinWeights.InfluencesPerVertex; influence++)
            {
                float weight = skin.Weights[offset + influence] * barycentric;
                if (weight <= 0f)
                    continue;
                ushort joint = skin.JointIndices[offset + influence];
                int slot = -1;
                for (int index = 0; index < used; index++)
                {
                    if (joints[index] == joint)
                    {
                        slot = index;
                        break;
                    }
                }
                if (slot < 0)
                {
                    if (used < SkinWeights.InfluencesPerVertex)
                    {
                        slot = used++;
                        joints[slot] = joint;
                        weights[slot] = 0f;
                    }
                    else
                    {
                        int weakest = 0;
                        for (int index = 1; index < SkinWeights.InfluencesPerVertex; index++)
                        {
                            if (weights[index] < weights[weakest])
                                weakest = index;
                        }
                        if (weights[weakest] >= weight)
                            continue;
                        slot = weakest;
                        joints[slot] = joint;
                        weights[slot] = 0f;
                    }
                }
                weights[slot] += weight;
                total += weight;
            }
        }
    }
}
