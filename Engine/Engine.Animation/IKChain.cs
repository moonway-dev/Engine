using Engine.Mathematics;

namespace Engine.Animation;

public sealed class IKChain
{
    public IKChain(int[] joints, float[] lengths)
    {
        Joints = joints;
        Lengths = lengths;
    }

    public int[] Joints { get; }

    public float[] Lengths { get; }

    public int JointCount => Joints.Length;

    public static IKChain? Resolve(Skeleton skeleton, string rootName, string endName)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        int end = skeleton.IndexOf(endName);
        int root = skeleton.IndexOf(rootName);
        if (end < 0 || root < 0 || end < root)
            return null;
        List<int> chain = [];
        for (int joint = end; joint >= root; joint = skeleton.ParentIndices[joint])
        {
            chain.Add(joint);
            if (joint == root)
                break;
        }
        chain.Reverse();
        return chain.Count < 2 ? null : new IKChain([.. chain], new float[chain.Count - 1]);
    }

    public static IKChain? FromEnd(Skeleton skeleton, string endName, int bones = 2)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        int end = skeleton.IndexOf(endName);
        if (end < 0)
            return null;
        List<int> chain = [end];
        int current = end;
        for (int step = 0; step < Math.Max(1, bones) && skeleton.ParentIndices[current] >= 0; step++)
        {
            current = skeleton.ParentIndices[current];
            chain.Add(current);
        }
        if (chain.Count < 2)
            return null;
        chain.Reverse();
        return new IKChain([.. chain], new float[chain.Count - 1]);
    }

    public void Measure(AnimationPose pose)
    {
        for (int index = 0; index < Joints.Length - 1; index++)
        {
            Vector3 parent = pose.GetModelMatrix(Joints[index]).DecomposeTranslation();
            Vector3 child = pose.GetModelMatrix(Joints[index + 1]).DecomposeTranslation();
            Lengths[index] = Vector3.Distance(parent, child);
        }
    }

    public void ReadPositions(AnimationPose pose, Span<Vector3> destination)
    {
        for (int index = 0; index < Joints.Length; index++)
            destination[index] = pose.GetModelMatrix(Joints[index]).DecomposeTranslation();
    }

    public int Middle => Joints.Length > 2 ? Joints.Length / 2 : -1;
}
