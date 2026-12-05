using Engine.Mathematics;

namespace Engine.Animation;

public sealed class AnimationPose
{
    public AnimationPose(Skeleton skeleton)
    {
        Skeleton = skeleton ?? throw new ArgumentNullException(nameof(skeleton));
        int count = skeleton.JointCount;
        Translations = new Vector3[count];
        Rotations = new Quaternion[count];
        Scales = new Vector3[count];
        ModelMatrices = new Matrix4x4[count];
        SkinningMatrices = new Matrix4x4[count];
        SetToRestPose();
    }

    public Skeleton Skeleton { get; }

    public int JointCount => Translations.Length;

    public Vector3[] Translations { get; }

    public Quaternion[] Rotations { get; }

    public Vector3[] Scales { get; }

    public Matrix4x4[] ModelMatrices { get; }

    public Matrix4x4[] SkinningMatrices { get; }

    public void SetToRestPose()
    {
        ReadOnlySpan<JointRestPose> rest = Skeleton.RestPose;
        for (int index = 0; index < rest.Length && index < Translations.Length; index++)
        {
            Translations[index] = rest[index].Translation;
            Rotations[index] = rest[index].Rotation;
            Scales[index] = rest[index].Scale;
        }
    }

    public void CopyLocalFrom(AnimationPose source)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureCompatible(source);
        source.Translations.CopyTo(Translations, 0);
        source.Rotations.CopyTo(Rotations, 0);
        source.Scales.CopyTo(Scales, 0);
    }

    public void CopyFrom(AnimationPose source)
    {
        CopyLocalFrom(source);
        source.ModelMatrices.CopyTo(ModelMatrices, 0);
        source.SkinningMatrices.CopyTo(SkinningMatrices, 0);
    }

    public void SetLocalTRS(int jointIndex, Vector3 translation, Quaternion rotation, Vector3 scale)
    {
        ValidateJoint(jointIndex);
        Translations[jointIndex] = translation;
        Rotations[jointIndex] = rotation;
        Scales[jointIndex] = scale;
    }

    public void GetLocalTRS(int jointIndex, out Vector3 translation, out Quaternion rotation, out Vector3 scale)
    {
        ValidateJoint(jointIndex);
        translation = Translations[jointIndex];
        rotation = Rotations[jointIndex];
        scale = Scales[jointIndex];
    }

    public void LocalToModel()
    {
        ReadOnlySpan<int> parents = Skeleton.ParentIndices;
        for (int index = 0; index < JointCount; index++)
        {
            Matrix4x4 local = Matrix4x4.CreateTRS(Translations[index], Rotations[index], Scales[index]);
            int parent = parents[index];
            ModelMatrices[index] = parent >= 0 ? ModelMatrices[parent] * local : local;
        }
    }

    public void ComputeSkinningMatrices()
    {
        ReadOnlySpan<Matrix4x4> inverseBind = Skeleton.InverseBindMatrices;
        for (int index = 0; index < JointCount; index++)
            SkinningMatrices[index] = ModelMatrices[index] * inverseBind[index];
    }

    public void UpdateModelAndSkinning()
    {
        LocalToModel();
        ComputeSkinningMatrices();
    }

    public Matrix4x4 GetModelMatrix(int jointIndex)
    {
        ValidateJoint(jointIndex);
        return ModelMatrices[jointIndex];
    }

    public void SetModelMatrix(int jointIndex, in Matrix4x4 matrix)
    {
        ValidateJoint(jointIndex);
        ModelMatrices[jointIndex] = matrix;
    }

    public void ModelToLocal(int jointIndex)
    {
        ValidateJoint(jointIndex);
        Matrix4x4 model = ModelMatrices[jointIndex];
        int parent = Skeleton.ParentIndices[jointIndex];
        Matrix4x4 local = parent >= 0 ? ModelMatrices[parent].Invert() * model : model;
        local.Decompose(out Vector3 scale, out Quaternion rotation, out Vector3 translation);
        Translations[jointIndex] = translation;
        Rotations[jointIndex] = rotation;
        Scales[jointIndex] = scale;
    }

    public void EnsureCompatible(AnimationPose other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.JointCount != JointCount)
            throw new ArgumentException("Animation poses must have the same joint count.", nameof(other));
    }

    private void ValidateJoint(int jointIndex)
    {
        if (jointIndex < 0 || jointIndex >= JointCount)
            throw new ArgumentOutOfRangeException(nameof(jointIndex));
    }
}
