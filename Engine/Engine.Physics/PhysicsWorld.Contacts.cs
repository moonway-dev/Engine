using Engine.Mathematics;
using Engine.Scene;
using RecursiveAI.OneMath;
using RecursiveAI.OnePhysics;
using RecursiveAI.OnePhysics.Physics3D;

namespace Engine.Physics;

public sealed partial class PhysicsWorld
{
    private const float ContactOffset = 0.01f;
    private const float SurfaceTolerance = 0.001f;
    private readonly record struct CollisionPlane(Vector3 Point, Vector3 Normal, Vector3 B, Vector3 C);
    private readonly record struct CollisionEdgeKey((long X, long Y, long Z) A, (long X, long Y, long Z) B);
    private readonly record struct CollisionEdge(CollisionEdgeKey Key, Vector3D A, Vector3D B, Vector3 Normal);
    private sealed record CollisionShape(Body Body, PhysicsColliderSpec Spec, Vector3 HalfExtents,
        Vector3[]? HullPoints, CollisionPlane[]? Planes, CollisionEdge[]? Edges, Vector3D Position, QuaternionF Rotation);
    private readonly Dictionary<ShapeHandle, CollisionShape> _collisionShapes = [];
    private readonly Dictionary<CollisionEdgeKey, List<CollisionEdge>> _collisionEdges = [];
    private float _stepDuration;
    private int _surfaceShapeCount;

    private void RegisterCollisionShape(Shape shape, PhysicsColliderSpec spec, Vector3F[]? hullPoints)
    {
        Vector3 halfExtents = spec.Kind switch
        {
            PhysicsColliderKind.Sphere => new(MathF.Max(spec.Radius, MathUtil.Epsilon)),
            PhysicsColliderKind.Capsule => new(spec.Radius, spec.Size.Y * 0.5f, spec.Radius),
            PhysicsColliderKind.Cylinder => new(spec.Radius, spec.Length * 0.5f, spec.Radius),
            _ => spec.Size * 0.5f,
        };
        Vector3[]? points = hullPoints is null ? null : Array.ConvertAll(hullPoints, V);
        if (points is not null)
        {
            halfExtents = Vector3.Zero;
            foreach (Vector3 point in points)
                halfExtents = new(MathF.Max(halfExtents.X, MathF.Abs(point.X)),
                    MathF.Max(halfExtents.Y, MathF.Abs(point.Y)), MathF.Max(halfExtents.Z, MathF.Abs(point.Z)));
        }
        CollisionPlane[]? planes = shape.Body.IsStatic && spec.Kind == PhysicsColliderKind.Mesh && !spec.Convex
            ? BuildContactPlanes(spec.Mesh!, spec.Size) : null;
        CollisionEdge[]? edges = planes is null ? null : RegisterCollisionEdges(shape.Body, spec, planes);
        _collisionShapes.Add(shape.RawHandle, new(shape.Body, spec, halfExtents, points, planes, edges,
            shape.Body.Position, shape.Body.Rotation));
        if (shape.Body.IsStatic && ++_surfaceShapeCount == 1)
            _simulation.ContactModifier = FilterSurfaceContact;
    }

    private static CollisionPlane[] BuildContactPlanes(PhysicsMeshData mesh, Vector3 scale)
    {
        List<CollisionPlane> planes = new(mesh.Indices.Length / 3);
        for (int i = 0; i < mesh.Indices.Length; i += 3)
        {
            Vector3 a = mesh.Vertices[mesh.Indices[i]] * scale;
            Vector3D ab = D(mesh.Vertices[mesh.Indices[i + 1]] * scale) - D(a);
            Vector3D ac = D(mesh.Vertices[mesh.Indices[i + 2]] * scale) - D(a);
            Vector3D bc = ac - ab;
            Vector3D normal = Vector3D.Cross(ab, ac);
            double area = Math.Sqrt(normal.LengthSquared());
            double longest = Math.Max(ab.LengthSquared(), Math.Max(ac.LengthSquared(), bc.LengthSquared()));
            if (area > 1e-10 * longest && area > 0d)
                planes.Add(new(a, new((float)(normal.X / area), (float)(normal.Y / area), (float)(normal.Z / area)),
                    mesh.Vertices[mesh.Indices[i + 1]] * scale, mesh.Vertices[mesh.Indices[i + 2]] * scale));
        }
        return [.. planes];
    }

