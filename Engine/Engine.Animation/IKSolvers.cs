using Engine.Mathematics;

namespace Engine.Animation;

public readonly record struct IKSolveResult(bool Reached, float Error)
{
    public static IKSolveResult Identity => new(false, 0f);
}

public static class IKSolvers
{
    public const float DefaultTolerance = 0.001f;

    public static Vector3 Axis(Quaternion rotation, Vector3 localAxis) => localAxis.RotateBy(rotation);

    public static void SetModelRotation(AnimationPose pose, int joint, Quaternion modelRotation)
    {
        ArgumentNullException.ThrowIfNull(pose);
        int parent = pose.Skeleton.ParentIndices[joint];
        Quaternion parentRotation = parent >= 0
            ? pose.GetModelMatrix(parent).DecomposeRotation()
            : Quaternion.Identity;
        pose.GetLocalTRS(joint, out Vector3 translation, out _, out Vector3 scale);
        pose.SetLocalTRS(joint, translation, parentRotation.Inverse * modelRotation, scale);
    }

    public static Quaternion LocalCorrection(Quaternion modelRotation, Quaternion modelCorrection) =>
        modelRotation.Inverse * modelCorrection * modelRotation;

    public static void TranslateJoint(AnimationPose pose, int joint, Vector3 modelDelta)
    {
        ArgumentNullException.ThrowIfNull(pose);
        int parent = pose.Skeleton.ParentIndices[joint];
        Matrix4x4 parentInverse = parent >= 0 ? pose.GetModelMatrix(parent).Invert() : Matrix4x4.Identity;
        Vector3 localDelta = Vector3.TransformDirection(modelDelta, parentInverse);
        pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
        pose.SetLocalTRS(joint, translation + localDelta, rotation, scale);
    }

