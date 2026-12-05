using Engine.Mathematics;

namespace Engine.Animation;

public readonly record struct JointRestPose(Vector3 Translation, Quaternion Rotation, Vector3 Scale)
{
    public static JointRestPose Identity => new(Vector3.Zero, Quaternion.Identity, Vector3.One);

    public Matrix4x4 ToMatrix() => Matrix4x4.CreateTRS(Translation, Rotation, Scale);

    public static JointRestPose FromMatrix(in Matrix4x4 matrix)
    {
        matrix.Decompose(out Vector3 scale, out Quaternion rotation, out Vector3 translation);
        return new JointRestPose(translation, rotation, scale);
    }
}

public sealed class Skeleton
{
    private readonly string[] _jointNames;
    private readonly int[] _parentIndices;
    private readonly JointRestPose[] _restPose;
    private readonly Matrix4x4[] _inverseBindMatrices;

    public Skeleton(
        string name,
        string[] jointNames,
        int[] parentIndices,
        JointRestPose[] restPose,
        Matrix4x4[]? inverseBindMatrices = null)
    {
        ArgumentNullException.ThrowIfNull(jointNames);
        ArgumentNullException.ThrowIfNull(parentIndices);
        ArgumentNullException.ThrowIfNull(restPose);
        if (jointNames.Length != parentIndices.Length || jointNames.Length != restPose.Length)
            throw new ArgumentException("Skeleton joint arrays must have the same length.");
        if (inverseBindMatrices is not null && inverseBindMatrices.Length != jointNames.Length)
            throw new ArgumentException("Inverse bind matrix count must match the joint count.", nameof(inverseBindMatrices));
        for (int index = 0; index < jointNames.Length; index++)
        {
            int parent = parentIndices[index];
            if (parent < -1 || parent >= index)
                throw new ArgumentException($"Joint {index} must reference an earlier parent joint.", nameof(parentIndices));
            JointRestPose pose = restPose[index];
            if (!IsFinite(pose.Translation) || !IsFinite(pose.Rotation) || !IsFinite(pose.Scale))
                throw new ArgumentException($"Joint {index} rest pose is not finite.", nameof(restPose));
        }
        Name = name ?? string.Empty;
        _jointNames = (string[])jointNames.Clone();
        _parentIndices = (int[])parentIndices.Clone();
        _restPose = (JointRestPose[])restPose.Clone();
        _inverseBindMatrices = inverseBindMatrices is not null
            ? (Matrix4x4[])inverseBindMatrices.Clone()
            : BuildInverseBindMatrices(jointNames.Length, parentIndices, restPose);
    }

    public string Name { get; }

    public int JointCount => _jointNames.Length;

    public ReadOnlySpan<string> JointNames => _jointNames;

    public ReadOnlySpan<int> ParentIndices => _parentIndices;

    public ReadOnlySpan<JointRestPose> RestPose => _restPose;

    public ReadOnlySpan<Matrix4x4> InverseBindMatrices => _inverseBindMatrices;

    public static Skeleton Empty { get; } = new(string.Empty, [], [], []);

    public int IndexOf(string jointName)
    {
        if (string.IsNullOrEmpty(jointName))
            return -1;
        for (int index = 0; index < _jointNames.Length; index++)
        {
            if (string.Equals(_jointNames[index], jointName, StringComparison.Ordinal))
                return index;
        }
        return -1;
    }

    public int[] BuildParentChain(int jointIndex)
    {
        if (jointIndex < 0 || jointIndex >= JointCount)
            throw new ArgumentOutOfRangeException(nameof(jointIndex));
        List<int> chain = [];
        for (int current = jointIndex; current >= 0; current = _parentIndices[current])
            chain.Add(current);
        chain.Reverse();
        return [.. chain];
    }

    public static Matrix4x4[] BuildInverseBindMatrices(int jointCount, int[] parentIndices, JointRestPose[] restPose)
    {
        Matrix4x4[] models = new Matrix4x4[jointCount];
        for (int index = 0; index < jointCount; index++)
        {
            Matrix4x4 local = restPose[index].ToMatrix();
            int parent = parentIndices[index];
            models[index] = parent >= 0 ? models[parent] * local : local;
        }
        Matrix4x4[] inverse = new Matrix4x4[jointCount];
        for (int index = 0; index < jointCount; index++)
            inverse[index] = models[index].Invert();
        return inverse;
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
}