    private CollisionEdge[] RegisterCollisionEdges(Body body, PhysicsColliderSpec spec, CollisionPlane[] planes)
    {
        Dictionary<CollisionEdgeKey, List<CollisionEdge>> localEdges = [];
        Quaternion rotation = R(body.Rotation);
        foreach (CollisionPlane plane in planes)
        {
            Vector3D a = body.Position + D(rotation.Rotate(spec.Center + spec.Rotation.Rotate(plane.Point)));
            Vector3D b = body.Position + D(rotation.Rotate(spec.Center + spec.Rotation.Rotate(plane.B)));
            Vector3D c = body.Position + D(rotation.Rotate(spec.Center + spec.Rotation.Rotate(plane.C)));
            Vector3 normal = rotation.Rotate(spec.Rotation.Rotate(plane.Normal));
            Add(a, b, normal);
            Add(b, c, normal);
            Add(c, a, normal);
        }
        List<CollisionEdge> edges = [];
        foreach (var (key, adjacent) in localEdges)
        {
            if (IsSmoothEdge(adjacent))
                continue;
            edges.AddRange(adjacent);
            if (!_collisionEdges.TryGetValue(key, out List<CollisionEdge>? shared))
                _collisionEdges.Add(key, shared = []);
            shared.AddRange(adjacent);
        }
        return [.. edges];

        void Add(Vector3D a, Vector3D b, Vector3 normal)
        {
            var first = Key(a);
            var second = Key(b);
            CollisionEdgeKey key = first.CompareTo(second) < 0 ? new(first, second) : new(second, first);
            if (!localEdges.TryGetValue(key, out List<CollisionEdge>? adjacent))
                localEdges.Add(key, adjacent = []);
            adjacent.Add(new(key, a, b, normal));
        }

        static (long X, long Y, long Z) Key(Vector3D point) =>
            ((long)Math.Round(point.X * 10000d), (long)Math.Round(point.Y * 10000d), (long)Math.Round(point.Z * 10000d));
    }

    private static bool IsSmoothEdge(List<CollisionEdge> adjacent) => adjacent.Count == 2
        && Vector3.Dot(adjacent[0].Normal, adjacent[1].Normal) > 0.95f;

    private void RemoveCollisionShapes(Body body)
    {
        foreach (Shape shape in body.GetShapes())
        {
            if (!_collisionShapes.Remove(shape.RawHandle, out CollisionShape? collision))
                continue;
            if (collision.Edges is { } edges)
                RemoveCollisionEdges(edges);
            if (body.IsStatic && --_surfaceShapeCount == 0)
                _simulation.ContactModifier = null;
        }
    }

    private void RemoveCollisionEdges(CollisionEdge[] edges)
    {
        foreach (CollisionEdge edge in edges)
            if (_collisionEdges.TryGetValue(edge.Key, out List<CollisionEdge>? adjacent))
            {
                adjacent.Remove(edge);
                if (adjacent.Count == 0)
                    _collisionEdges.Remove(edge.Key);
            }
    }

    private void RefreshCollisionEdges(Body? body = null)
    {
        var changed = _collisionShapes.Where(pair => pair.Value.Planes is not null
            && (body is null || pair.Value.Body == body)
            && (pair.Value.Position != pair.Value.Body.Position || pair.Value.Rotation != pair.Value.Body.Rotation)).ToArray();
        foreach (var (handle, collision) in changed)
        {
            RemoveCollisionEdges(collision.Edges!);
            _collisionShapes[handle] = collision with
            {
                Edges = RegisterCollisionEdges(collision.Body, collision.Spec, collision.Planes!),
                Position = collision.Body.Position,
                Rotation = collision.Body.Rotation
            };
        }
    }

