namespace Engine.Animation;

public sealed class SkinWeights
{
    public const int InfluencesPerVertex = 4;

    private readonly ushort[] _jointIndices;
    private readonly float[] _weights;

    public SkinWeights(ushort[] jointIndices, float[] weights)
    {
        ArgumentNullException.ThrowIfNull(jointIndices);
        ArgumentNullException.ThrowIfNull(weights);
        if (jointIndices.Length != weights.Length || jointIndices.Length % InfluencesPerVertex != 0)
            throw new ArgumentException("Skin weights must store four influences per vertex.");
        for (int index = 0; index < weights.Length; index++)
        {
            if (!float.IsFinite(weights[index]) || weights[index] < 0f)
                throw new ArgumentException("Skin weights must be finite and non-negative.", nameof(weights));
        }
        _jointIndices = (ushort[])jointIndices.Clone();
        _weights = (float[])weights.Clone();
    }

    public int VertexCount => _weights.Length / InfluencesPerVertex;

    public ReadOnlySpan<ushort> JointIndices => _jointIndices;

    public ReadOnlySpan<float> Weights => _weights;

    public static SkinWeights BindSingle(int vertexCount, int jointIndex)
    {
        if (jointIndex is < 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(jointIndex));
        ushort[] indices = new ushort[vertexCount * InfluencesPerVertex];
        float[] weights = new float[vertexCount * InfluencesPerVertex];
        for (int vertex = 0; vertex < vertexCount; vertex++)
        {
            indices[vertex * InfluencesPerVertex] = (ushort)jointIndex;
            weights[vertex * InfluencesPerVertex] = 1f;
        }
        return new SkinWeights(indices, weights);
    }

    public int ReferencedJointCount
    {
        get
        {
            int highest = -1;
            for (int index = 0; index < _jointIndices.Length; index++)
            {
                if (_weights[index] > 0f && _jointIndices[index] > highest)
                    highest = _jointIndices[index];
            }
            return highest + 1;
        }
    }
}
