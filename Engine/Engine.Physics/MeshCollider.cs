using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Physics;

[InspectorTooltip("Physics shape built from the mesh of the MeshRenderer on this object. Attach it to the model part that should be simulated.")]
public sealed class MeshCollider : Collider
{
    private const int MaxPreviewTriangles = 8000;
    private static readonly Vector4 GizmoColor = new(0.9f, 0.4f, 1f, 1f);

    [InspectorTooltip("Use a simplified convex hull of the mesh instead of every triangle. Much cheaper to simulate and required for dynamic rigidbodies, but concave shapes lose their hollows.")]
    public bool Convex { get; set; }

    private PhysicsMeshData? _mesh;

    internal override PhysicsColliderSpec CreateSpec(Vector3 scale, Func<GameObject, PhysicsMeshData?>? meshResolver)
    {
        Vector3 effectiveScale = GetEffectiveScale(scale);
        if (meshResolver is not null)
            _mesh = Owner is null ? null : meshResolver(Owner);
        return new PhysicsColliderSpec(
            PhysicsColliderKind.Mesh,
            Center * effectiveScale,
            Rotation,
            effectiveScale,
            0f,
            Owner?.Name ?? string.Empty,
            _mesh,
            Convex: Convex);
    }

    public override void OnDrawGizmos()
    {
        Transform owner = Owner.Transform;
        PhysicsColliderSpec spec = CreateSpec(AbsScale(owner.Scale), null);
        Vector3 origin = owner.Position + owner.Rotation.Rotate(spec.Center);
        Quaternion rotation = owner.Rotation * spec.Rotation;
        if (_mesh is null || _mesh.Vertices.Length < 3 || _mesh.Indices.Length < 3)
        {
            DebugDraw.DrawWireBox(origin, spec.Size, rotation, GizmoColor);
            return;
        }
        if (Convex)
        {
            ConvexHullPreview.PreviewHull preview = ConvexHullPreview.Get(_mesh, spec.Size);
            Vector3[] segments = preview.EdgeSegments;
            if (segments.Length == 0)
            {
                DebugDraw.DrawWireBox(origin, spec.Size, rotation, GizmoColor);
                return;
            }
            Vector3 center = origin + rotation.Rotate(preview.Center);
            for (int index = 0; index + 1 < segments.Length; index += 2)
                DebugDraw.DrawLine(
                    center + rotation.Rotate(segments[index]),
                    center + rotation.Rotate(segments[index + 1]),
                    GizmoColor);
            return;
        }
        int triangleCount = _mesh.Indices.Length / 3;
        int step = Math.Max(1, (triangleCount + MaxPreviewTriangles - 1) / MaxPreviewTriangles);
        for (int triangle = 0; triangle < triangleCount; triangle += step)
        {
            int baseIndex = triangle * 3;
            uint a = _mesh.Indices[baseIndex];
            uint b = _mesh.Indices[baseIndex + 1];
            uint c = _mesh.Indices[baseIndex + 2];
            if (a >= _mesh.Vertices.Length || b >= _mesh.Vertices.Length || c >= _mesh.Vertices.Length)
                continue;
            Vector3 pa = origin + rotation.Rotate(_mesh.Vertices[a] * spec.Size);
            Vector3 pb = origin + rotation.Rotate(_mesh.Vertices[b] * spec.Size);
            Vector3 pc = origin + rotation.Rotate(_mesh.Vertices[c] * spec.Size);
            DebugDraw.DrawLine(pa, pb, GizmoColor);
            DebugDraw.DrawLine(pb, pc, GizmoColor);
            DebugDraw.DrawLine(pc, pa, GizmoColor);
        }
    }
}