    private void FilterSurfaceContact(ref ContactModification contact)
    {
        if (!_collisionShapes.TryGetValue(contact.ShapeA, out CollisionShape? first)
            || !_collisionShapes.TryGetValue(contact.ShapeB, out CollisionShape? second))
            return;
        Vector3 normal = new(contact.NormalX, contact.NormalY, contact.NormalZ);
        if (first.Spec.SuspensionWheel && IsFast(first.Body)
            && Vector3.Dot(-normal, R(first.Body.Rotation).Rotate(Vector3.Up)) > 0.9f
            || second.Spec.SuspensionWheel && IsFast(second.Body)
            && Vector3.Dot(normal, R(second.Body.Rotation).Rotate(Vector3.Up)) > 0.9f)
            contact.Friction = 0f;
        float separation = float.MaxValue;
        for (int i = 0; i < contact.PointCount; i++)
            separation = MathF.Min(separation, contact.GetSeparation(i));
        if (first.Body.IsStatic && InvalidSurfaceContact(first, contact.SubShapeA, second, normal, separation)
            || second.Body.IsStatic && InvalidSurfaceContact(second, contact.SubShapeB, first, -normal, separation))
            contact.Enabled = false;
        else if (first.Body.IsStatic && IsFast(second.Body) || second.Body.IsStatic && IsFast(first.Body))
            for (int i = 0; i < contact.PointCount; i++)
                contact.SetSeparation(i, contact.GetSeparation(i) - ContactOffset);
    }

    private bool IsFast(Body body) => body.Type == BodyType.Dynamic
        && V(body.LinearVelocity).LengthSquared * _stepDuration * _stepDuration >= 0.0064f;

