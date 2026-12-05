using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public readonly record struct SceneFootprint(Vector3 Center, Vector2 SizeXZ, Vector3 Albedo);

public static class SceneQuery
{
    public static bool TryGetFootprint(GameObject gameObject, out SceneFootprint footprint, bool includeChildren = true)
    {
        footprint = default;
        if (!gameObject.IsActiveInHierarchy)
            return false;
        bool found = false;
        bool albedoFound = false;
        Vector3 minimum = default;
        Vector3 maximum = default;
        Vector3 albedo = default;
        foreach (MeshRenderer renderer in EnumerateRenderers(gameObject, includeChildren))
        {
            if (!renderer.Enabled)
                continue;
            foreach ((Mesh mesh, Matrix4x4 matrix) in EnumerateMeshes(gameObject, renderer))
            {
                Vector3 localMin = mesh.BoundsMin;
                Vector3 localMax = mesh.BoundsMax;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 local = new(
                        (corner & 1) == 0 ? localMin.X : localMax.X,
                        (corner & 2) == 0 ? localMin.Y : localMax.Y,
                        (corner & 4) == 0 ? localMin.Z : localMax.Z);
                    Vector3 world = Vector3.TransformPoint(local, matrix);
                    if (!found)
                    {
                        minimum = maximum = world;
                        found = true;
                    }
                    else
                    {
                        minimum = Vector3.Min(minimum, world);
                        maximum = Vector3.Max(maximum, world);
                    }
                }
            }
            if (!albedoFound)
            {
                albedo = renderer.AlbedoColor;
                albedoFound = true;
            }
        }
        if (!found)
            return false;
        Vector2 size = new(MathF.Max(maximum.X - minimum.X, 0.01f), MathF.Max(maximum.Z - minimum.Z, 0.01f));
        footprint = new SceneFootprint((minimum + maximum) * 0.5f, size, albedo);
        return true;
    }

    public static bool TryGetOutline(GameObject gameObject, List<Vector2> outline, bool includeChildren = true) =>
        TryGetOutline(gameObject, outline, Vector3.Down, includeChildren);

    public static bool TryGetOutline(GameObject gameObject, List<Vector2> outline, Vector3 viewDirection, bool includeChildren = true)
    {
        outline.Clear();
        if (!gameObject.IsActiveInHierarchy)
            return false;
        List<Vector3> points = [];
        foreach (MeshRenderer renderer in EnumerateRenderers(gameObject, includeChildren))
        {
            if (!renderer.Enabled)
                continue;
            foreach ((Mesh mesh, Matrix4x4 matrix) in EnumerateMeshes(gameObject, renderer))
            {
                ReadOnlySpan<Vector3> hull = mesh.HullPoints;
                if (hull.Length == 0)
                    continue;
                foreach (Vector3 point in hull)
                {
                    Vector3 world = Vector3.TransformPoint(point, matrix);
                    if (float.IsFinite(world.X) && float.IsFinite(world.Y) && float.IsFinite(world.Z))
                        points.Add(world);
                }
            }
        }
        if (points.Count == 0)
            return false;
        Mesh.BuildPlanarHull(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(points), viewDirection, outline);
        return outline.Count > 0;
    }

    public static bool IsInSubtree(GameObject gameObject, GameObject? root)
    {
        if (root is null)
            return false;
        GameObject? current = gameObject;
        while (current is not null)
        {
            if (ReferenceEquals(current, root))
                return true;
            current = current.Parent;
        }
        return false;
    }

    private static IEnumerable<MeshRenderer> EnumerateRenderers(GameObject gameObject, bool includeChildren)
    {
        foreach (Component component in gameObject.Components)
        {
            if (component is MeshRenderer renderer)
                yield return renderer;
        }
        if (!includeChildren)
            yield break;
        foreach (GameObject child in gameObject.Children)
        {
            if (!child.IsActiveInHierarchy)
                continue;
            foreach (MeshRenderer renderer in EnumerateRenderers(child, includeChildren: true))
                yield return renderer;
        }
    }

    private static IEnumerable<(Mesh Mesh, Matrix4x4 Matrix)> EnumerateMeshes(GameObject gameObject, MeshRenderer renderer)
    {
        if (renderer.Parts.Count > 0)
        {
            foreach (MeshPart part in renderer.Parts)
            {
                if (part.Mesh is not { } mesh)
                    continue;
                yield return (mesh, PartMatrix(gameObject, renderer, part));
            }
            yield break;
        }
        if (renderer.Mesh is { } single)
            yield return (single, RendererMatrix(gameObject, renderer));
    }

    private static Matrix4x4 PartMatrix(GameObject gameObject, MeshRenderer renderer, MeshPart part)
    {
        if (!renderer.MeshTransform.IsEmpty && renderer.MeshTransform.Resolve(gameObject.Scene) is { } modelRoot)
            return modelRoot.Transform.WorldMatrix;
        if (renderer is SkinnedMeshRenderer)
            return RootTransform(renderer)?.WorldMatrix ?? gameObject.Transform.WorldMatrix;
        if (!part.MeshTransform.IsEmpty && part.MeshTransform.Resolve(gameObject.Scene) is { } target)
            return target.Transform.WorldMatrix;
        return renderer.Owner?.Transform.WorldMatrix ?? gameObject.Transform.WorldMatrix;
    }

    private static Transform? RootTransform(MeshRenderer renderer)
    {
        Transform? current = renderer.Owner?.Transform;
        if (current is null)
            return null;
        while (current.Parent is { } parent)
            current = parent;
        return current;
    }

    private static Matrix4x4 RendererMatrix(GameObject gameObject, MeshRenderer renderer)
    {
        if (!renderer.MeshTransform.IsEmpty && renderer.MeshTransform.Resolve(gameObject.Scene) is { } target)
            return target.Transform.WorldMatrix;
        return renderer.Owner?.Transform.WorldMatrix ?? gameObject.Transform.WorldMatrix;
    }

    private static void ConvexHull(List<Vector2> points)
    {
        points.Sort(static (left, right) => left.X != right.X ? left.X.CompareTo(right.X) : left.Y.CompareTo(right.Y));
        List<Vector2> hull = new(points.Count * 2);
        for (int index = 0; index < points.Count; index++)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], points[index]) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(points[index]);
        }
        int lowerSize = hull.Count + 1;
        for (int index = points.Count - 2; index >= 0; index--)
        {
            while (hull.Count >= lowerSize && Cross(hull[^2], hull[^1], points[index]) <= 0f)
                hull.RemoveAt(hull.Count - 1);
            hull.Add(points[index]);
        }
        hull.RemoveAt(hull.Count - 1);
        points.Clear();
        points.AddRange(hull);
    }

    private static float Cross(Vector2 origin, Vector2 a, Vector2 b) =>
        (a.X - origin.X) * (b.Y - origin.Y) - (a.Y - origin.Y) * (b.X - origin.X);
}