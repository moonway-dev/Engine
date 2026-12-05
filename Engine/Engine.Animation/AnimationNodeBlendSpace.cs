using Engine.Mathematics;

namespace Engine.Animation;

public sealed class AnimationBlendPoint
{
    public AnimationNode Node { get; set; } = new AnimationNodeAnimation();

    public float Position { get; set; }

    public Vector2 Position2D { get; set; }
}

public sealed class AnimationNodeBlendSpace1D : AnimationNodeSync
{
    public List<AnimationBlendPoint> Points { get; } = [];

    public float MinSpace { get; set; } = -1f;

    public float MaxSpace { get; set; } = 1f;

    public string BlendPositionParameter { get; set; } = "blend_position";

    public float BlendPosition { get; set; }

    protected override IEnumerable<AnimationNode> Children => Points.Select(point => point.Node);

    public void AddBlendPoint(AnimationNode node, float position)
    {
        Points.Add(new AnimationBlendPoint { Node = node, Position = position });
        Points.Sort((left, right) => left.Position.CompareTo(right.Position));
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        if (Points.Count == 0)
            return;
        float length = GetLength(context);
        if (length <= 1e-5f)
            return;
        float fraction = time / length;
        float position = context.GetParameter(BlendPositionParameter, BlendPosition);
        if (Points.Count == 1)
        {
            ProcessChild(Points[0].Node, context, fraction, weight, output);
            return;
        }
        if (position <= Points[0].Position)
        {
            ProcessChild(Points[0].Node, context, fraction, weight, output);
            return;
        }
        if (position >= Points[^1].Position)
        {
            ProcessChild(Points[^1].Node, context, fraction, weight, output);
            return;
        }
        for (int index = 0; index < Points.Count - 1; index++)
        {
            float left = Points[index].Position;
            float right = Points[index + 1].Position;
            if (position < left || position > right)
                continue;
            float span = right - left;
            float blend = span > 1e-6f ? (position - left) / span : 0f;
            ProcessChild(Points[index].Node, context, fraction, weight * (1f - blend), output);
            ProcessChild(Points[index + 1].Node, context, fraction, weight * blend, output);
            return;
        }
    }
}

public enum AnimationBlendSpace2DBlendMode
{
    Interpolated,
    Discrete,
    Carry,
}

public sealed class AnimationNodeBlendSpace2D : AnimationNodeSync
{
    public List<AnimationBlendPoint> Points { get; } = [];

    public Vector2 MinSpace { get; set; } = new(-1f, -1f);

    public Vector2 MaxSpace { get; set; } = new(1f, 1f);

    public string BlendPositionParameter { get; set; } = "blend_position";

    public Vector2 BlendPosition { get; set; }

    public AnimationBlendSpace2DBlendMode BlendMode { get; set; } = AnimationBlendSpace2DBlendMode.Interpolated;

    protected override IEnumerable<AnimationNode> Children => Points.Select(point => point.Node);

    private float[] _lastWeights = [];

    public void AddBlendPoint(AnimationNode node, Vector2 position)
    {
        Points.Add(new AnimationBlendPoint { Node = node, Position2D = position });
        _lastWeights = [];
    }

    public void RemoveBlendPoint(int index)
    {
        if (index >= 0 && index < Points.Count)
            Points.RemoveAt(index);
        _lastWeights = [];
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        if (Points.Count == 0)
            return;
        float length = GetLength(context);
        if (length <= 1e-5f)
            return;
        float fraction = time / length;
        Vector2 position = context.Parameters.TryGetValue(BlendPositionParameter, out float x)
            ? new Vector2(x, context.GetParameter(BlendPositionParameter + "_y", BlendPosition.Y))
            : BlendPosition;

        if (Points.Count == 1 || BlendMode == AnimationBlendSpace2DBlendMode.Discrete)
        {
            int nearest = NearestPoint(position);
            ProcessChild(Points[nearest].Node, context, fraction, weight, output);
            return;
        }

        if (_lastWeights.Length != Points.Count)
            _lastWeights = new float[Points.Count];
        Span<float> weights = stackalloc float[Points.Count];
        bool inside = ComputeWeights(position, weights);
        if (!inside)
        {
            if (BlendMode == AnimationBlendSpace2DBlendMode.Carry && HasWeights(_lastWeights))
            {
                for (int index = 0; index < Points.Count; index++)
                    weights[index] = _lastWeights[index];
            }
            else
            {
                InverseDistanceWeights(position, weights);
            }
        }

        for (int index = 0; index < Points.Count; index++)
        {
            _lastWeights[index] = weights[index];
            ProcessChild(Points[index].Node, context, fraction, weight * weights[index], output);
        }
    }

    private static bool HasWeights(float[] weights)
    {
        foreach (float weight in weights)
        {
            if (weight > 1e-5f)
                return true;
        }
        return false;
    }

