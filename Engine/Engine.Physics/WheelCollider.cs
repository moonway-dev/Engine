using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Physics;

internal enum SuspensionProbeState
{
    Airborne,
    Supported,
    Blocked,
}

public readonly record struct WheelVisualState(float Travel, float Roll, float SteeringDegrees);

public readonly record struct WheelContact(
    WheelCollider Wheel, bool Grounded, float DeltaTime, float SprungMass, Vector3 Gravity,
    Vector3 Anchor, Vector3 Up, Vector3 Point, Vector3 Normal, Vector3 Forward, Vector3 Lateral,
    Vector3 AnchorVelocity, Vector3 ContactVelocity, float Compression, float AngularVelocity);

public readonly record struct WheelForces(
    Vector3 SuspensionForce, Vector3 TireForce, float AngularVelocity, float Load, float SlipFraction,
    Vector3? SuspensionPoint = null, Vector3? TirePoint = null);

internal readonly record struct WheelColliderRollbackState(
    Vector3 LocalAnchor,
    float Radius,
    float Width,
    int PhysicsLayer,
    float SuspensionDistance,
    float VisualCompressionLimit,
    float Frequency,
    float DampingRatio,
    float LateralGrip,
    float ForwardGrip,
    float MaxSuspensionForce,
    float MaxLateralAcceleration,
    float FrictionCoefficient,
    float AntiRollStiffness,
    float Load,
    float SlipFraction,
    float MotorTorque,
    float SteerAngle,
    float BrakeTorque,
    bool SpinInPlace,
    bool IsGrounded,
    Vector3 ContactPoint,
    float Compression,
    float RollAngle,
    float SpinAngularVelocity,
    float SmoothedCompression,
    Vector3 SmoothedNormal,
    float LastTravel,
    float LastRoll,
    float PreviousTravel,
    float PreviousRoll,
    float PreviousSteer,
    float LastSteer,
    float GizmoGravityMagnitude,
    float RenderInterpolationAlpha,
    bool HasVisual);

