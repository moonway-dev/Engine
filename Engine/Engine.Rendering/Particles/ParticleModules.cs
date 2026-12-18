using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Rendering;

public enum ParticleSimulationSpace
{
    Local,
    World,
    Custom,
}

public enum ParticleDeltaTime
{
    Scaled,
    Unscaled,
}

public enum ParticleStopAction
{
    None,
    Disable,
    Destroy,
    Callback,
}

public enum ParticleCullingMode
{
    Automatic,
    PauseAndCatchUp,
    Pause,
    AlwaysSimulate,
}

public enum ParticleRingBufferMode
{
    Disabled,
    PauseUntilReplaced,
    LoopUntilReplaced,
}

public enum ParticleEmitterVelocityMode
{
    Transform,
    Rigidbody,
}

public enum ParticleShapeType
{
    Sphere,
    Hemisphere,
    Cone,
    Box,
    Circle,
    Edge,
    Donut,
    Rectangle,
    MeshRenderer,
}

public enum ParticleShapeMode
{
    Random,
    Loop,
    PingPong,
    BurstSpread,
}

public enum ParticleShapeEmitFrom
{
    Volume,
    Shell,
    Edge,
    Base,
}

public enum ParticleMeshType
{
    Vertex,
    Edge,
    Triangle,
}

public enum ParticleInheritVelocityMode
{
    Initial,
    Current,
}

public enum ParticleExternalForcesFilter
{
    Everything,
    LayerMask,
    List,
}

public enum ParticleNoiseQuality
{
    Low,
    Medium,
    High,
}

public enum ParticleCollisionType
{
    Planes,
    World,
}

public enum ParticleCollisionMode
{
    Dimension3D,
    Dimension2D,
}

public enum ParticleCollisionQuality
{
    High,
    Medium,
    Low,
}

public enum ParticleTriggerAction
{
    Ignore,
    Kill,
    AnimateColor,
    AnimateSize,
    AnimateSpeed,
    AnimateRotation,
    Callback,
}

public enum ParticleSubEmitterCondition
{
    Birth,
    Collision,
    Death,
    Trigger,
    Manual,
}

public enum ParticleSheetAnimationType
{
    WholeSheet,
    SingleRow,
}

public enum ParticleTrailMode
{
    Ribbon,
    Particles,
}

public enum ParticleTrailTextureMode
{
    Stretch,
    Tile,
    DistributePerSegment,
    RepeatPerSegment,
}

public enum ParticleRenderMode
{
    Billboard,
    StretchedBillboard,
    HorizontalBillboard,
    VerticalBillboard,
    Mesh,
    None,
}

public enum ParticleSortMode
{
    None,
    ByDistance,
    OldestInFront,
    YoungestInFront,
    ByDepth,
}

public enum ParticleRenderAlignment
{
    View,
    World,
    Local,
    Facing,
    Velocity,
}

public enum ParticleBlendMode
{
    Alpha,
    Additive,
    Premultiplied,
    Multiply,
}

public enum ParticleLightingMode
{
    Unlit,
    Lit,
}

public enum ParticleFlipMode
{
    None,
    Horizontal,
    Vertical,
}

public sealed record ParticleBurst
{
    public float Time { get; set; }
    public ParticleCurve Count { get; set; } = ParticleCurve.ConstantValue(30f);
    public int Cycles { get; set; } = 1;
    public float RepeatInterval { get; set; } = 0.01f;
    public float Probability { get; set; } = 1f;
}

