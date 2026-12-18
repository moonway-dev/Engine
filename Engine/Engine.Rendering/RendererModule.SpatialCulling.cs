using Engine.Mathematics;

namespace Engine.Rendering;

public sealed partial class RendererModule
{
    private readonly record struct SpatialItem(RenderItem Item, ShadowCasterBounds Bounds, int Order);
    private readonly record struct SpatialNode(ShadowCasterBounds Bounds, int Start, int Count, int Left, int Right);

    private sealed class SpatialAxis(int axis) : IComparer<SpatialItem>
    {
        public int Compare(SpatialItem left, SpatialItem right) => Coordinate(left.Bounds).CompareTo(Coordinate(right.Bounds));

        private float Coordinate(ShadowCasterBounds bounds) => axis switch
        {
            0 => bounds.Minimum.X + bounds.Maximum.X,
            1 => bounds.Minimum.Y + bounds.Maximum.Y,
            _ => bounds.Minimum.Z + bounds.Maximum.Z,
        };
    }

    private static readonly SpatialAxis[] SpatialAxes = [new(0), new(1), new(2)];
    private readonly List<SpatialItem> _spatialItems = [];
    private readonly List<SpatialNode> _spatialNodes = [];
    private readonly List<SpatialItem> _spatialVisible = [];
    private readonly List<RayTracingDrawItem> _spatialRtItems = [];

    private void PrepareSpatialItems()
    {
        _spatialItems.Clear();
        _spatialNodes.Clear();
        _spatialRtItems.Clear();
        foreach (RenderItem item in AllSceneItems())
        {
            if (item.RenderingMode == MeshRenderingMode.Off)
                continue;
            if (_lastRtMasterEnabled && !IsTransparentMaterial(item.Material))
            {
                _spatialRtItems.Add(new RayTracingDrawItem(item, ProxyMeshOf(item)));
                RequestRayTextureResidency(item);
            }
            if (!item.RenderingMode.RendersCamera())
                continue;
            Vector3 padding = Vector3.One * VirtualGeometryBoundsExpansion(VirtualizedGeometry, item.Material);
            ShadowCasterBounds bounds = CascadedShadows.TransformBounds(item.Mesh.BoundsMin - padding,
                item.Mesh.BoundsMax + padding, item.ModelMatrix);
            _spatialItems.Add(new SpatialItem(item, bounds, _spatialItems.Count));
        }
        if (_spatialItems.Count > 0)
            BuildSpatialNode(0, _spatialItems.Count);
    }

    private int BuildSpatialNode(int start, int count)
    {
        ShadowCasterBounds bounds = _spatialItems[start].Bounds;
        for (int i = start + 1; i < start + count; i++)
        {
            ShadowCasterBounds item = _spatialItems[i].Bounds;
            bounds = new ShadowCasterBounds(Vector3.Min(bounds.Minimum, item.Minimum), Vector3.Max(bounds.Maximum, item.Maximum));
        }
        int index = _spatialNodes.Count;
        _spatialNodes.Add(default);
        int left = -1, right = -1;
        if (count > 8)
        {
            Vector3 span = bounds.Maximum - bounds.Minimum;
            int axis = span.X >= span.Y && span.X >= span.Z ? 0 : span.Y >= span.Z ? 1 : 2;
            _spatialItems.Sort(start, count, SpatialAxes[axis]);
            int middle = count / 2;
            left = BuildSpatialNode(start, middle);
            right = BuildSpatialNode(start + middle, count - middle);
        }
        _spatialNodes[index] = new SpatialNode(bounds, start, count, left, right);
        return index;
    }

    private void CollectSpatialItems(int index, in Matrix4x4 viewProjection)
    {
        SpatialNode node = _spatialNodes[index];
        if (!FrustumCulling.IsVisible(node.Bounds.Minimum, node.Bounds.Maximum, viewProjection))
        {
            CulledObjects += node.Count;
            return;
        }
        if (node.Left >= 0)
        {
            CollectSpatialItems(node.Left, viewProjection);
            CollectSpatialItems(node.Right, viewProjection);
            return;
        }
        for (int i = node.Start; i < node.Start + node.Count; i++)
            _spatialVisible.Add(_spatialItems[i]);
    }
}