[InspectorTooltip("Sphere-cast suspension wheel. Place on a child object of the vehicle, one per wheel; drives the wheel mesh rotation and travel.")]
public sealed class WheelCollider : Component
{
    [InspectorTooltip("Wheel rest position relative to the vehicle body; suspension compresses upward and droops downward from here.")]
    public Vector3 LocalAnchor { get; set; }
    [EntityReference]
    [InspectorHidden]
    public EntityReference VisualWheelTransform { get; set; }
    [EntityReference]
    [InspectorHidden]
    public EntityReference BrakeVisualTransform { get; set; }
    [InspectorRange(0.05f, 3f)]
    public float Radius { get; set; } = 0.6f;
    [InspectorRange(0.05f, 1.5f)]
    [InspectorTooltip("Physical wheel width along the axle, in meters; the wheel collider is a cylinder of this width.")]
    public float Width { get; set; } = 0.3f;
    [InspectorLayer]
    [InspectorTooltip("Physics layer index from Project Settings; the wheel's collision cylinder uses it inside the vehicle body.")]
    public int PhysicsLayer { get; set; }
    [InspectorRange(0.05f, 2f)]
    [InspectorTooltip("Maximum suspension travel in meters.")]
    public float SuspensionDistance { get; set; } = 0.3f;
    [InspectorRange(0f, 2f)]
    [InspectorTooltip("Maximum upward movement of the wheel mesh from its rest position, in meters. Zero uses the full suspension travel.")]
    public float VisualCompressionLimit { get; set; }
    [InspectorRange(0.5f, 20f)]
    [InspectorTooltip("Suspension spring frequency in hertz.")]
    public float Frequency { get; set; } = 1.8f;
    [InspectorRange(0f, 1f)]
    public float DampingRatio { get; set; } = 0.85f;
    [InspectorRange(0f, 2f)]
    [InspectorTooltip("How strongly the tire resists sideways sliding.")]
    public float LateralGrip { get; set; } = 1f;
    [InspectorRange(0f, 2f)]
    [InspectorTooltip("How strongly the tire converts torque into forward motion.")]
    public float ForwardGrip { get; set; } = 1f;
    [InspectorRange(500f, 200000f)]
    [InspectorTooltip("Maximum suspension spring force per wheel, in newtons.")]
    public float MaxSuspensionForce { get; set; } = 12000f;
    [InspectorRange(1f, 40f)]
    [InspectorTooltip("Maximum sideways acceleration the tires can generate, in m/s². Prevents rolling over in sharp turns.")]
    public float MaxLateralAcceleration { get; set; } = 12f;
    [InspectorRange(0.2f, 3f)]
    [InspectorTooltip("Peak tire friction coefficient. Total tire force is limited to this times the current suspension load.")]
    public float FrictionCoefficient { get; set; } = 1.1f;
    [InspectorRange(0f, 50000f)]
    [InspectorTooltip("Anti-roll bar stiffness shared with the opposite wheel on the same axle, in newtons per meter of compression difference.")]
    public float AntiRollStiffness { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public float Load { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    public float SlipFraction { get; internal set; }

    [InspectorTooltip("Motor torque around the wheel axle; set from scripts.")]
    public float MotorTorque { get; set; }
    [InspectorTooltip("Steering angle around the suspension axis in degrees; set from scripts.")]
    public float SteerAngle { get; set; }
    [InspectorTooltip("Brake torque; set from scripts.")]
    public float BrakeTorque { get; set; }

    [InspectorTooltip("When enabled, motor torque spins the wheel visually without applying forward drive force to the chassis.")]
    public bool SpinInPlace { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public Func<WheelContact, WheelForces>? ForceModel { get; set; }

    [SceneIgnore]
    [InspectorHidden]
    public bool IsGrounded { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    public Vector3 ContactPoint { get; internal set; }

    [SceneIgnore]
    [InspectorHidden]
    public Vector3 ContactNormal => _smoothedNormal;

    [SceneIgnore]
    [InspectorHidden]
    public float Compression { get; internal set; }

    private float _rollAngle;
    private float _spinAngularVelocity;
    private float _smoothedCompression;
    private Vector3 _smoothedNormal = Vector3.Up;
    internal float LastTravel { get; set; }
    internal float LastRoll { get; set; }
    internal float PreviousTravel { get; private set; }
    internal float PreviousRoll { get; private set; }
    internal float PreviousSteer { get; private set; }
    internal float LastSteer { get; private set; }
    internal float GizmoGravityMagnitude { get; set; } = 9.81f;
    internal float RenderInterpolationAlpha { get; set; } = 1f;
    internal bool HasVisual { get; set; }
    internal float SpinAngularVelocity => _spinAngularVelocity;

    internal WheelColliderRollbackState CaptureRollbackState() => new(
        LocalAnchor,
        Radius,
        Width,
        PhysicsLayer,
        SuspensionDistance,
        VisualCompressionLimit,
        Frequency,
        DampingRatio,
        LateralGrip,
        ForwardGrip,
        MaxSuspensionForce,
        MaxLateralAcceleration,
        FrictionCoefficient,
        AntiRollStiffness,
        Load,
        SlipFraction,
        MotorTorque,
        SteerAngle,
        BrakeTorque,
        SpinInPlace,
        IsGrounded,
        ContactPoint,
        Compression,
        _rollAngle,
        _spinAngularVelocity,
        _smoothedCompression,
        _smoothedNormal,
        LastTravel,
        LastRoll,
        PreviousTravel,
        PreviousRoll,
        PreviousSteer,
        LastSteer,
        GizmoGravityMagnitude,
        RenderInterpolationAlpha,
        HasVisual);

    internal void RestoreRollbackState(WheelColliderRollbackState state)
    {
        LocalAnchor = state.LocalAnchor;
        Radius = state.Radius;
        Width = state.Width;
        PhysicsLayer = state.PhysicsLayer;
        SuspensionDistance = state.SuspensionDistance;
        VisualCompressionLimit = state.VisualCompressionLimit;
        Frequency = state.Frequency;
        DampingRatio = state.DampingRatio;
        LateralGrip = state.LateralGrip;
        ForwardGrip = state.ForwardGrip;
        MaxSuspensionForce = state.MaxSuspensionForce;
        MaxLateralAcceleration = state.MaxLateralAcceleration;
        FrictionCoefficient = state.FrictionCoefficient;
        AntiRollStiffness = state.AntiRollStiffness;
        Load = state.Load;
        SlipFraction = state.SlipFraction;
        MotorTorque = state.MotorTorque;
        SteerAngle = state.SteerAngle;
        BrakeTorque = state.BrakeTorque;
        SpinInPlace = state.SpinInPlace;
        IsGrounded = state.IsGrounded;
        ContactPoint = state.ContactPoint;
        Compression = state.Compression;
        _rollAngle = state.RollAngle;
        _spinAngularVelocity = state.SpinAngularVelocity;
        _smoothedCompression = state.SmoothedCompression;
        _smoothedNormal = state.SmoothedNormal;
        LastTravel = state.LastTravel;
        LastRoll = state.LastRoll;
        PreviousTravel = state.PreviousTravel;
        PreviousRoll = state.PreviousRoll;
        PreviousSteer = state.PreviousSteer;
        LastSteer = state.LastSteer;
        GizmoGravityMagnitude = state.GizmoGravityMagnitude;
        RenderInterpolationAlpha = state.RenderInterpolationAlpha;
        HasVisual = state.HasVisual;
    }

    public bool TryGetNetworkVisualState(out WheelVisualState state)
    {
        state = new WheelVisualState(LastTravel, LastRoll, LastSteer);
        return HasVisual;
    }

    public void ApplyNetworkVisualState(WheelVisualState state)
    {
        var chassis = ResolveChassis().Transform;
        chassis.RenderWorldMatrix.Decompose(out _, out Quaternion rotation, out Vector3 position);
        Vector3 up = rotation.Rotate(Vector3.Up);
        Vector3 anchor = SuspensionTopWorld(position, rotation, LocalAnchor, SuspensionDistance, Frequency, GizmoGravityMagnitude);
        UpdateVisualOnly(Transform, rotation, anchor, -up, state.Travel, up, rotation.Rotate(Vector3.Forward),
            state.SteeringDegrees * MathUtil.DegToRad, state.Roll, renderOnly: true);
    }

    internal GameObject ResolveChassis()
    {
        for (GameObject? current = Owner; current is not null; current = current.Parent)
            if (current.GetComponent<Rigidbody>() is not null)
                return current;
        return Owner.Parent ?? Owner;
    }

    private void RecordVisual(float travel, bool advancePrevious)
    {
        if (advancePrevious)
        {
            PreviousTravel = HasVisual ? LastTravel : travel;
            PreviousRoll = HasVisual ? LastRoll : _rollAngle;
            PreviousSteer = HasVisual ? LastSteer : SteerAngle;
        }
        LastTravel = travel;
        LastRoll = _rollAngle;
        LastSteer = SteerAngle;
        HasVisual = true;
    }

    private const float TireComplianceRate = 60f;
    private const float MaxDampingForce = 4500f;
    private const float NormalSmoothingRate = 45f;
    private const float MinSupportNormal = 0.35f;
    private const float WheelSpinInertia = 4.5f;
    private const float MaxWheelSpinSpeed = 220f;
    private const float RollingResistanceTorque = 4f;
    private const float AirborneSpinDrag = 0.08f;
    private const float ProbeMargin = 0.05f;

    internal static float ComputeNeutralTravel(float suspensionDistance, float frequency, float gravityMagnitude)
    {
        if (frequency <= MathUtil.Epsilon)
            return 0f;
        float restCompression = gravityMagnitude / (4f * MathF.PI * MathF.PI * frequency * frequency);
        return MathUtil.Clamp(suspensionDistance - restCompression, 0f, suspensionDistance);
    }

    internal static float ConstrainVisualTravel(float travel, Vector3 anchor, Vector3 up, float radius, Vector3 normal, Vector3 contact)
    {
        float supportedTravel = Vector3.Dot(anchor - (contact + normal * radius), up);
        return MathF.Min(travel, supportedTravel);
    }

    internal static float IntegrateWheelSpin(float angularVelocity, float motorTorque, float brakeTorque, bool airborne, float deltaTime)
    {
        float next = angularVelocity + (motorTorque / WheelSpinInertia) * deltaTime;
        if (brakeTorque > 0f)
        {
            next = MathUtil.MoveTowards(next, 0f, (brakeTorque / WheelSpinInertia) * deltaTime);
        }
        else if (MathF.Abs(motorTorque) <= MathUtil.Epsilon)
        {
            float resistance = RollingResistanceTorque + (airborne ? MathF.Abs(angularVelocity) * WheelSpinInertia * AirborneSpinDrag : 0f);
            next = MathUtil.MoveTowards(next, 0f, (resistance / WheelSpinInertia) * deltaTime);
        }
        return MathUtil.Clamp(next, -MaxWheelSpinSpeed, MaxWheelSpinSpeed);
    }

    internal static Vector3 SuspensionTopWorld(
        Vector3 chassisPosition,
        Quaternion chassisRotation,
        Vector3 localAnchor,
        float suspensionDistance,
        float frequency,
        float gravityMagnitude)
    {
        Vector3 up = chassisRotation.Rotate(Vector3.Up);
        return chassisPosition + chassisRotation.Rotate(localAnchor) + up * ComputeNeutralTravel(suspensionDistance, frequency, gravityMagnitude);
    }

    internal static SuspensionProbeState ProbeSupport(
        PhysicsWorld world,
        BodyHandle? ignore,
        Vector3 anchor,
        Vector3 up,
        float suspensionDistance,
        float radius,
        out float travel,
        out Vector3 normal,
        out Vector3 contact)
    {
        travel = suspensionDistance;
        normal = up;
        contact = Vector3.Zero;
        Vector3 down = -up;
        float raise = radius * 0.5f;
        Vector3 start = anchor + up * raise;
        float maximumDistance = suspensionDistance + raise + radius;
        if (!world.SweepSphereForSupport(start, down, maximumDistance, radius, up, MinSupportNormal, out PhysicsSweepHit sweep, ignore))
            return SuspensionProbeState.Airborne;
        if (sweep.StartedIntersecting)
            return ProbeFallback(world, ignore, start, down, maximumDistance, anchor, up, suspensionDistance, radius, out travel, out normal, out contact);
        if (Vector3.Dot(sweep.Normal, up) < MinSupportNormal)
            return SuspensionProbeState.Blocked;
        float rawTravel = Vector3.Dot(anchor - (sweep.Position + sweep.Normal * radius), up);
        if (rawTravel > suspensionDistance + ProbeMargin)
            return SuspensionProbeState.Airborne;
        travel = MathUtil.Clamp(rawTravel, 0f, suspensionDistance);
        normal = sweep.Normal;
        contact = sweep.Position;
        return SuspensionProbeState.Supported;
    }

    private static SuspensionProbeState ProbeFallback(
        PhysicsWorld world,
        BodyHandle? ignore,
        Vector3 start,
        Vector3 down,
        float maximumDistance,
        Vector3 anchor,
        Vector3 up,
        float suspensionDistance,
        float radius,
        out float travel,
        out Vector3 normal,
        out Vector3 contact)
    {
        travel = suspensionDistance;
        normal = up;
        contact = Vector3.Zero;
        if (TrySmallSweep(world, ignore, start, down, maximumDistance, anchor, up, suspensionDistance, radius, out travel, out normal, out contact))
            return SuspensionProbeState.Supported;
        Vector3 higherStart = anchor + up * (radius * 1.5f);
        if (TrySmallSweep(world, ignore, higherStart, down, maximumDistance + radius, anchor, up, suspensionDistance, radius, out travel, out normal, out contact))
            return SuspensionProbeState.Supported;
        return SuspensionProbeState.Blocked;
    }

    private static bool TrySmallSweep(
        PhysicsWorld world,
        BodyHandle? ignore,
        Vector3 start,
        Vector3 down,
        float maximumDistance,
        Vector3 anchor,
        Vector3 up,
        float suspensionDistance,
        float radius,
        out float travel,
        out Vector3 normal,
        out Vector3 contact)
    {
        travel = suspensionDistance;
        normal = up;
        contact = Vector3.Zero;
        if (!world.SweepSphereForSupport(start, down, maximumDistance, radius * 0.5f, up, MinSupportNormal, out PhysicsSweepHit sweep, ignore))
            return false;
        if (sweep.StartedIntersecting || Vector3.Dot(sweep.Normal, up) < MinSupportNormal)
            return false;
        float rawTravel = Vector3.Dot(anchor - (sweep.Position + sweep.Normal * radius), up);
        if (rawTravel > suspensionDistance + ProbeMargin)
            return false;
        travel = MathUtil.Clamp(rawTravel, 0f, suspensionDistance);
        normal = sweep.Normal;
        contact = sweep.Position;
        return true;
    }

    internal (Vector3 Top, Vector3 Center, Vector3 End, Quaternion Rotation) GizmoGeometry()
    {
        Transform chassis = ResolveChassis().Transform;
        Matrix4x4 matrix = chassis.GetInterpolatedWorldMatrix(RenderInterpolationAlpha);
        matrix.Decompose(out _, out Quaternion rotation, out Vector3 position);
        Vector3 top = SuspensionTopWorld(position, rotation, LocalAnchor, SuspensionDistance, Frequency, GizmoGravityMagnitude);
        Vector3 down = -rotation.Rotate(Vector3.Up);
        float travel = ComputeNeutralTravel(SuspensionDistance, Frequency, GizmoGravityMagnitude);
        Vector3 center = top + down * travel;
        Quaternion axle = Quaternion.FromAxisAngle(rotation.Rotate(Vector3.Up), -SteerAngle * MathUtil.DegToRad)
            * rotation * Quaternion.FromAxisAngle(Vector3.Backward, -MathF.PI * 0.5f);
        if (HasVisual)
        {
            Transform.RenderWorldMatrix.Decompose(out _, out axle, out center);
        }
        return (top, center, top + down * SuspensionDistance, axle);
    }

    public override void OnDrawGizmos()
    {
        (Vector3 top, Vector3 center, Vector3 end, Quaternion axle) = GizmoGeometry();
        Vector3 axleDirection = axle.Rotate(Vector3.Up);
        Vector4 cylinderColor = new(1f, 0.6f, 0.2f, 1f);
        Vector4 travelColor = new(1f, 0.95f, 0.3f, 1f);
        DebugDraw.DrawWireCylinder(center, axle, Radius, MathF.Max(Width, 0.05f), cylinderColor);
        DebugDraw.DrawLine(top, end, travelColor);
        float markerHalf = MathF.Max(Width * 0.5f, 0.05f);
        DebugDraw.DrawLine(top - axleDirection * markerHalf, top + axleDirection * markerHalf, travelColor);
        DebugDraw.DrawLine(end - axleDirection * markerHalf, end + axleDirection * markerHalf, travelColor);
    }

    internal void Apply(
        PhysicsWorld world,
        BodyHandle chassisBody,
        Transform chassisTransform,
        Transform wheelTransform,
        float sprungMass,
        float deltaTime,
        bool advanceVisual = true)
    {
        IsGrounded = false;
        Compression = 0f;
        Load = 0f;
        SlipFraction = 0f;
        Quaternion chassisRotation = chassisTransform.Rotation;
        Vector3 chassisPosition = chassisTransform.Position;
        Vector3 up = chassisRotation.Rotate(Vector3.Up);
        Vector3 forward = chassisRotation.Rotate(Vector3.Forward);
        Vector3 anchor = SuspensionTopWorld(chassisPosition, chassisRotation, LocalAnchor, SuspensionDistance, Frequency, MathF.Abs(world.Gravity.Y));
        Vector3 down = -up;
        Quaternion steerRotation = Quaternion.FromAxisAngle(up, -SteerAngle * MathF.PI / 180f);
        Vector3 steeredForward = steerRotation.Rotate(forward);

        Vector3 velocityAtAnchor = world.GetBodyVelocityAtPoint(chassisBody, anchor);
        float springStrength = sprungMass * 4f * MathF.PI * MathF.PI * Frequency * Frequency;
        float damping = 2f * DampingRatio * MathF.Sqrt(springStrength * sprungMass);

        SuspensionProbeState state = ProbeSupport(world, chassisBody, anchor, up, SuspensionDistance, Radius, out float travel, out Vector3 surfaceNormal, out Vector3 contact);
        if (ForceModel is { } model)
        {
            bool grounded = state == SuspensionProbeState.Supported;
            Vector3 modelNormal = grounded ? surfaceNormal : up;
            Vector3 modelForward = steeredForward - modelNormal * Vector3.Dot(steeredForward, modelNormal);
            modelForward = modelForward.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon ? modelForward.Normalized : steeredForward;
            Vector3 modelLateral = Vector3.Cross(modelNormal, modelForward).Normalized;
            Vector3 point = grounded ? contact : anchor + down * SuspensionDistance;
            WheelForces result = model(new WheelContact(this, grounded, deltaTime, sprungMass, world.Gravity,
                anchor, up, point, modelNormal, modelForward, modelLateral, velocityAtAnchor,
                world.GetBodyVelocityAtPoint(chassisBody, point), grounded ? SuspensionDistance - travel : 0f, _spinAngularVelocity));
            IsGrounded = grounded;
            Compression = grounded ? SuspensionDistance - travel : 0f;
            ContactPoint = grounded ? point : Vector3.Zero;
            _smoothedNormal = modelNormal;
            Load = grounded ? MathF.Max(result.Load, 0f) : 0f;
            SlipFraction = MathUtil.Clamp(result.SlipFraction, 0f, 1f);
            _spinAngularVelocity = result.AngularVelocity;
            _rollAngle -= _spinAngularVelocity * deltaTime;
            if (grounded)
            {
                world.ApplyImpulseAtPoint(chassisBody, result.SuspensionForce * deltaTime, result.SuspensionPoint ?? anchor);
                world.ApplyImpulseAtPoint(chassisBody, result.TireForce * deltaTime, result.TirePoint ?? point);
            }
            RecordVisual(travel, advanceVisual);
            UpdateVisual(wheelTransform, chassisRotation, anchor, down, travel, up, steerRotation, LastRoll);
            return;
        }
        if (state == SuspensionProbeState.Airborne)
        {
            _spinAngularVelocity = IntegrateWheelSpin(_spinAngularVelocity, MotorTorque, BrakeTorque, airborne: true, deltaTime);
            _rollAngle -= _spinAngularVelocity * deltaTime;
            if (MathF.Abs(_spinAngularVelocity) > 1f)
                SlipFraction = 1f;
            _smoothedCompression = MathUtil.Lerp(_smoothedCompression, 0f, MathUtil.Clamp(deltaTime * TireComplianceRate, 0f, 1f));
            float travelVisual = SuspensionDistance - _smoothedCompression;
            RecordVisual(travelVisual, advanceVisual);
            UpdateVisual(wheelTransform, chassisRotation, anchor, down, travelVisual, up, steerRotation, LastRoll);
            return;
        }

        IsGrounded = true;
        if (state == SuspensionProbeState.Blocked)
        {
            Compression = SuspensionDistance - _smoothedCompression;
        }
        else
        {
            float compression = SuspensionDistance - travel;
            Compression = compression;
            ContactPoint = contact;
            Vector3 rawNormal = surfaceNormal;
            Vector3 normal = Vector3.Lerp(_smoothedNormal, rawNormal, MathUtil.Clamp(deltaTime * NormalSmoothingRate, 0f, 1f));
            normal = normal.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon ? normal.Normalized : rawNormal;
            _smoothedNormal = normal;
            _smoothedCompression = MathUtil.Lerp(_smoothedCompression, compression, MathUtil.Clamp(deltaTime * TireComplianceRate, 0f, 1f));
        }

        Vector3 dampingNormal = state == SuspensionProbeState.Supported ? surfaceNormal : up;
        float compressionVelocity = -Vector3.Dot(velocityAtAnchor, dampingNormal) / MathF.Max(Vector3.Dot(up, dampingNormal), MinSupportNormal);
        float reboundLimit = MathF.Max(MaxDampingForce, sprungMass * MathF.Abs(world.Gravity.Y) * 1.5f);
        float dampingForce = MathUtil.Clamp(compressionVelocity * damping, -reboundLimit, MaxDampingForce);
        float force = MathUtil.Clamp(_smoothedCompression * springStrength + dampingForce, 0f, MaxSuspensionForce);
        world.ApplyImpulseAtPoint(chassisBody, up * force * deltaTime, anchor);

        Vector3 planeForward = steeredForward - _smoothedNormal * Vector3.Dot(steeredForward, _smoothedNormal);
        planeForward = planeForward.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon ? planeForward.Normalized : steeredForward;
        Vector3 lateral = Vector3.Cross(_smoothedNormal, planeForward);
        lateral = lateral.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon ? lateral.Normalized : Vector3.Up;
        Vector3 velocityAtContact = world.GetBodyVelocityAtPoint(chassisBody, anchor);
        float forwardSpeed = Vector3.Dot(velocityAtContact, planeForward);
        float lateralSpeed = Vector3.Dot(velocityAtContact, lateral);

        float load = MathF.Max(force, 0f);
        Load = load;
        float driveImpulse = SpinInPlace
            ? 0f
            : MotorTorque / MathF.Max(Radius, MathUtil.Epsilon) * deltaTime * ForwardGrip;
        float brakeImpulse = MathF.Min(
            MathF.Min(BrakeTorque / MathF.Max(Radius, MathUtil.Epsilon) * deltaTime, sprungMass * MathF.Abs(world.Gravity.Y) * deltaTime),
            MathF.Abs(forwardSpeed) * sprungMass);
        float forwardImpulse = driveImpulse - MathF.Sign(forwardSpeed) * brakeImpulse;
        float lateralImpulse = -lateralSpeed * load * MathUtil.Clamp(LateralGrip, 0f, 2f) * deltaTime;
        float maxTireImpulse = FrictionCoefficient * load * deltaTime;
        float demandedImpulse = MathF.Sqrt(forwardImpulse * forwardImpulse + lateralImpulse * lateralImpulse);
        if (demandedImpulse > maxTireImpulse && demandedImpulse > MathUtil.Epsilon)
        {
            float tractionScale = maxTireImpulse / demandedImpulse;
            forwardImpulse *= tractionScale;
            lateralImpulse *= tractionScale;
            SlipFraction = 1f - tractionScale;
        }
        else
        {
            SlipFraction = 0f;
        }
        float maxLateralImpulse = sprungMass * MaxLateralAcceleration * deltaTime;
        lateralImpulse = MathUtil.Clamp(lateralImpulse, -maxLateralImpulse, maxLateralImpulse);
        world.ApplyImpulseAtPoint(chassisBody, planeForward * forwardImpulse + lateral * lateralImpulse, anchor);

        if (SpinInPlace)
        {
            _spinAngularVelocity = IntegrateWheelSpin(_spinAngularVelocity, MotorTorque, BrakeTorque, airborne: false, deltaTime);
            _rollAngle -= _spinAngularVelocity * deltaTime;
            if (MathF.Abs(_spinAngularVelocity) > 1f)
                SlipFraction = 1f;
        }
        else
        {
            _spinAngularVelocity = forwardSpeed / MathF.Max(Radius, MathUtil.Epsilon);
            _rollAngle -= _spinAngularVelocity * deltaTime;
        }
        float groundedTravel = SuspensionDistance - _smoothedCompression;
        RecordVisual(groundedTravel, advanceVisual);
        UpdateVisual(wheelTransform, chassisRotation, anchor, down, groundedTravel, up, steerRotation, LastRoll);
    }

    private void UpdateVisual(
        Transform wheelTransform,
        Quaternion chassisRotation,
        Vector3 anchor,
        Vector3 down,
        float travel,
        Vector3 up,
        Quaternion steerRotation,
        float rollAngle)
    {
        UpdateVisualOnly(wheelTransform, chassisRotation, anchor, down, travel, up, chassisRotation.Rotate(Vector3.Forward), SteerAngle * MathF.PI / 180f, rollAngle);
    }

    internal void UpdateVisualOnly(
        Transform wheelTransform,
        Quaternion chassisRotation,
        Vector3 anchor,
        Vector3 down,
        float travel,
        Vector3 up,
        Vector3 forward,
        float steerAngle,
        float rollAngle,
        bool renderOnly = false)
    {
        Quaternion steer = Quaternion.FromAxisAngle(up, -steerAngle);
        Quaternion tilt = Quaternion.FromAxisAngle(Vector3.Backward, -MathF.PI * 0.5f);
        Quaternion roll = Quaternion.FromAxisAngle(Vector3.Up, rollAngle);
        Vector3 position = anchor + down * travel;
        Quaternion rotation = steer * chassisRotation * tilt * roll;
        if (!renderOnly)
        {
            wheelTransform.Position = position;
            wheelTransform.Rotation = rotation;
        }
        wheelTransform.SetRelativeRenderPose(position, rotation);
        if (!BrakeVisualTransform.IsEmpty && !VisualWheelTransform.IsEmpty
            && BrakeVisualTransform.Resolve(wheelTransform.Owner.Scene)?.Transform is { } brakeTransform
            && VisualWheelTransform.Resolve(wheelTransform.Owner.Scene)?.Transform is { } visualTransform)
        {
            if (!renderOnly)
            {
                Vector3 pivotOffset = (steer * chassisRotation * tilt).Rotate(visualTransform.LocalPosition);
                brakeTransform.Position = position + pivotOffset;
                brakeTransform.Rotation = steer * chassisRotation * tilt * visualTransform.LocalRotation;
            }
            Vector3 renderOffset = (steer * chassisRotation * tilt).Rotate(visualTransform.LocalPosition);
            brakeTransform.SetRelativeRenderPose(position + renderOffset, steer * chassisRotation * tilt * visualTransform.LocalRotation);
        }
    }
}