    private void InverseDistanceWeights(Vector2 position, Span<float> weights)
    {
        weights.Clear();
        float total = 0f;
        Span<float> inverse = stackalloc float[Points.Count];
        for (int index = 0; index < Points.Count; index++)
        {
            float distanceSquared = (Points[index].Position2D - position).LengthSquared;
            inverse[index] = 1f / MathF.Max(1e-6f, distanceSquared);
            total += inverse[index];
        }
        if (total <= 0f)
        {
            weights[NearestPoint(position)] = 1f;
            return;
        }
        for (int index = 0; index < Points.Count; index++)
            weights[index] = inverse[index] / total;
    }

    private int NearestPoint(Vector2 position)
    {
        int nearest = 0;
        float best = float.MaxValue;
        for (int index = 0; index < Points.Count; index++)
        {
            float distance = (Points[index].Position2D - position).LengthSquared;
            if (distance >= best)
                continue;
            best = distance;
            nearest = index;
        }
        return nearest;
    }

    private bool ComputeWeights(Vector2 position, Span<float> weights)
    {
        weights.Clear();
        if (Points.Count == 2)
        {
            Vector2 a = Points[0].Position2D;
            Vector2 b = Points[1].Position2D;
            Vector2 ab = b - a;
            float lengthSquared = ab.LengthSquared;
            float t = lengthSquared < 1e-8f ? 0f : Math.Clamp(Vector2.Dot(position - a, ab) / lengthSquared, 0f, 1f);
            weights[0] = 1f - t;
            weights[1] = t;
            return true;
        }

        if (Points.Count == 3)
        {
            if (Barycentric(position, Points[0].Position2D, Points[1].Position2D, Points[2].Position2D, out Vector3 barycentric) && IsInside(barycentric))
            {
                weights[0] = barycentric.X;
                weights[1] = barycentric.Y;
                weights[2] = barycentric.Z;
                return true;
            }
        }

        List<(int A, int B, int C)> triangles = Triangulate();
        foreach ((int a, int b, int c) in triangles)
        {
            if (!Barycentric(position, Points[a].Position2D, Points[b].Position2D, Points[c].Position2D, out Vector3 barycentric))
                continue;
            if (!IsInside(barycentric))
                continue;
            weights[a] = barycentric.X;
            weights[b] = barycentric.Y;
            weights[c] = barycentric.Z;
            return true;
        }

        return false;
    }

    private static bool Barycentric(Vector2 point, Vector2 a, Vector2 b, Vector2 c, out Vector3 barycentric)
    {
        barycentric = default;
        Vector2 v0 = b - a;
        Vector2 v1 = c - a;
        float determinant = v0.X * v1.Y - v1.X * v0.Y;
        if (MathF.Abs(determinant) < 1e-8f)
            return false;
        Vector2 v2 = point - a;
        float u = (v2.X * v1.Y - v1.X * v2.Y) / determinant;
        float v = (v0.X * v2.Y - v2.X * v0.Y) / determinant;
        barycentric = new Vector3(1f - u - v, u, v);
        return true;
    }

    private static bool IsInside(Vector3 barycentric) =>
        barycentric.X >= -1e-4f && barycentric.Y >= -1e-4f && barycentric.Z >= -1e-4f;

    private List<(int A, int B, int C)> Triangulate()
    {
        List<(int A, int B, int C)> triangles = [];
        if (Points.Count < 3)
            return triangles;
        List<int> indices = [.. Enumerable.Range(0, Points.Count)];
        while (indices.Count >= 3)
        {
            bool earFound = false;
            for (int index = 0; index < indices.Count; index++)
            {
                int previous = indices[(index - 1 + indices.Count) % indices.Count];
                int current = indices[index];
                int next = indices[(index + 1) % indices.Count];
                if (!IsConvex(Points[previous].Position2D, Points[current].Position2D, Points[next].Position2D))
                    continue;
                bool contains = false;
                for (int other = 0; other < indices.Count; other++)
                {
                    int candidate = indices[other];
                    if (candidate == previous || candidate == current || candidate == next)
                        continue;
                    if (PointInTriangle(Points[candidate].Position2D, Points[previous].Position2D, Points[current].Position2D, Points[next].Position2D))
                    {
                        contains = true;
                        break;
                    }
                }
                if (contains)
                    continue;
                triangles.Add((previous, current, next));
                indices.RemoveAt(index);
                earFound = true;
                break;
            }
            if (!earFound)
            {
                for (int index = 0; index + 2 < indices.Count; index++)
                    triangles.Add((indices[index], indices[index + 1], indices[index + 2]));
                break;
            }
        }
        return triangles;
    }

    private static bool IsConvex(Vector2 a, Vector2 b, Vector2 c) =>
        (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) > 0f;

    private static bool PointInTriangle(Vector2 point, Vector2 a, Vector2 b, Vector2 c) =>
        Barycentric(point, a, b, c, out Vector3 barycentric) && IsInside(barycentric);
}

public sealed class AnimationNodeBlendTree : AnimationNode
{
    public Dictionary<string, AnimationNode> Nodes { get; } = new(StringComparer.Ordinal);

    public AnimationNode? Output { get; set; }

    public override float GetLength(AnimationNodeContext context) => Output?.GetLength(context) ?? 0f;

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        Output?.Process(context, time, weight, output);
    }
}