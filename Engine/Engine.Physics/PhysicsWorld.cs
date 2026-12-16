using System.Buffers.Binary;
using System.Security.Cryptography;
using Engine.Mathematics;
using Engine.Scene;
using RecursiveAI.OneMath;
using RecursiveAI.OnePhysics;
using RecursiveAI.OnePhysics.Physics3D;

namespace Engine.Physics;

public enum RigidBodyKind
{
    Static,
    Dynamic,
    Kinematic,
}

public readonly record struct PhysicsRayHit(float Distance, Vector3 Normal);
public readonly record struct PhysicsSweepHit(float Distance, Vector3 Normal, Vector3 Position, bool StartedIntersecting = false);

public sealed partial class PhysicsWorld : IDisposable
{
    private readonly Dictionary<Body, PhysicsBodyState> _states = [];
    private readonly long[] _masks = Enumerable.Repeat(-1L, PhysicsLayers.MaxLayers).ToArray();
    private bool _disposed;

    private readonly PhysicsWorld3D _simulation;
    public SimulationAccess Simulation { get; }
    private byte[] _topology = new byte[32];
    private long _nextRegistration;
    private readonly Dictionary<Body, long> _registrations = [];

    private void RecordTopology(Action<BinaryWriter> write)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(_topology);
        write(writer);
        _topology = SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    private void RegisterBody(Body body, BodyType type, IReadOnlyList<PhysicsColliderSpec> colliders)
    {
        _registrations.Add(body, ++_nextRegistration);
        RecordTopology(writer =>
        {
            writer.Write((int)type);
            writer.Write(colliders.Count);
            foreach (var spec in colliders)
            {
                writer.Write((int)spec.Kind);
                WriteVector(spec.Center);
                WriteVector(spec.Size);
                writer.Write(spec.Rotation.X);
                writer.Write(spec.Rotation.Y);
                writer.Write(spec.Rotation.Z);
                writer.Write(spec.Rotation.W);
                writer.Write(spec.Radius);
                writer.Write(spec.Length);
                writer.Write(spec.WeightScale);
                writer.Write(spec.Layer);
                writer.Write(spec.Convex);
                writer.Write(spec.SuspensionWheel);
                writer.Write(spec.MeshKey ?? string.Empty);
                writer.Write(spec.Mesh is not null);
                if (spec.Mesh is { } mesh)
                {
                    writer.Write(mesh.Vertices.Length);
                    foreach (var vertex in mesh.Vertices) WriteVector(vertex);
                    writer.Write(mesh.Indices.Length);
                    foreach (var index in mesh.Indices) writer.Write(index);
                }
            }

            void WriteVector(Vector3 value)
            {
                writer.Write(value.X);
                writer.Write(value.Y);
                writer.Write(value.Z);
            }
        });
    }

    internal sealed record LocalState(byte[] Topology, int Joints, byte[] Payload);

    internal LocalState CaptureLocal() => new(_topology, _simulation.JointCount, _simulation.Snapshot());

    internal void RestoreLocal(LocalState state)
    {
        if (!ReferenceEquals(_topology, state.Topology) || _simulation.JointCount != state.Joints)
            throw new InvalidOperationException("Physics world topology changed after local capture.");
        _simulation.Restore(state.Payload);
        RefreshCollisionEdges();
    }

    public sealed class SimulationAccess
    {
        private readonly PhysicsWorld _world;
        internal SimulationAccess(PhysicsWorld world) => _world = world;
        public int JointCount => _world._simulation.JointCount;
        public ulong ComputeHash() => _world._simulation.ComputeHash();

        public byte[] Snapshot()
        {
            var raw = _world._simulation.Snapshot();
            var data = new byte[checked(72 + raw.Length)];
            "EPW1"u8.CopyTo(data);
            _world._topology.CopyTo(data, 4);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(36), JointCount);
            raw.CopyTo(data, 40);
            SHA256.HashData(data.AsSpan(0, data.Length - 32), data.AsSpan(data.Length - 32));
            return data;
        }

