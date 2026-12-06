using Engine.Mathematics;

namespace Engine.Rendering;

public static class ClusterSelection
{
    public readonly record struct Result(int VisibleClusters, int ClusterLevel, long SourceTriangles, long SelectedTriangles)
    {
        internal uint MaximumIndexCount { get; init; }
    }

    internal readonly record struct View(Matrix4x4 ViewProjection, Vector3 Position, Vector3 Forward,
        float NearPlane, float PixelsPerUnit)
    {
        public View(Camera camera, Size2D extent)
            : this(camera.ViewProjection, camera.Position, camera.Forward, camera.NearPlane,
                ClusterSelection.PixelsPerUnit(camera, extent))
        {
        }
    }

    public static Result Select(
        MeshClusterData data,
        Camera camera,
        Size2D extent,
        in Matrix4x4 modelMatrix,
        float maximumPixelsPerEdge,
        List<uint> destination,
        int forcedLevel = -1,
        float fullDetailDistance = 0f,
        float boundsExpansion = 0f)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return Select(data, new View(camera, extent), modelMatrix, maximumPixelsPerEdge, destination,
            forcedLevel, fullDetailDistance, boundsExpansion);
    }

    internal static Result Select(MeshClusterData data, in View view, in Matrix4x4 modelMatrix,
        float maximumPixelsPerEdge, List<uint> destination, int forcedLevel, float fullDetailDistance,
        float boundsExpansion)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(destination);
        destination.Clear();
        if (data.IsEmpty)
            return default;
        Matrix4x4 worldViewProjection = view.ViewProjection * modelMatrix;
        bool skinned = data.IsSkinned;
        FrustumCulling.BoxPlanes frustum = skinned ? default : new(worldViewProjection);
        float projectionScale = 0f;
        float modelScale = 0f;
        bool fullDetail = false;
        Matrix4x4 model = modelMatrix;
        Vector3 cameraPosition = view.Position;
        Vector3 cameraForward = view.Forward;
        float nearPlane = view.NearPlane;
        float budget = float.IsFinite(maximumPixelsPerEdge) && maximumPixelsPerEdge > 0f
            ? maximumPixelsPerEdge
            : float.MaxValue;
        if (forcedLevel < 0 && data.Groups.Length > 1)
        {
            modelScale = MaxAxisScale(modelMatrix);
            projectionScale = modelScale * view.PixelsPerUnit;
            if (fullDetailDistance > 0f)
            {
                ClusterGroup root = data.Groups[data.RootGroupIndex];
                Vector3 center = Vector3.TransformPoint(root.BoundsCenter, model);
                float reach = (root.BoundsRadius + boundsExpansion) * modelScale + fullDetailDistance;
                fullDetail = Vector3.DistanceSquared(cameraPosition, center) <= reach * reach;
            }
        }
        int deepest = 0;
        long triangles = 0;
        uint maximumIndexCount = 0;
        VisitGroup(data.RootGroupIndex, 0);
        return new Result(destination.Count, deepest, data.SourceTriangleCount, triangles)
        {
            MaximumIndexCount = maximumIndexCount,
        };

        void VisitGroup(int groupIndex, int level)
        {
            ClusterGroup group = data.Groups[groupIndex];
            if (!IsVisible(group.BoundsCenter, group.BoundsRadius))
                return;
            deepest = Math.Max(deepest, level);
            uint end = group.FirstCluster + group.ClusterCount;
            for (uint first = group.FirstCluster; first < end;)
            {
                ClusterData cluster = data.Clusters[first];
                uint next = first + 1;
                if (cluster.HasChildren)
                {
                    while (next < end && data.Clusters[next].ChildGroup == cluster.ChildGroup)
                        next++;
                    bool descend = forcedLevel >= 0 ? level < forcedLevel : fullDetail;
                    if (forcedLevel < 0 && !descend && cluster.Error > 0f)
                    {
                        ClusterGroup child = data.Groups[cluster.ChildGroup];
                        Vector3 offset = Vector3.TransformPoint(child.BoundsCenter, model) - cameraPosition;
                        float radius = (child.BoundsRadius + boundsExpansion) * modelScale;
                        float depth = MathF.Max(Vector3.Dot(offset, cameraForward) - radius, nearPlane);
                        descend = cluster.Error * projectionScale > budget * depth;
                    }
                    if (descend)
                    {
                        VisitGroup(cluster.ChildGroup, level + 1);
                        first = next;
                        continue;
                    }
                }
                for (; first < next; first++)
                {
                    ClusterData selected = data.Clusters[first];
                    if (!IsVisible(selected.BoundsCenter, selected.BoundsRadius))
                        continue;
                    destination.Add(first);
                    triangles += selected.IndexCount / 3;
                    maximumIndexCount = Math.Max(maximumIndexCount, selected.IndexCount);
                }
            }
        }

        bool IsVisible(Vector3 center, float radius)
        {
            if (skinned)
                return true;
            float margin = MathF.Max(radius, 1e-4f) + boundsExpansion;
            return frustum.IsVisible(center, margin);
        }
    }

    private static float MaxAxisScale(in Matrix4x4 modelMatrix)
    {
        Vector3 x = Vector3.TransformDirection(Vector3.UnitX, modelMatrix);
        Vector3 y = Vector3.TransformDirection(Vector3.UnitY, modelMatrix);
        Vector3 z = Vector3.TransformDirection(Vector3.UnitZ, modelMatrix);
        float xy = MathF.Abs(Vector3.Dot(x, y));
        float xz = MathF.Abs(Vector3.Dot(x, z));
        float yz = MathF.Abs(Vector3.Dot(y, z));
        return MathF.Sqrt(MathF.Max(x.LengthSquared + xy + xz,
            MathF.Max(y.LengthSquared + xy + yz, z.LengthSquared + xz + yz)));
    }

    public static float PixelsPerUnit(Camera camera, Size2D extent)
    {
        if (extent.Height <= 0 || !float.IsFinite(camera.FieldOfViewY) || camera.FieldOfViewY <= 0f)
            return 0f;
        float worldHeight = 2f * MathF.Tan(camera.FieldOfViewY * 0.5f);
        return worldHeight <= MathUtil.Epsilon ? 0f : extent.Height / worldHeight;
    }
}
