using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

[InspectorTooltip("Unity-style particle system. Simulates on the CPU and renders billboards, stretched billboards, meshes or trails.")]
[InspectorCategory("Rendering", Order = 30)]
public sealed class ParticleSystem : Component
{
    static ParticleSystem()
    {
        SceneSerializer.RegisterSupportedType(typeof(ParticleMainModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleEmissionModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleShapeModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleVelocityOverLifetimeModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleLimitVelocityModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleInheritVelocityModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleLifetimeByEmitterSpeedModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleForceOverLifetimeModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleColorOverLifetimeModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleColorBySpeedModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleSizeOverLifetimeModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleSizeBySpeedModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleRotationOverLifetimeModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleRotationBySpeedModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleExternalForcesModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleNoiseModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleCollisionModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleTriggerModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleSubEmittersModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleTextureSheetAnimationModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleTrailModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleLightsModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleCustomDataModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleRendererModule));
        SceneSerializer.RegisterSupportedType(typeof(ParticleMeshEntry));
        SceneSerializer.RegisterSupportedType(typeof(ParticleBurst));
        SceneSerializer.RegisterSupportedType(typeof(ParticleCollisionPlane));
        SceneSerializer.RegisterSupportedType(typeof(ParticleSubEmitter));
        SceneSerializer.RegisterSupportedType(typeof(ParticleCustomDataChannel));
        SceneSerializer.RegisterSupportedType(typeof(ParticleCurve));
        SceneSerializer.RegisterSupportedType(typeof(ParticleCurveKey));
        SceneSerializer.RegisterSupportedType(typeof(ParticleGradient));
        SceneSerializer.RegisterSupportedType(typeof(ParticleGradientKey));
        SceneSerializer.RegisterSupportedType(typeof(ParticleGradientAlphaKey));
        ParticleModuleJsonContext.Register();
    }