    private bool InvalidSurfaceContact(CollisionShape surface, int triangle, CollisionShape moving, Vector3 contactNormal, float separation)
    {
        if (!IsFast(moving.Body))
            return false;
        PhysicsColliderSpec spec = surface.Spec;
        if (spec.Kind == PhysicsColliderKind.Box)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                Vector3 normal = axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ;
                Vector3 point = normal * surface.HalfExtents;
                if (InvalidPlaneContact(surface, moving, point, normal, contactNormal, separation, false)
                    || InvalidPlaneContact(surface, moving, -point, -normal, contactNormal, separation, false))
                    return true;
            }
            return false;
        }
        if (surface.Planes is not { } planes || (uint)triangle >= (uint)planes.Length)
            return false;
        CollisionPlane plane = planes[triangle];
        Vector3 faceNormal = R(surface.Body.Rotation).Rotate(spec.Rotation.Rotate(plane.Normal));
        if (separation > SurfaceTolerance && MathF.Abs(Vector3.Dot(faceNormal, contactNormal)) < 0.99f
            && !NearMeshBoundary(surface, moving, plane, faceNormal, contactNormal))
            return true;
        return InvalidPlaneContact(surface, moving, plane.Point, plane.Normal, contactNormal, separation, true);
    }

    private bool NearMeshBoundary(CollisionShape surface, CollisionShape moving, CollisionPlane plane,
        Vector3 faceNormal, Vector3 contactNormal)
    {
        if (surface.Edges is not { } edges)
            return true;
        Quaternion rotation = R(surface.Body.Rotation);
        Vector3D point = surface.Body.Position + D(rotation.Rotate(surface.Spec.Center + surface.Spec.Rotation.Rotate(plane.Point)));
        Vector3D center = moving.Body.Position + D(R(moving.Body.Rotation).Rotate(moving.Spec.Center));
        float radius = moving.HalfExtents.Length + 0.25f;
        foreach (CollisionEdge edge in edges)
        {
            if (Vector3.Dot(faceNormal, edge.Normal) < 0.999f
                || MathF.Abs(Vector3.Dot(V(edge.A - point), faceNormal)) > SurfaceTolerance)
                continue;
            List<CollisionEdge> adjacent = _collisionEdges[edge.Key];
            if (IsSmoothEdge(adjacent))
                continue;
            Vector3 direction = V(edge.B - edge.A);
            Vector3 outward = Vector3.Cross(direction, edge.Normal).Normalized;
            if (Vector3.Dot(contactNormal, outward) <= SurfaceTolerance)
                continue;
            Vector3 offset = V(center - edge.A);
            float fraction = MathUtil.Clamp(Vector3.Dot(offset, direction) / direction.LengthSquared, 0f, 1f);
            if ((offset - direction * fraction).LengthSquared <= radius * radius)
                return true;
        }
        return false;
    }

    private bool InvalidPlaneContact(CollisionShape surface, CollisionShape moving, Vector3 point, Vector3 normal,
        Vector3 contactNormal, float separation, bool twoSided)
    {
        Body body = moving.Body;
        PhysicsColliderSpec spec = surface.Spec;
        Vector3 velocity = V(body.LinearVelocity);
        Quaternion surfaceRotation = R(surface.Body.Rotation);
        Quaternion rotation = R(body.Rotation);
        normal = surfaceRotation.Rotate(spec.Rotation.Rotate(normal));
        var surfacePosition = surface.Body.Position;
        var bodyPosition = body.Position;
        Vector3 relativePosition = new((float)(bodyPosition.X - surfacePosition.X),
            (float)(bodyPosition.Y - surfacePosition.Y), (float)(bodyPosition.Z - surfacePosition.Z));
        Vector3 plane = surfaceRotation.Rotate(spec.Center + spec.Rotation.Rotate(point));
        Vector3 center = relativePosition + rotation.Rotate(moving.Spec.Center);
        float distance = Vector3.Dot(center - plane, normal);
        if (twoSided && distance < 0f)
        {
            distance = -distance;
            normal = -normal;
        }
        Vector3 localNormal = (rotation * moving.Spec.Rotation).Inverse.Rotate(normal);
        float radius;
        if (moving.Spec.Kind == PhysicsColliderKind.Sphere)
            radius = moving.HalfExtents.X;
        else if (moving.Spec.Kind == PhysicsColliderKind.Capsule)
        {
            float sphereRadius = MathF.Min(moving.Spec.Radius, moving.Spec.Size.Y * 0.5f);
            radius = sphereRadius + MathF.Abs(localNormal.Y) * (moving.Spec.Size.Y * 0.5f - sphereRadius);
        }
        else if (moving.Spec.Kind == PhysicsColliderKind.Cylinder)
            radius = moving.HalfExtents.Y * MathF.Abs(localNormal.Y)
                + moving.HalfExtents.X * MathF.Sqrt(localNormal.X * localNormal.X + localNormal.Z * localNormal.Z);
        else if (moving.Spec.Kind == PhysicsColliderKind.Mesh)
        {
            if (moving.HullPoints is not { } points)
                return false;
            radius = float.MinValue;
            foreach (Vector3 vertex in points)
                radius = MathF.Max(radius, -Vector3.Dot(vertex, localNormal));
        }
        else
            radius = MathF.Abs(localNormal.X) * moving.HalfExtents.X + MathF.Abs(localNormal.Y) * moving.HalfExtents.Y
                + MathF.Abs(localNormal.Z) * moving.HalfExtents.Z;
        float gap = distance - radius;
        float towardPlane = MathF.Max(0f, -Vector3.Dot(velocity, normal));
        Vector3 angular = V(body.AngularVelocity);
        float reach = (moving.Spec.Center - V(body.CenterOfMass)).Length + moving.HalfExtents.Length;
        float angularMotion = angular.Length * reach * _stepDuration;
        float motion = towardPlane * _stepDuration + angularMotion;
        float acceleration = Gravity.Length * _stepDuration * _stepDuration;
        if (gap > motion + acceleration + ContactOffset)
            return true;
        return separation > SurfaceTolerance && gap >= -SurfaceTolerance && Vector3.Dot(normal, contactNormal) < 0.99f
            && motion <= MathF.Max(gap, 0f) + SurfaceTolerance;
    }
}
