using Engine.Mathematics;

namespace Engine.Animation;

public sealed class AvatarMask
{
    private readonly bool[] _active;
    private float[]? _weights;

    public AvatarMask(int jointCount, bool activeByDefault = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(jointCount);
        _active = new bool[jointCount];
        if (activeByDefault)
            Array.Fill(_active, true);
    }

    public int JointCount => _active.Length;

    public bool this[int jointIndex]
    {
        get
        {
            ValidateJoint(jointIndex);
            return _active[jointIndex];
        }
        set
        {
            ValidateJoint(jointIndex);
            if (_active[jointIndex] == value)
                return;
            _active[jointIndex] = value;
            _weights = null;
        }
    }

    public static AvatarMask All(Skeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        return new AvatarMask(skeleton.JointCount);
    }

    public static AvatarMask None(Skeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        return new AvatarMask(skeleton.JointCount, activeByDefault: false);
    }

    public void SetAll(bool active)
    {
        Array.Fill(_active, active);
        _weights = null;
    }

    public void SetBranch(Skeleton skeleton, int jointIndex, bool active)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        if (_active.Length != skeleton.JointCount)
            throw new ArgumentException("Mask and skeleton joint counts differ.", nameof(skeleton));
        ValidateJoint(jointIndex);
        _active[jointIndex] = active;
        ReadOnlySpan<int> parents = skeleton.ParentIndices;
        for (int index = jointIndex + 1; index < _active.Length; index++)
        {
            if (parents[index] == jointIndex)
                SetBranch(skeleton, index, active);
        }
        _weights = null;
    }

    public AvatarMask Clone()
    {
        AvatarMask clone = new(_active.Length, activeByDefault: false);
        Array.Copy(_active, clone._active, _active.Length);
        return clone;
    }

    public float[] GetJointWeights() => _weights ??= BuildWeights();

    private float[] BuildWeights()
    {
        float[] weights = new float[_active.Length];
        for (int index = 0; index < weights.Length; index++)
            weights[index] = _active[index] ? 1f : 0f;
        return weights;
    }

    private void ValidateJoint(int jointIndex)
    {
        if (jointIndex < 0 || jointIndex >= _active.Length)
            throw new ArgumentOutOfRangeException(nameof(jointIndex));
    }
}

public sealed class PoseLayer
{
    public PoseLayer(AnimationPose pose)
    {
        Pose = pose ?? throw new ArgumentNullException(nameof(pose));
    }

    public AnimationPose Pose { get; }

    public float Weight { get; set; } = 1f;

    public float[]? JointWeights { get; set; }

    public bool Additive { get; set; }
}

public sealed class PoseBlender
{
    public const float DefaultWeightThreshold = 0.1f;

    private readonly Vector3[] _translationSum;
    private readonly Quaternion[] _rotationSum;
    private readonly Vector3[] _scaleSum;
    private readonly float[] _weightSum;
    private readonly Vector3[] _additiveTranslation;
    private readonly Quaternion[] _additiveRotation;
    private readonly Vector3[] _additiveScale;
    private readonly float[] _additiveWeight;

    public PoseBlender(int jointCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(jointCount);
        _translationSum = new Vector3[jointCount];
        _rotationSum = new Quaternion[jointCount];
        _scaleSum = new Vector3[jointCount];
        _weightSum = new float[jointCount];
        _additiveTranslation = new Vector3[jointCount];
        _additiveRotation = new Quaternion[jointCount];
        _additiveScale = new Vector3[jointCount];
        _additiveWeight = new float[jointCount];
    }

    public float WeightThreshold { get; set; } = DefaultWeightThreshold;

    public void Blend(AnimationPose destination, ReadOnlySpan<PoseLayer> layers)
    {
        ArgumentNullException.ThrowIfNull(destination);
        int jointCount = destination.JointCount;
        if (jointCount > _weightSum.Length)
            throw new ArgumentException("Blend destination has more joints than the blender.", nameof(destination));
        Reset(jointCount);

        bool hasNormal = false;
        foreach (PoseLayer layer in layers)
        {
            if (!float.IsFinite(layer.Weight) || layer.Weight <= 0f)
                continue;
            if (layer.Pose.JointCount < jointCount)
                throw new ArgumentException("Layer pose has fewer joints than the destination.", nameof(layers));
            if (layer.Additive)
                AccumulateAdditive(layer, jointCount);
            else
            {
                AccumulateNormal(layer, jointCount);
                hasNormal = true;
            }
        }

        ReadOnlySpan<JointRestPose> rest = destination.Skeleton.RestPose;
        for (int joint = 0; joint < jointCount; joint++)
        {
            float weight = _weightSum[joint];
            Vector3 translation;
            Quaternion rotation;
            Vector3 scale;
            if (hasNormal && weight >= WeightThreshold)
            {
                translation = _translationSum[joint] / weight;
                scale = _scaleSum[joint] / weight;
                rotation = NormalizeOrIdentity(_rotationSum[joint]);
            }
            else
            {
                translation = rest[joint].Translation;
                rotation = rest[joint].Rotation;
                scale = rest[joint].Scale;
            }
            if (_additiveWeight[joint] > 0f)
            {
                rotation = rotation * NormalizeOrIdentity(_additiveRotation[joint]);
                translation += _additiveTranslation[joint];
                scale += _additiveScale[joint];
            }
            destination.SetLocalTRS(joint, translation, rotation, scale);
        }
    }