    [InspectorGroup("Modules")]
    public ParticleMainModule Main { get; set; } = new();
    [InspectorGroup("Modules")]
    public ParticleEmissionModule Emission { get; set; } = new();
    [InspectorGroup("Modules")]
    public ParticleShapeModule Shape { get; set; } = new();
    [InspectorGroup("Velocity")]
    public ParticleVelocityOverLifetimeModule VelocityOverLifetime { get; set; } = new();
    [InspectorGroup("Velocity")]
    public ParticleLimitVelocityModule LimitVelocityOverLifetime { get; set; } = new();
    [InspectorGroup("Velocity")]
    public ParticleInheritVelocityModule InheritVelocity { get; set; } = new();
    [InspectorGroup("Velocity")]
    public ParticleLifetimeByEmitterSpeedModule LifetimeByEmitterSpeed { get; set; } = new();
    [InspectorGroup("Velocity")]
    public ParticleForceOverLifetimeModule ForceOverLifetime { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleColorOverLifetimeModule ColorOverLifetime { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleColorBySpeedModule ColorBySpeed { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleSizeOverLifetimeModule SizeOverLifetime { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleSizeBySpeedModule SizeBySpeed { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleRotationOverLifetimeModule RotationOverLifetime { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleRotationBySpeedModule RotationBySpeed { get; set; } = new();
    [InspectorGroup("Forces")]
    public ParticleExternalForcesModule ExternalForces { get; set; } = new();
    [InspectorGroup("Forces")]
    public ParticleNoiseModule Noise { get; set; } = new();
    [InspectorGroup("Collision")]
    public ParticleCollisionModule Collision { get; set; } = new();
    [InspectorGroup("Collision")]
    public ParticleTriggerModule Triggers { get; set; } = new();
    [InspectorGroup("Emission")]
    public ParticleSubEmittersModule SubEmitters { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleTextureSheetAnimationModule TextureSheetAnimation { get; set; } = new();
    [InspectorGroup("Rendering Over Lifetime")]
    public ParticleTrailModule Trails { get; set; } = new();
    [InspectorGroup("Forces")]
    public ParticleLightsModule Lights { get; set; } = new();
    [InspectorGroup("Modules")]
    public ParticleCustomDataModule CustomData { get; set; } = new();
    [InspectorGroup("Renderer")]
    public ParticleRendererModule Renderer { get; set; } = new();

    internal ParticleRuntime Runtime { get; } = new();

    public event Action? ParticleStopped;
    public event Action<Vector3, Vector3>? ParticleCollision;
    public event Action<Vector3>? ParticleTriggerEnter;
    public event Action<Vector3>? ParticleDeath;

    public bool IsPlaying => Runtime.Playing;
    public bool IsPaused => Runtime.Paused;
    public bool IsStopped => !Runtime.Playing;
    public bool IsEmitting => Runtime.Playing && !Runtime.Paused && Runtime.Emitting;
    public int ParticleCount => Runtime.Count + Runtime.GpuCount;
    public float Time => Runtime.Age;
    public float SimulationTime => Runtime.Age;

    [InspectorButton("Play")]
    public void Play()
    {
        Runtime.Playing = true;
        Runtime.Paused = false;
        Runtime.Emitting = true;
        ParticleSimulation.Rewind(this);
    }

    [InspectorButton("Pause")]
    public void Pause()
    {
        if (!Runtime.Playing)
            return;
        Runtime.Paused = true;
    }

    [InspectorButton("Stop")]
    public void Stop()
    {
        ParticleSimulation.ClearParticles(this);
        Runtime.Playing = false;
        Runtime.Paused = false;
        Runtime.Emitting = false;
        Runtime.Age = 0f;
        Runtime.DelayRemaining = 0f;
        Runtime.BurstCycle = -1;
    }

    public void Clear() => ParticleSimulation.ClearParticles(this);

    public void Emit(int count)
    {
        if (count <= 0)
            return;
        ParticleSimulation.EmitManually(this, count);
    }

    protected override void OnAttach()
    {
        Runtime.Reset(this);
    }

    protected override void OnDetach()
    {
        Runtime.Clear();
    }

    public override void OnDrawGizmos()
    {
        if (!IsActiveInHierarchy)
            return;
        Matrix4x4 matrix = Transform.WorldMatrix;
        Vector3 origin = Vector3.TransformPoint(Shape.Position, matrix);
        float scale = MathF.Max(MathF.Abs(Transform.Scale.X), MathF.Max(MathF.Abs(Transform.Scale.Y), MathF.Abs(Transform.Scale.Z)));
        float radius = MathF.Max(Shape.Radius * scale, 0.05f);
        switch (Shape.Shape)
        {
            case ParticleShapeType.Sphere:
            case ParticleShapeType.Hemisphere:
            case ParticleShapeType.Donut:
                DebugDraw.DrawWireSphere(origin, radius, new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
            case ParticleShapeType.Cone:
                DebugDraw.DrawWireCylinder(origin, Transform.Rotation, radius, MathF.Max(Shape.Length * scale, 0.05f), new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
            case ParticleShapeType.Box:
                DebugDraw.DrawWireBox(origin, Shape.BoxExtents * scale, Transform.Rotation, new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
            case ParticleShapeType.Circle:
                DebugDraw.DrawWireSphere(origin, radius, new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
            case ParticleShapeType.Edge:
                DebugDraw.DrawWireBox(origin, new Vector3(radius * 2f, 0.05f, 0.05f) * scale, Transform.Rotation, new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
            case ParticleShapeType.Rectangle:
                DebugDraw.DrawWireBox(origin, new Vector3(Shape.BoxExtents.X, 0.05f, Shape.BoxExtents.Y) * scale, Transform.Rotation, new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
            default:
                DebugDraw.DrawWireSphere(origin, radius, new Vector4(0.35f, 0.75f, 1f, 0.7f));
                break;
        }
    }

    internal void RaiseCollision(Vector3 position, Vector3 normal) => ParticleCollision?.Invoke(position, normal);

    internal void RaiseTrigger(Vector3 position) => ParticleTriggerEnter?.Invoke(position);

    internal void RaiseDeath(Vector3 position) => ParticleDeath?.Invoke(position);

    internal void RaiseStopped() => ParticleStopped?.Invoke();
}