public sealed record ParticleMainModule
{
    public float Duration { get; set; } = 5f;
    public bool Looping { get; set; } = true;
    public bool Prewarm { get; set; }
    public ParticleCurve StartDelay { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve StartLifetime { get; set; } = ParticleCurve.ConstantValue(5f);
    public ParticleCurve StartSpeed { get; set; } = ParticleCurve.ConstantValue(5f);
    public bool StartSize3D { get; set; }
    public ParticleCurve StartSize { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve StartSizeX { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve StartSizeY { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve StartSizeZ { get; set; } = ParticleCurve.ConstantValue(1f);
    public bool StartRotation3D { get; set; }
    public ParticleCurve StartRotation { get; set; } = ParticleCurve.ConstantValue(0f, MathUtil.TwoPi);
    public ParticleCurve StartRotationX { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve StartRotationY { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve StartRotationZ { get; set; } = ParticleCurve.ConstantValue(0f, MathUtil.TwoPi);
    [InspectorRange(0f, 1f)]
    public float FlipRotation { get; set; }
    public ParticleGradient StartColor { get; set; } = new();
    public ParticleCurve GravityModifier { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleSimulationSpace SimulationSpace { get; set; } = ParticleSimulationSpace.Local;
    public EntityReference CustomSimulationSpace { get; set; }
    public float SimulationSpeed { get; set; } = 1f;
    public ParticleDeltaTime DeltaTime { get; set; } = ParticleDeltaTime.Scaled;
    public ParticleEmitterVelocityMode EmitterVelocityMode { get; set; } = ParticleEmitterVelocityMode.Transform;
    [InspectorRange(0, 100000)]
    public int MaxParticles { get; set; } = 1000;
    public bool AutoRandomSeed { get; set; } = true;
    public uint RandomSeed { get; set; } = 1u;
    public bool PlayOnAwake { get; set; } = true;
    public bool GpuSimulation { get; set; }
    public ParticleStopAction StopAction { get; set; } = ParticleStopAction.None;
    public ParticleCullingMode CullingMode { get; set; } = ParticleCullingMode.Automatic;
    public ParticleRingBufferMode RingBufferMode { get; set; } = ParticleRingBufferMode.Disabled;
    [InspectorRange(0f, 1f)]
    public float RingBufferLoopRange { get; set; } = 0.1f;
}

public sealed record ParticleEmissionModule
{
    public bool Enabled { get; set; } = true;
    public ParticleCurve RateOverTime { get; set; } = ParticleCurve.ConstantValue(10f);
    public ParticleCurve RateOverDistance { get; set; } = ParticleCurve.ConstantValue(0f);
    public List<ParticleBurst> Bursts { get; set; } = [];
}

public sealed record ParticleShapeModule
{
    public bool Enabled { get; set; } = true;
    public ParticleShapeType Shape { get; set; } = ParticleShapeType.Cone;
    public ParticleShapeMode Mode { get; set; } = ParticleShapeMode.Random;
    [InspectorRange(0f, 1000f)]
    public float Radius { get; set; } = 1f;
    [InspectorRange(0f, 1f)]
    public float RadiusThickness { get; set; } = 1f;
    [InspectorRange(0f, 90f)]
    public float Angle { get; set; } = 25f;
    [InspectorRange(0.01f, 1000f)]
    public float Length { get; set; } = 5f;
    [InspectorRange(0f, 360f)]
    public float Arc { get; set; } = 360f;
    [InspectorRange(0f, 1f)]
    public float Spread { get; set; }
    [InspectorRange(0f, 1f)]
    public float DonutRadius { get; set; } = 0.2f;
    public Vector3 BoxExtents { get; set; } = Vector3.One;
    public ParticleShapeEmitFrom EmitFrom { get; set; } = ParticleShapeEmitFrom.Volume;
    public ParticleMeshType MeshType { get; set; } = ParticleMeshType.Vertex;
    public EntityReference MeshRenderer { get; set; }
    public AssetReference Mesh { get; set; }
    [InspectorRange(0f, 1f)]
    public float AlignToDirection { get; set; }
    [InspectorRange(0f, 1f)]
    public float RandomizeDirection { get; set; }
    [InspectorRange(0f, 1f)]
    public float SpherizeDirection { get; set; }
    [InspectorRange(0f, 100f)]
    public float RandomizePosition { get; set; }
    public Vector3 Position { get; set; }
    public Vector3 Rotation { get; set; }
    public Vector3 Scale { get; set; } = Vector3.One;
    public ParticleFlipMode FlipUv { get; set; }
}

public sealed record ParticleVelocityOverLifetimeModule
{
    public bool Enabled { get; set; }
    public ParticleSimulationSpace Space { get; set; } = ParticleSimulationSpace.Local;
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(0f);
    public float SpeedModifier { get; set; } = 1f;
    public float Radial { get; set; }
    public ParticleCurve OrbitalX { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve OrbitalY { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve OrbitalZ { get; set; } = ParticleCurve.ConstantValue(0f);
}

public sealed record ParticleLimitVelocityModule
{
    public bool Enabled { get; set; }
    public ParticleSimulationSpace Space { get; set; } = ParticleSimulationSpace.Local;
    public ParticleCurve Limit { get; set; } = ParticleCurve.ConstantValue(10f);
    [InspectorRange(0f, 1f)]
    public float Dampen { get; set; } = 1f;
    [InspectorRange(0f, 1f)]
    public float Drag { get; set; }
    public bool MultiplyBySize { get; set; } = true;
    public bool MultiplyByVelocity { get; set; }
}

public sealed record ParticleInheritVelocityModule
{
    public bool Enabled { get; set; }
    public ParticleInheritVelocityMode Mode { get; set; } = ParticleInheritVelocityMode.Current;
    public ParticleCurve Multiplier { get; set; } = ParticleCurve.ConstantValue(1f);
}

public sealed record ParticleLifetimeByEmitterSpeedModule
{
    public bool Enabled { get; set; }
    public ParticleCurve Curve { get; set; } = ParticleCurve.ConstantValue(1f);
    public Vector2 Range { get; set; } = new(0f, 1f);
}

public sealed record ParticleForceOverLifetimeModule
{
    public bool Enabled { get; set; }
    public ParticleSimulationSpace Space { get; set; } = ParticleSimulationSpace.Local;
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(0f);
    public bool Randomize { get; set; }
}

public sealed record ParticleColorOverLifetimeModule
{
    public bool Enabled { get; set; }
    public ParticleGradient Color { get; set; } = ParticleGradient.FromKeys(Engine.Mathematics.Color.White, Engine.Mathematics.Color.White, 1f, 0f);
}

public sealed record ParticleColorBySpeedModule
{
    public bool Enabled { get; set; }
    public ParticleGradient Color { get; set; } = ParticleGradient.FromKeys(Engine.Mathematics.Color.White, Engine.Mathematics.Color.White);
    public Vector2 SpeedRange { get; set; } = new(0f, 1f);
}

public sealed record ParticleSizeOverLifetimeModule
{
    public bool Enabled { get; set; }
    public bool SeparateAxes { get; set; }
    public ParticleCurve Size { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(1f);
}

public sealed record ParticleSizeBySpeedModule
{
    public bool Enabled { get; set; }
    public bool SeparateAxes { get; set; }
    public ParticleCurve Size { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(1f);
    public Vector2 SpeedRange { get; set; } = new(0f, 1f);
}

public sealed record ParticleRotationOverLifetimeModule
{
    public bool Enabled { get; set; }
    public bool SeparateAxes { get; set; }
    public ParticleCurve AngularVelocity { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(0f);
}

public sealed record ParticleRotationBySpeedModule
{
    public bool Enabled { get; set; }
    public bool SeparateAxes { get; set; }
    public ParticleCurve AngularVelocity { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(0f);
    public Vector2 SpeedRange { get; set; } = new(0f, 1f);
}

public sealed record ParticleExternalForcesModule
{
    public bool Enabled { get; set; }
    public float Multiplier { get; set; } = 1f;
    public ParticleExternalForcesFilter InfluenceFilter { get; set; } = ParticleExternalForcesFilter.Everything;
    public int LayerMask { get; set; }
}

public sealed record ParticleNoiseModule
{
    public bool Enabled { get; set; }
    public bool SeparateAxes { get; set; }
    public ParticleCurve Strength { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve StrengthX { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve StrengthY { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve StrengthZ { get; set; } = ParticleCurve.ConstantValue(1f);
    [InspectorRange(0.01f, 100f)]
    public float Frequency { get; set; } = 0.5f;
    public ParticleCurve ScrollSpeed { get; set; } = ParticleCurve.ConstantValue(0f);
    public bool Damping { get; set; } = true;
    [InspectorRange(1, 8)]
    public int OctaveCount { get; set; } = 1;
    [InspectorRange(0f, 1f)]
    public float OctaveMultiplier { get; set; } = 0.5f;
    [InspectorRange(0.1f, 4f)]
    public float OctaveScale { get; set; } = 2f;
    public ParticleNoiseQuality Quality { get; set; } = ParticleNoiseQuality.Medium;
    public float PositionAmount { get; set; } = 1f;
    public float RotationAmount { get; set; }
    public float SizeAmount { get; set; }
    public bool Drag { get; set; }
    public float DragMultiplier { get; set; } = 1f;
}

public sealed record ParticleCollisionPlane
{
    public EntityReference Transform { get; set; }
    public bool Enabled { get; set; } = true;
}

public sealed record ParticleCollisionModule
{
    public bool Enabled { get; set; }
    public ParticleCollisionType Type { get; set; } = ParticleCollisionType.Planes;
    public ParticleCollisionMode Mode { get; set; } = ParticleCollisionMode.Dimension3D;
    public List<ParticleCollisionPlane> Planes { get; set; } = [];
    public ParticleCurve Dampen { get; set; } = ParticleCurve.ConstantValue(0f, 1f);
    public ParticleCurve Bounce { get; set; } = ParticleCurve.ConstantValue(0f, 1f);
    public ParticleCurve LifetimeLoss { get; set; } = ParticleCurve.ConstantValue(0f, 1f);
    [InspectorRange(0f, 1000f)]
    public float MinKillSpeed { get; set; }
    [InspectorRange(0f, 1000f)]
    public float MaxKillSpeed { get; set; }
    public float RadiusScale { get; set; } = 1f;
    public int CollidesWith { get; set; } = -1;
    public ParticleCollisionQuality Quality { get; set; } = ParticleCollisionQuality.Medium;
    public bool SendCollisionMessages { get; set; } = true;
    public bool EnableDynamicColliders { get; set; } = true;
    public float VoxelSize { get; set; } = 0.5f;
    public float ColliderForce { get; set; }
    public bool MultiplyByCollisionAngle { get; set; } = true;
    public bool MultiplyByParticleSpeed { get; set; } = true;
    public bool MultiplyByParticleSize { get; set; } = true;
}

public sealed record ParticleTriggerModule
{
    public bool Enabled { get; set; }
    public List<EntityReference> Colliders { get; set; } = [];
    public ParticleTriggerAction Inside { get; set; } = ParticleTriggerAction.Ignore;
    public ParticleTriggerAction Outside { get; set; } = ParticleTriggerAction.Ignore;
    public ParticleTriggerAction Enter { get; set; } = ParticleTriggerAction.Ignore;
    public ParticleTriggerAction Exit { get; set; } = ParticleTriggerAction.Ignore;
    public float RadiusScale { get; set; } = 1f;
    public int CollidesWith { get; set; } = -1;
    public float ColorMultiplier { get; set; } = 1f;
    public float SizeMultiplier { get; set; } = 1f;
    public float SpeedMultiplier { get; set; } = 1f;
    public float RotationMultiplier { get; set; } = 1f;
    public ParticleGradient Color { get; set; } = new();
}

public sealed record ParticleSubEmitter
{
    public ParticleSubEmitterCondition Condition { get; set; } = ParticleSubEmitterCondition.Birth;
    public ComponentReference Emitter { get; set; }
    [InspectorRange(0f, 1f)]
    public float Probability { get; set; } = 1f;
    public bool InheritVelocity { get; set; }
    public bool InheritSize { get; set; }
    public bool InheritRotation { get; set; }
    public bool InheritLifetime { get; set; }
    public bool InheritColor { get; set; }
    public float EmitCooldown { get; set; }
}

public sealed record ParticleSubEmittersModule
{
    public bool Enabled { get; set; }
    public List<ParticleSubEmitter> Emitters { get; set; } = [];
}

public sealed record ParticleTextureSheetAnimationModule
{
    public bool Enabled { get; set; }
    public Vector2 Tiles { get; set; } = new(1f, 1f);
    public ParticleSheetAnimationType Animation { get; set; } = ParticleSheetAnimationType.WholeSheet;
    public ParticleCurve FrameOverTime { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve StartFrame { get; set; } = ParticleCurve.ConstantValue(0f);
    public float Cycles { get; set; } = 1f;
    public bool FlipU { get; set; }
    public bool FlipV { get; set; }
    public int UvChannel { get; set; }
}

public sealed record ParticleTrailModule
{
    public bool Enabled { get; set; }
    public ParticleTrailMode Mode { get; set; } = ParticleTrailMode.Ribbon;
    [InspectorRange(0f, 1f)]
    public float Ratio { get; set; } = 1f;
    public ParticleCurve Lifetime { get; set; } = ParticleCurve.ConstantValue(1f);
    [InspectorRange(0f, 10f)]
    public float MinVertexDistance { get; set; } = 0.1f;
    public int MaxVertices { get; set; } = 16;
    public ParticleTrailTextureMode TextureMode { get; set; } = ParticleTrailTextureMode.Stretch;
    public bool SizeAffectsWidth { get; set; } = true;
    public bool SizeAffectsLifetime { get; set; }
    public bool InheritParticleColor { get; set; } = true;
    public ParticleGradient ColorOverLifetime { get; set; } = ParticleGradient.FromKeys(Engine.Mathematics.Color.White, Engine.Mathematics.Color.White);
    public ParticleCurve WidthOverTrail { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleGradient ColorOverTrail { get; set; } = ParticleGradient.FromKeys(Engine.Mathematics.Color.White, new Engine.Mathematics.Color(1f, 1f, 1f, 0f));
    public ParticleCurve WidthOverLifetime { get; set; } = ParticleCurve.ConstantValue(1f);
    public bool DieWithParticles { get; set; } = true;
    public bool WorldSpace { get; set; } = true;
    public bool GenerateLightingData { get; set; }
}

public sealed record ParticleLightsModule
{
    public bool Enabled { get; set; }
    [InspectorRange(0f, 1f)]
    public float Ratio { get; set; } = 0.1f;
    public bool UseParticleColor { get; set; } = true;
    public bool SizeAffectsRange { get; set; } = true;
    public bool AlphaAffectsIntensity { get; set; } = true;
    public ParticleCurve RangeMultiplier { get; set; } = ParticleCurve.ConstantValue(1f);
    public ParticleCurve IntensityMultiplier { get; set; } = ParticleCurve.ConstantValue(1f);
    [InspectorRange(1, 8)]
    public int MaximumLights { get; set; } = 4;
}

public sealed record ParticleCustomDataChannel
{
    public ParticleCurve X { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Y { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve Z { get; set; } = ParticleCurve.ConstantValue(0f);
    public ParticleCurve W { get; set; } = ParticleCurve.ConstantValue(0f);
}

public sealed record ParticleCustomDataModule
{
    public bool Enabled { get; set; }
    public List<ParticleCustomDataChannel> Channels { get; set; } = [new(), new()];
}

public sealed record ParticleMeshEntry
{
    public AssetReference Mesh { get; set; }
    public float Weight { get; set; } = 1f;
}

public sealed record ParticleRendererModule
{
    public ParticleRenderMode RenderMode { get; set; } = ParticleRenderMode.Billboard;
    public ParticleRenderAlignment Alignment { get; set; } = ParticleRenderAlignment.View;
    public ParticleSortMode SortMode { get; set; } = ParticleSortMode.None;
    public float SortingFudge { get; set; }
    public AssetReference Material { get; set; }
    public AssetReference TrailMaterial { get; set; }
    public AssetReference Mesh { get; set; }
    public List<ParticleMeshEntry> Meshes { get; set; } = [];
    public ParticleBlendMode BlendMode { get; set; } = ParticleBlendMode.Alpha;
    public ParticleLightingMode Lighting { get; set; } = ParticleLightingMode.Unlit;
    public bool SoftParticles { get; set; }
    [InspectorRange(0.001f, 10f)]
    public float SoftDistance { get; set; } = 0.5f;
    [InspectorRange(0f, 1f)]
    public float Opacity { get; set; } = 1f;
    [InspectorRange(0f, 1f)]
    public float MinParticleSize { get; set; }
    [InspectorRange(0f, 1f)]
    public float MaxParticleSize { get; set; } = 0.5f;
    public Vector3 Flip { get; set; }
    public bool AllowRoll { get; set; } = true;
    public Vector3 Pivot { get; set; } = new(0.5f, 0.5f, 0.5f);
    public float CameraScale { get; set; } = 1f;
    public float VelocityScale { get; set; } = 1f;
    public float LengthScale { get; set; } = 2f;
    public bool FreeformStretching { get; set; }
    public bool RotateWithStretch { get; set; } = true;
    [InspectorRange(0f, 1f)]
    public float NormalDirection { get; set; }
    public bool CastShadows { get; set; }
    public bool ReceiveShadows { get; set; }
    public int SortingOrder { get; set; }
}