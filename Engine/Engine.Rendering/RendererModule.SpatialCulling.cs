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
    private long _spatialSceneVersion = -1;
    private int _spatialAlphaBits;
    private long _spatialTerrainRevision;
    private bool _spatialRtEnabled;
    public int SpatialFullRebuilds { get; private set; }
    public int SpatialRefits { get; private set; }

    private void PrepareSpatialItems()
    {
        int alphaBits = BitConverter.SingleToInt32Bits(RenderInterpolationAlpha);
        if (_attachedScene is not null && _spatialSceneVersion == _attachedScene.ChangeVersion
            && _spatialTerrainRevision == TerrainRevision
            && _spatialAlphaBits == alphaBits && _spatialRtEnabled == _lastRtMasterEnabled)
            return;
        List<SpatialItem> current = [];
        HashSet<RenderItem> currentItems = [];
        _spatialRtItems.Clear();
        foreach (RenderItem item in AllSceneItems())
        {
            currentItems.Add(item);
            _persistentGpuScene?.Upsert(item);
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
            current.Add(new SpatialItem(item, bounds, current.Count));
        }
        _persistentGpuScene?.RemoveMissing(currentItems);
        bool structureChanged = current.Count != _spatialItems.Count;
        if (!structureChanged)
        {
            HashSet<RenderItem> existingItems = _spatialItems.Select(item => item.Item).ToHashSet();
            foreach (SpatialItem item in current)
                if (!existingItems.Contains(item.Item))
                {
                    structureChanged = true;
                    break;
                }
        }
        if (structureChanged)
        {
            _spatialItems.Clear();
            _spatialItems.AddRange(current);
            _spatialNodes.Clear();
            if (_spatialItems.Count > 0)
                BuildSpatialNode(0, _spatialItems.Count);
            SpatialFullRebuilds++;
        }
        else if (_spatialItems.Count > 0)
        {
            Dictionary<RenderItem, SpatialItem> updated = current.ToDictionary(item => item.Item);
            for (int index = 0; index < _spatialItems.Count; index++)
                _spatialItems[index] = updated[_spatialItems[index].Item] with { Order = _spatialItems[index].Order };
            RefitSpatialNode(0);
            SpatialRefits++;
        }
        _spatialSceneVersion = _attachedScene?.ChangeVersion ?? _spatialSceneVersion;
        _spatialTerrainRevision = TerrainRevision;
        _spatialAlphaBits = alphaBits;
        _spatialRtEnabled = _lastRtMasterEnabled;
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

    private ShadowCasterBounds RefitSpatialNode(int index)
    {
        SpatialNode node = _spatialNodes[index];
        ShadowCasterBounds bounds;
        if (node.Left >= 0)
        {
            ShadowCasterBounds left = RefitSpatialNode(node.Left);
            ShadowCasterBounds right = RefitSpatialNode(node.Right);
            bounds = new ShadowCasterBounds(Vector3.Min(left.Minimum, right.Minimum), Vector3.Max(left.Maximum, right.Maximum));
        }
        else
        {
            bounds = _spatialItems[node.Start].Bounds;
            for (int i = node.Start + 1; i < node.Start + node.Count; i++)
            {
                ShadowCasterBounds item = _spatialItems[i].Bounds;
                bounds = new ShadowCasterBounds(Vector3.Min(bounds.Minimum, item.Minimum), Vector3.Max(bounds.Maximum, item.Maximum));
            }
        }
        _spatialNodes[index] = node with { Bounds = bounds };
        return bounds;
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