    public static bool SolveTwoBone(
        Vector3 startPosition,
        Vector3 midPosition,
        Vector3 endPosition,
        Vector3 target,
        Vector3 polePosition,
        float twist,
        float soften,
        float weight,
        out Quaternion startCorrection,
        out Quaternion midCorrection,
        out IKSolveResult result)
    {
        startCorrection = Quaternion.Identity;
        midCorrection = Quaternion.Identity;
        result = IKSolveResult.Identity;
        Vector3 startToMid = midPosition - startPosition;
        Vector3 midToEnd = endPosition - midPosition;
        float firstLength = startToMid.Length;
        float secondLength = midToEnd.Length;
        if (weight <= 0f || firstLength <= 1e-6f || secondLength <= 1e-6f)
            return false;

        Vector3 startToTarget = target - startPosition;
        float targetDistance = startToTarget.Length;
        float chainLength = firstLength + secondLength;
        float reach = chainLength * (1f - Math.Clamp(soften, 0f, 1f));
        bool withinReach = targetDistance <= reach + 1e-5f;
        Vector3 aimTarget = target;
        if (targetDistance > reach)
        {
            if (targetDistance <= 1e-6f)
                return false;
            aimTarget = startPosition + (startToTarget / targetDistance) * reach;
            targetDistance = reach;
        }
        if (targetDistance <= 1e-6f)
            return false;

        Vector3 targetDirection = (aimTarget - startPosition) / targetDistance;
        Vector3 poleDirection = polePosition - startPosition;
        if (poleDirection.LengthSquared <= 1e-8f)
            poleDirection = startToMid;
        Vector3 axis = Vector3.Cross(targetDirection, poleDirection);
        if (axis.LengthSquared <= 1e-10f)
        {
            axis = Vector3.Cross(targetDirection, startToMid);
            if (axis.LengthSquared <= 1e-10f)
                axis = Vector3.Cross(targetDirection, MathF.Abs(targetDirection.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        }
        axis = axis.Normalized;
        float interior = Math.Clamp((firstLength * firstLength + targetDistance * targetDistance - secondLength * secondLength)
            / (2f * firstLength * targetDistance), -1f, 1f);
        Quaternion poleRotation = Quaternion.FromAxisAngle(axis, MathF.Acos(interior));
        Vector3 desiredMidDirection = Axis(poleRotation, targetDirection);
        Vector3 currentMidDirection = startToMid / firstLength;
        startCorrection = Quaternion.FromToRotation(currentMidDirection, desiredMidDirection);
        if (MathF.Abs(twist) > 1e-6f)
            startCorrection = Quaternion.FromAxisAngle(targetDirection, twist) * startCorrection;

        Vector3 twistedMidDirection = Axis(startCorrection, currentMidDirection);
        Vector3 correctedMid = startPosition + twistedMidDirection * firstLength;
        Vector3 correctedMidToEnd = Axis(startCorrection, midToEnd);
        Vector3 desiredEndDirection = aimTarget - correctedMid;
        if (desiredEndDirection.LengthSquared <= 1e-10f)
            desiredEndDirection = twistedMidDirection;
        midCorrection = Quaternion.FromToRotation(correctedMidToEnd.Normalized, desiredEndDirection.Normalized);

        Vector3 rotatedEnd = correctedMid + Axis(midCorrection, correctedMidToEnd);
        float error = Vector3.Distance(rotatedEnd, aimTarget);
        result = new IKSolveResult(withinReach && error <= DefaultTolerance, error);
        if (weight >= 1f)
            return true;
        startCorrection = Quaternion.Slerp(Quaternion.Identity, startCorrection, Math.Clamp(weight, 0f, 1f));
        midCorrection = Quaternion.Slerp(Quaternion.Identity, midCorrection, Math.Clamp(weight, 0f, 1f));
        return true;
    }

    public static bool SolveAim(
        Vector3 jointPosition,
        Quaternion jointModelRotation,
        Vector3 forwardLocal,
        Vector3 upLocal,
        Vector3 target,
        Vector3 polePosition,
        float twist,
        float weight,
        out Quaternion correction,
        out IKSolveResult result)
    {
        correction = Quaternion.Identity;
        result = IKSolveResult.Identity;
        if (weight <= 0f)
            return false;
        Vector3 desired = target - jointPosition;
        if (desired.LengthSquared <= 1e-10f)
            return false;
        desired = desired.Normalized;
        Vector3 currentForward = Axis(jointModelRotation, forwardLocal);
        if (currentForward.LengthSquared <= 1e-10f)
            return false;
        currentForward = currentForward.Normalized;
        correction = Quaternion.FromToRotation(currentForward, desired);
        Vector3 currentUp = Axis(correction * jointModelRotation, upLocal);
        Vector3 poleDirection = polePosition - jointPosition;
        if (poleDirection.LengthSquared > 1e-8f)
        {
            Vector3 targetUp = poleDirection - desired * Vector3.Dot(poleDirection, desired);
            if (targetUp.LengthSquared > 1e-8f)
            {
                Vector3 currentUpProjected = currentUp - desired * Vector3.Dot(currentUp, desired);
                if (currentUpProjected.LengthSquared > 1e-8f)
                {
                    float roll = MathF.Atan2(
                        Vector3.Dot(Vector3.Cross(currentUpProjected.Normalized, targetUp.Normalized), desired),
                        Vector3.Dot(currentUpProjected.Normalized, targetUp.Normalized));
                    correction = Quaternion.FromAxisAngle(desired, roll) * correction;
                }
            }
        }
        if (MathF.Abs(twist) > 1e-6f)
            correction = Quaternion.FromAxisAngle(desired, twist) * correction;
        Vector3 correctedForward = Axis(correction, currentForward);
        float error = Vector3.Distance(correctedForward, desired);
        result = new IKSolveResult(error <= 1e-3f, error);
        if (weight < 1f)
            correction = Quaternion.Slerp(Quaternion.Identity, correction, Math.Clamp(weight, 0f, 1f));
        return true;
    }

    public static bool SolveFabrik(
        Span<Vector3> positions,
        ReadOnlySpan<float> lengths,
        Vector3 target,
        bool useMagnet,
        Vector3 magnetPosition,
        int maxIterations,
        float tolerance)
    {
        if (positions.Length < 2 || lengths.Length != positions.Length - 1)
            throw new ArgumentException("FABRIK needs one length per segment.");
        int last = positions.Length - 1;
        float total = 0f;
        for (int index = 0; index < lengths.Length; index++)
        {
            if (lengths[index] < 0f || !float.IsFinite(lengths[index]))
                throw new ArgumentException("FABRIK segment lengths must be finite and non-negative.", nameof(lengths));
            total += lengths[index];
        }
        Vector3 root = positions[0];
        float distance = Vector3.Distance(root, target);
        if (distance >= total)
        {
            Vector3 direction = distance > 1e-6f ? (target - root) / distance : Vector3.UnitY;
            for (int index = 1; index <= last; index++)
                positions[index] = positions[index - 1] + direction * lengths[index - 1];
            return false;
        }
        int iterations = Math.Max(1, maxIterations);
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            positions[last] = target;
            for (int index = last - 1; index >= 0; index--)
            {
                Vector3 direction = positions[index] - positions[index + 1];
                float length = direction.Length;
                direction = length > 1e-6f ? direction / length : Vector3.UnitY;
                positions[index] = positions[index + 1] + direction * lengths[index];
            }
            positions[0] = root;
            if (useMagnet)
                ConstrainMagnet(positions, lengths, magnetPosition, last);
            for (int index = 1; index <= last; index++)
            {
                Vector3 direction = positions[index] - positions[index - 1];
                float length = direction.Length;
                direction = length > 1e-6f ? direction / length : Vector3.UnitY;
                positions[index] = positions[index - 1] + direction * lengths[index - 1];
            }
            if (Vector3.Distance(positions[last], target) <= tolerance)
                return true;
        }
        return Vector3.Distance(positions[last], target) <= tolerance;
    }

    private static void ConstrainMagnet(Span<Vector3> positions, ReadOnlySpan<float> lengths, Vector3 magnet, int last)
    {
        if (last < 2)
            return;
        int middle = Math.Max(1, last / 2);
        Vector3 root = positions[0];
        Vector3 axis = magnet - root;
        float lengthSquared = axis.LengthSquared;
        if (lengthSquared <= 1e-10f)
            return;
        float reach = 0f;
        for (int index = 0; index < middle; index++)
            reach += lengths[index];
        float distance = Math.Clamp(Vector3.Dot(positions[middle] - root, axis) / MathF.Sqrt(lengthSquared), 0f, reach);
        positions[middle] = root + axis.Normalized * distance;
    }

    public static bool SolveCcd(
        Span<Vector3> positions,
        Vector3 target,
        int maxIterations,
        float tolerance)
    {
        if (positions.Length < 2)
            throw new ArgumentException("CCD needs at least two joints.", nameof(positions));
        int last = positions.Length - 1;
        for (int iteration = 0; iteration < Math.Max(1, maxIterations); iteration++)
        {
            for (int index = last - 1; index >= 0; index--)
            {
                Vector3 pivot = positions[index];
                Vector3 toEnd = positions[last] - pivot;
                Vector3 toTarget = target - pivot;
                if (toEnd.LengthSquared <= 1e-10f || toTarget.LengthSquared <= 1e-10f)
                    continue;
                Quaternion rotation = Quaternion.FromToRotation(toEnd.Normalized, toTarget.Normalized);
                for (int child = index + 1; child <= last; child++)
                    positions[child] = pivot + Axis(rotation, positions[child] - pivot);
            }
            if (Vector3.Distance(positions[last], target) <= tolerance)
                return true;
        }
        return Vector3.Distance(positions[last], target) <= tolerance;
    }

    public static float TotalLength(ReadOnlySpan<Vector3> positions)
    {
        float total = 0f;
        for (int index = 1; index < positions.Length; index++)
            total += Vector3.Distance(positions[index - 1], positions[index]);
        return total;
    }

    public static void WriteChain(AnimationPose pose, ReadOnlySpan<int> joints, ReadOnlySpan<Vector3> positions, float weight = 1f)
    {
        ArgumentNullException.ThrowIfNull(pose);
        if (joints.Length != positions.Length)
            throw new ArgumentException("Chain joints and positions must match.", nameof(positions));
        for (int index = 0; index < joints.Length - 1; index++)
        {
            int joint = joints[index];
            int child = joints[index + 1];
            Vector3 current = pose.GetModelMatrix(child).DecomposeTranslation() - pose.GetModelMatrix(joint).DecomposeTranslation();
            Vector3 desired = positions[index + 1] - positions[index];
            if (current.LengthSquared <= 1e-10f || desired.LengthSquared <= 1e-10f)
                continue;
            Quaternion modelRotation = pose.GetModelMatrix(joint).DecomposeRotation();
            Quaternion rotation = Quaternion.FromToRotation(current.Normalized, desired.Normalized);
            Quaternion correction = LocalCorrection(modelRotation, rotation);
            Quaternion applied = weight >= 1f ? correction : Quaternion.Slerp(Quaternion.Identity, correction, Math.Clamp(weight, 0f, 1f));
            pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion local, out Vector3 scale);
            pose.SetLocalTRS(joint, translation, local * applied, scale);
            pose.LocalToModel();
        }
    }
}

public static class MatrixExtensions
{
    public static Vector3 DecomposeTranslation(this Matrix4x4 matrix)
    {
        matrix.Decompose(out _, out _, out Vector3 translation);
        return translation;
    }

    public static Quaternion DecomposeRotation(this Matrix4x4 matrix)
    {
        matrix.Decompose(out _, out Quaternion rotation, out _);
        return rotation;
    }
}