        public void Restore(ReadOnlySpan<byte> data)
        {
            if (data.Length <= 72 || !data.StartsWith("EPW1"u8)
                || !data.Slice(4, 32).SequenceEqual(_world._topology)
                || BinaryPrimitives.ReadInt32LittleEndian(data[36..]) != JointCount
                || !SHA256.HashData(data[..^32]).AsSpan().SequenceEqual(data[^32..]))
                throw new InvalidDataException("Invalid physics snapshot or incompatible world topology.");
            _world._simulation.Restore(data[40..^32].ToArray());
            _world.RefreshCollisionEdges();
        }
    }
    public int StaticCount { get; private set; }
    public int BodyCount => _states.Count - StaticCount;
    public Vector3 Gravity
    {
        get => V(_simulation.Options.Gravity);
        set => _simulation.Options.Gravity = F(value);
    }

    public PhysicsWorld(Vector3 gravity)
    {
        Simulation = new(this);
        _simulation = new(new WorldOptions3D { Gravity = F(gravity) });
    }

    private static Vector3F F(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3D D(Vector3 v) => new(v.X, v.Y, v.Z);
    private static QuaternionF Q(Quaternion v) => new(v.X, v.Y, v.Z, v.W);
    private static Vector3 V(Vector3F v) => new(v.X, v.Y, v.Z);
    private static Vector3 V(Vector3D v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Quaternion R(QuaternionF v) => new(v.X, v.Y, v.Z, v.W);

    public Body AddDynamic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders, float mass) =>
        AddDynamic(position, rotation, colliders, mass, out _);

    public Body AddDynamic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders, float mass, out Vector3 centerOfMassOffset)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(mass);
        var body = Create(BodyType.Dynamic, position, rotation, colliders, mass);
        centerOfMassOffset = V(body.CenterOfMass);
        return body;
    }

    public Body AddKinematic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders) =>
        Create(BodyType.Kinematic, position, rotation, colliders, 0);

    public Body AddStatic(Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders) =>
        Create(BodyType.Static, position, rotation, colliders, 0);

    private Body Create(BodyType type, Vector3 position, Quaternion rotation, IReadOnlyList<PhysicsColliderSpec> colliders, float mass)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfZero(colliders.Count);
        var body = _simulation.CreateBody(type, D(position), Q(rotation));
        try
        {
            foreach (var spec in colliders)
            {
                ShapeDef def = new()
                {
                    LocalPosition = F(spec.Center), LocalRotation = Q(spec.Rotation),
                    Layer = Math.Clamp(spec.Layer, 0, 31), Friction = 0.7f,
                    Density = MathF.Max(spec.WeightScale, MathUtil.Epsilon)
                };
                float radius = MathF.Max(spec.Radius, MathUtil.Epsilon);
                Shape shape;
                Vector3F[]? hullPoints = null;
                switch (spec.Kind)
                {
                    case PhysicsColliderKind.Sphere:
                        shape = _simulation.CreateSphere(body, radius, def);
                        break;
                    case PhysicsColliderKind.Capsule:
                        radius = MathF.Min(radius, spec.Size.Y * 0.5f);
                        float half = spec.Size.Y * 0.5f - radius;
                        shape = half > 0 ? _simulation.CreateCapsule(body, half, radius, def) : _simulation.CreateSphere(body, radius, def);
                        break;
                    case PhysicsColliderKind.Cylinder:
                        shape = _simulation.CreateCylinder(body, spec.Length * 0.5f, radius, def: def);
                        break;
                    case PhysicsColliderKind.Mesh:
                        var mesh = spec.Mesh ?? throw new ArgumentException("Missing collider mesh.");
                        if (spec.Convex || type != BodyType.Static)
                        {
                            hullPoints = ConvexHullPreview.HullPoints(mesh, spec.Size);
                            shape = _simulation.CreateConvexHull(body, hullPoints, def: def);
                        }
                        else
                        {
                            var vertices = Array.ConvertAll(mesh.Vertices, v => F(v * spec.Size));
                            shape = _simulation.CreateMesh(body, vertices, Array.ConvertAll(mesh.Indices, i => checked((int)i)), def);
                        }
                        break;
                    default:
                        shape = _simulation.CreateBox(body, F(spec.Size), def: def);
                        break;
                }
                RegisterCollisionShape(shape, spec, hullPoints);
            }
            if (type == BodyType.Dynamic)
                SetBodyMass(body, mass);
            RegisterBody(body, type, colliders);
            _states.Add(body, new(body, colliders.Count > 1));
            if (type == BodyType.Static) StaticCount++;
            return body;
        }
        catch
        {
            RemoveCollisionShapes(body);
            body.Destroy();
            throw;
        }
    }

    public void RemoveBody(Body body)
    {
        if (!_states.Remove(body)) return;
        _registrations.Remove(body, out long registration);
        RecordTopology(writer =>
        {
            writer.Write(-1);
            writer.Write(registration);
        });
        if (body.IsStatic) StaticCount--;
        RemoveCollisionShapes(body);
        body.Destroy();
    }

    public void RemoveStatic(Body body) => RemoveBody(body);
    public void SetStaticPose(Body body, Vector3 position, Quaternion rotation)
    {
        body.SetTransform(D(position), Q(rotation));
        RefreshCollisionEdges(body);
    }

    public void SetLayerMask(int layer, long mask)
    {
        if ((uint)layer >= _masks.Length || _masks[layer] == mask) return;
        _masks[layer] = mask;
        for (int i = 0; i < _masks.Length; i++)
            _simulation.SetLayerCollision(layer, i, (mask & (1L << i)) != 0 && (_masks[i] & (1L << layer)) != 0);
    }

    public void SetBodyLayer(Body body, int layer)
    {
        if (!_states[body].Compound && body.Layer != layer)
            body.Layer = layer;
    }

    public void SetStaticLayer(Body body, int layer) => SetBodyLayer(body, layer);

    public void SetStaticCollisionEnabled(Body body, bool enabled)
    {
        var state = _states[body];
        if (state.DetectCollisions == enabled) return;
        foreach (var shape in body.GetShapes())
        {
            var s = shape;
            s.MaskBits = enabled ? uint.MaxValue : 0;
        }
        state.DetectCollisions = enabled;
    }

    public void SetBodyPose(Body body, Vector3 position, Quaternion rotation)
    {
        SetBodyPosePreservingVelocity(body, position, rotation);
        SetBodyVelocity(body, default, default);
    }

    public void SetBodyPosePreservingVelocity(Body body, Vector3 position, Quaternion rotation)
    {
        body.SetTransform(D(position - rotation.Rotate(V(body.CenterOfMass))), Q(rotation));
        if (body.IsStatic)
            RefreshCollisionEdges(body);
        body.Wake();
    }

    public void SetBodyAwake(Body body, bool awake)
    {
        if (awake) body.Wake();
        else body.Sleep();
    }

    public bool IsBodyAwake(Body body) => body.IsAwake;
    public Vector3 GetBodyPosition(Body body) => V(body.WorldCenterOfMass);
    public Quaternion GetBodyRotation(Body body) => R(body.Rotation);
    public Vector3 GetBodyLinearVelocity(Body body) => V(body.LinearVelocity);
    public Vector3 GetBodyAngularVelocity(Body body) => V(body.AngularVelocity);
    public Vector3 GetBodyVelocityAtPoint(Body body, Vector3 point) =>
        V(body.LinearVelocity) + Vector3.Cross(V(body.AngularVelocity), point - GetBodyPosition(body));

    public void SetBodyPosition(Body body, Vector3 position) => SetBodyPose(body, position, R(body.Rotation));
    public void SetBodyRotation(Body body, Quaternion rotation) => SetBodyPose(body, GetBodyPosition(body), rotation);
    public void SetBodyVelocity(Body body, Vector3 linearVelocity) => SetBodyVelocity(body, linearVelocity, V(body.AngularVelocity));

    public void SetBodyVelocity(Body body, Vector3 linearVelocity, Vector3 angularVelocity)
    {
        var state = _states[body];
        body.LinearVelocity = F(state.FilterLinear(linearVelocity));
        body.AngularVelocity = F(state.FilterAngularWorld(angularVelocity, R(body.Rotation)));
    }

    public void ApplyImpulse(Body body, Vector3 impulse) => body.ApplyImpulse(F(impulse));
    public void ApplyImpulseAtPoint(Body body, Vector3 impulse, Vector3 point) => body.ApplyImpulseAt(F(impulse), D(point));
    public void ApplyAngularImpulse(Body body, Vector3 impulse) => body.ApplyAngularImpulse(F(impulse));
    public float GetBodyMass(Body body) => body.IsKinematic ? 0f : body.Mass;
    public RigidbodySettings GetBodySettings(Body body) => _states[body].Settings;

    public void ConfigureBody(Body body, RigidbodySettings settings, bool force = false)
    {
        settings.Validate();
        var state = _states[body];
        if (!force && settings == state.Settings) return;
        state.Settings = settings;
        SetStaticCollisionEnabled(body, settings.DetectCollisions);
        if (!body.IsKinematic)
        {
            body.IsBullet = settings.CollisionDetection == RigidbodyCollisionDetection.Continuous;
            body.Constraints = (RecursiveAI.OnePhysics.RigidbodyConstraints)settings.Constraints;
        }
    }

    public void SetBodyMass(Body body, float mass)
    {
        if (!float.IsFinite(mass) || mass <= 0f) throw new ArgumentOutOfRangeException(nameof(mass));
        if (body.IsKinematic) return;
        var axes = RecursiveAI.OneMath.Physics.InertiaF.PrincipalAxes(body.Inertia);
        body.SetInertia(axes.Moments * (mass / body.Mass), axes.Orientation);
        body.SetMass(mass);
    }

    public void Step(float deltaTime)
    {
        Step(deltaTime, null);
    }

    internal void Step(float deltaTime, Action<float>? applySuspension)
    {
        if (!float.IsFinite(deltaTime) || deltaTime <= 0f) throw new ArgumentOutOfRangeException(nameof(deltaTime));
        foreach (var (body, state) in _states)
        {
            if (body.Type != BodyType.Dynamic || !body.IsAwake) continue;
            var settings = state.Settings;
            var linear = V(body.LinearVelocity);
            if (!settings.UseGravity) body.ApplyForce(F(-Gravity * body.Mass));
            if (settings.LinearDamping > 0)
                body.SetLinearVelocity(F(linear / (1 + settings.LinearDamping * deltaTime)));
            if (settings.AngularDamping > 0)
                body.SetAngularVelocity(F(V(body.AngularVelocity) / (1 + settings.AngularDamping * deltaTime)));
        }
        applySuspension?.Invoke(deltaTime);
        _stepDuration = deltaTime;
        _simulation.Step(deltaTime);
    }

    private QueryFilter3D Filter(Body? ignore, int mask, bool includeDynamic) => new()
    {
        LayerMask = (uint)mask,
        Predicate = ignore is { } body && _states.TryGetValue(body, out var state)
            ? state.QueryPredicate(includeDynamic)
            : includeDynamic ? null : static shape => shape.Body.Type != BodyType.Dynamic
    };

    public bool RayCast(Vector3 origin, Vector3 direction, float maximumDistance, out PhysicsRayHit hit, Body? ignore = null, int layerMask = -1)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0 || direction.LengthSquared <= 0 || layerMask == 0) return false;
        if (!_simulation.Raycast(D(origin), F(direction.Normalized), out var result, maximumDistance, Filter(ignore, layerMask, true))) return false;
        hit = new(result.Distance, V(result.Normal));
        return true;
    }

    public bool SweepSphere(Vector3 origin, Vector3 direction, float maximumDistance, float radius, out PhysicsSweepHit hit, Body? ignore = null, int layerMask = -1, bool includeDynamic = true) =>
        SweepCapsule(origin, Quaternion.Identity, direction, maximumDistance, radius, 0, out hit, ignore, layerMask, includeDynamic);

    public bool SweepCapsule(Vector3 origin, Quaternion rotation, Vector3 direction, float maximumDistance, float radius, float length,
        out PhysicsSweepHit hit, Body? ignore = null, int layerMask = -1, bool includeDynamic = true)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0 || radius <= 0 || direction.LengthSquared <= 0 || layerMask == 0) return false;
        var shape = length > 0 ? ConvexShape3D.Capsule(length * 0.5f, radius) : ConvexShape3D.Sphere(radius);
        if (!_simulation.ShapeCast(shape, D(origin), Q(rotation), F(direction.Normalized), out var result, maximumDistance, Filter(ignore, layerMask, includeDynamic))) return false;
        hit = new(result.Distance, V(result.Normal), V(result.Point), result.Distance <= 0);
        return true;
    }

    public bool SweepSphereForSupport(Vector3 origin, Vector3 direction, float maximumDistance, float radius, Vector3 supportDirection,
        float minimumSupportDot, out PhysicsSweepHit hit, Body? ignore = null, int layerMask = -1, bool includeDynamic = true)
    {
        hit = default;
        if (_disposed || maximumDistance <= 0 || radius <= 0 || direction.LengthSquared <= 0 || supportDirection.LengthSquared <= 0 || layerMask == 0) return false;
        var support = supportDirection.Normalized;
        var shape = ConvexShape3D.Sphere(radius);
        var filter = Filter(ignore, layerMask, includeDynamic);
        var dir = F(direction.Normalized);
        if (!_simulation.ShapeCast(shape, D(origin), QuaternionF.Identity, dir, out var result, maximumDistance, filter)) return false;
        if (Vector3.Dot(V(result.Normal), support) < minimumSupportDot)
        {
            float best = float.PositiveInfinity;
            foreach (var candidate in _simulation.ShapeCastAll(shape, D(origin), QuaternionF.Identity, dir, maximumDistance, filter))
            {
                if (candidate.Distance >= best || Vector3.Dot(V(candidate.Normal), support) < minimumSupportDot) continue;
                result = candidate;
                best = result.Distance;
            }
        }
        hit = new(result.Distance, V(result.Normal), V(result.Point), result.Distance <= 0);
        return true;
    }

    public const float LinearConstraintFrequency = 60f;
    public const float AngularConstraintFrequency = 10f;

    private readonly Dictionary<Joint, long> _jointRegistrations = [];

    private Joint[] RegisterJoint(Body a, Body b, Joint joint, [System.Runtime.CompilerServices.CallerMemberName] string kind = "")
    {
        _jointRegistrations.Add(joint, ++_nextRegistration);
        RecordTopology(writer =>
        {
            writer.Write(-2);
            writer.Write(kind);
            writer.Write(_registrations[a]);
            writer.Write(_registrations[b]);
        });
        return [joint];
    }

    public void RemoveJoint(Joint joint)
    {
        if (!_jointRegistrations.Remove(joint, out long registration)) return;
        RecordTopology(writer =>
        {
            writer.Write(-3);
            writer.Write(registration);
        });
        if (joint.IsValid) joint.Destroy();
    }

    private static JointFrame3D Frame(Body body, Vector3 point, Vector3 axis)
    {
        var inverse = R(body.Rotation).Inverse;
        return new(F(inverse.Rotate(point - V(body.Position))), Q(inverse * Quaternion.FromToRotation(Vector3.UnitX, axis)));
    }

    public Joint[] AddFixedJoint(Body a, Body b) => RegisterJoint(a, b, _simulation.AddFixed(a, b, a.Position));

    public Joint[] AddBallJoint(Body a, Body b, Vector3 anchorA, Vector3 anchorB) =>
        RegisterJoint(a, b, _simulation.CreateJoint(new PointJointDef
        {
            BodyA = a, BodyB = b, LocalFrameA = Frame(a, anchorA, Vector3.UnitX), LocalFrameB = Frame(b, anchorB, Vector3.UnitX)
        }));

    public Joint[] AddHingeJoint(Body a, Body b, Vector3 anchorA, Vector3 anchorB, Vector3 worldAxis) =>
        RegisterJoint(a, b, _simulation.CreateJoint(new HingeJointDef
        {
            BodyA = a, BodyB = b, LocalFrameA = Frame(a, anchorA, worldAxis), LocalFrameB = Frame(b, anchorB, worldAxis)
        }));

    public Joint[] AddSpringJoint(Body a, Body b, Vector3 anchorA, Vector3 anchorB, float targetDistance, float frequency, float dampingRatio) =>
        RegisterJoint(a, b, _simulation.CreateJoint(new DistanceJointDef
        {
            BodyA = a, BodyB = b, LocalFrameA = Frame(a, anchorA, Vector3.UnitX), LocalFrameB = Frame(b, anchorB, Vector3.UnitX),
            Length = targetDistance, EnableSpring = true, SpringHertz = frequency, SpringDampingRatio = dampingRatio
        }));

    public Joint[] AddCharacterJoint(Body a, Body b, Vector3 anchorA, Vector3 anchorB, Vector3 twistAxis, float swingLimitDegrees, float twistLimitDegrees)
    {
        float swing = swingLimitDegrees * (MathF.PI / 180);
        float twist = twistLimitDegrees * (MathF.PI / 180);
        return RegisterJoint(a, b, _simulation.CreateJoint(new SwingTwistJointDef
        {
            BodyA = a, BodyB = b, LocalFrameA = Frame(a, anchorA, twistAxis), LocalFrameB = Frame(b, anchorB, twistAxis),
            LowerTwist = -twist, UpperTwist = twist, SwingYHalfAngle = swing, SwingZHalfAngle = swing
        }));
    }

    public Joint[] AddLinearLimit(Body a, Body b, Vector3 worldAxis, Vector3 anchorA, Vector3 anchorB, float minimumOffset, float maximumOffset) =>
        RegisterJoint(a, b, _simulation.CreateJoint(new SixDofJointDef
        {
            BodyA = a, BodyB = b, LocalFrameA = Frame(a, anchorA, worldAxis), LocalFrameB = Frame(b, anchorB, worldAxis),
            LinearX = JointAxisMode.Limited, LinearY = JointAxisMode.Free, LinearZ = JointAxisMode.Free,
            AngularX = JointAxisMode.Free, AngularY = JointAxisMode.Free, AngularZ = JointAxisMode.Free,
            LowerLinearLimit = new(minimumOffset, 0, 0), UpperLinearLimit = new(maximumOffset, 0, 0)
        }));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var body in _states.Keys) body.Destroy();
        _states.Clear();
        _collisionShapes.Clear();
        _collisionEdges.Clear();
        _registrations.Clear();
        _jointRegistrations.Clear();
        StaticCount = 0;
    }
}