    public void ApplyOverride(AnimationPose destination, AnimationPose source, float weight, ReadOnlySpan<float> jointWeights)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        if (!float.IsFinite(weight) || weight <= 0f || source.JointCount < destination.JointCount)
            return;
        for (int joint = 0; joint < destination.JointCount; joint++)
        {
            float alpha = weight * (jointWeights.Length == 0 ? 1f : jointWeights[joint]);
            if (!float.IsFinite(alpha) || alpha <= 0f)
                continue;
            source.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            if (alpha >= 1f)
            {
                destination.SetLocalTRS(joint, translation, rotation, scale);
                continue;
            }
            destination.GetLocalTRS(joint, out Vector3 currentTranslation, out Quaternion currentRotation, out Vector3 currentScale);
            destination.SetLocalTRS(joint,
                Vector3.Lerp(currentTranslation, translation, alpha),
                Quaternion.Slerp(currentRotation, rotation, alpha),
                Vector3.Lerp(currentScale, scale, alpha));
        }
    }

    public void ApplyAdditive(AnimationPose destination, AnimationPose source, float weight, ReadOnlySpan<float> jointWeights)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(source);
        if (!float.IsFinite(weight) || weight <= 0f || source.JointCount < destination.JointCount)
            return;
        for (int joint = 0; joint < destination.JointCount; joint++)
        {
            float alpha = weight * (jointWeights.Length == 0 ? 1f : jointWeights[joint]);
            if (!float.IsFinite(alpha) || alpha <= 0f)
                continue;
            source.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            destination.GetLocalTRS(joint, out Vector3 currentTranslation, out Quaternion currentRotation, out Vector3 currentScale);
            destination.SetLocalTRS(joint,
                currentTranslation + (translation * alpha),
                currentRotation * Quaternion.Slerp(Quaternion.Identity, rotation, Math.Clamp(alpha, 0f, 1f)),
                currentScale + (scale * alpha));
        }
    }

    private void Reset(int jointCount)
    {
        Array.Clear(_weightSum, 0, jointCount);
        Array.Clear(_additiveWeight, 0, jointCount);
        Array.Clear(_additiveTranslation, 0, jointCount);
        Array.Clear(_additiveScale, 0, jointCount);
        for (int index = 0; index < jointCount; index++)
        {
            _translationSum[index] = Vector3.Zero;
            _scaleSum[index] = Vector3.Zero;
            _rotationSum[index] = default;
            _additiveRotation[index] = default;
        }
    }

    private void AccumulateNormal(PoseLayer layer, int jointCount)
    {
        AnimationPose pose = layer.Pose;
        for (int joint = 0; joint < jointCount; joint++)
        {
            float weight = layer.Weight * (layer.JointWeights is { } mask ? mask[joint] : 1f);
            if (weight <= 0f)
                continue;
            _weightSum[joint] += weight;
            _translationSum[joint] += pose.Translations[joint] * weight;
            _scaleSum[joint] += pose.Scales[joint] * weight;
            Quaternion rotation = pose.Rotations[joint];
            Quaternion sum = _rotationSum[joint];
            float dot = (rotation.X * sum.X) + (rotation.Y * sum.Y) + (rotation.Z * sum.Z) + (rotation.W * sum.W);
            float sign = dot < 0f ? -1f : 1f;
            _rotationSum[joint] = new Quaternion(
                sum.X + (rotation.X * weight * sign),
                sum.Y + (rotation.Y * weight * sign),
                sum.Z + (rotation.Z * weight * sign),
                sum.W + (rotation.W * weight * sign));
        }
    }

    private void AccumulateAdditive(PoseLayer layer, int jointCount)
    {
        AnimationPose pose = layer.Pose;
        for (int joint = 0; joint < jointCount; joint++)
        {
            float weight = layer.Weight * (layer.JointWeights is { } mask ? mask[joint] : 1f);
            if (weight <= 0f)
                continue;
            Quaternion scaled = Quaternion.Slerp(Quaternion.Identity, pose.Rotations[joint], Math.Clamp(weight, 0f, 1f));
            Quaternion current = _additiveRotation[joint];
            _additiveRotation[joint] = current.LengthSquared <= 1e-12f ? scaled : current * scaled;
            _additiveTranslation[joint] += pose.Translations[joint] * weight;
            _additiveScale[joint] += pose.Scales[joint] * weight;
            _additiveWeight[joint] += weight;
        }
    }

    private static Quaternion NormalizeOrIdentity(Quaternion value)
    {
        float length = MathF.Sqrt(value.LengthSquared);
        if (length <= 1e-8f)
            return Quaternion.Identity;
        return new Quaternion(value.X / length, value.Y / length, value.Z / length, value.W / length);
    }
}
