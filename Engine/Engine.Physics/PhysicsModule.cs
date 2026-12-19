using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.Core.Networking;
using Engine.Mathematics;
using Engine.Scene;
using Engine.Physics.Networking;

namespace Engine.Physics;

internal sealed record PhysicsRollbackBodyBinding(GameObject Owner, object Registration, long Generation, bool HasBody, string ConfigKey, Rigidbody? Rigidbody, RigidBodyKind Kind, float Mass, Vector3 Position, Quaternion Rotation);
internal readonly record struct PhysicsRollbackBodyCandidate(GameObject Owner, Rigidbody? Rigidbody, RigidBodyKind Kind, string ConfigKey);
internal readonly record struct PhysicsRollbackRigidbodyState(Rigidbody Rigidbody, RigidbodySettings Settings, float Mass);
internal sealed record PhysicsRollbackJointState(PhysicsJoint Joint, string Signature, bool Active, ConstraintHandle[]? Handles, bool UseMotor, float TargetVelocity, float MotorStrength);
internal readonly record struct PhysicsRollbackForceState(ConstantForce Component, Vector3 Force, Vector3 Torque, BehaviourSpace Space, bool Enabled);

internal readonly record struct PhysicsRollbackScriptField(Script Script, object Instance, FieldInfo Field, object? Value);
internal readonly record struct PhysicsRollbackScriptParticipant(Script Script, IRollbackParticipant Instance, byte[] State);

public sealed class PhysicsRollbackSnapshot
{
    internal PhysicsModule Module { get; }
    internal Scene.Scene Scene { get; }
    internal PhysicsWorld.LocalState World { get; }
    internal Dictionary<WheelCollider, WheelColliderRollbackState> Wheels { get; }
    internal Dictionary<Component, byte[]> Components { get; }
    internal PhysicsRollbackScriptField[] ScriptFields { get; }
    internal PhysicsRollbackScriptParticipant[] ScriptParticipants { get; }
    internal PhysicsRollbackBodyBinding[] Bodies { get; }
    internal PhysicsRollbackRigidbodyState[] Rigidbodies { get; }
    internal Vector3 Gravity { get; }
    internal long[] LayerMasks { get; }
    internal PhysicsRollbackJointState[] Joints { get; }
    internal PhysicsRollbackForceState[] Forces { get; }
    internal Dictionary<CharacterController, CharacterControllerRollbackState> Characters { get; }

    internal PhysicsRollbackSnapshot(
        PhysicsModule module,
        Scene.Scene scene,
        PhysicsWorld.LocalState world,
        Dictionary<WheelCollider, WheelColliderRollbackState> wheels,
        Dictionary<Component, byte[]> components,
        PhysicsRollbackScriptField[] scriptFields,
        PhysicsRollbackScriptParticipant[] scriptParticipants,
        PhysicsRollbackBodyBinding[] bodies,
        PhysicsRollbackRigidbodyState[] rigidbodies,
        Vector3 gravity,
        long[] layerMasks,
        PhysicsRollbackJointState[] joints,
        PhysicsRollbackForceState[] forces,
        Dictionary<CharacterController, CharacterControllerRollbackState> characters)
    {
        Module = module;
        Scene = scene;
        World = world;
        Wheels = wheels;
        Components = components;
        ScriptFields = scriptFields;
        ScriptParticipants = scriptParticipants;
        Bodies = bodies;
        Rigidbodies = rigidbodies;
        Gravity = gravity;
        LayerMasks = layerMasks.ToArray();
        Joints = joints;
        Forces = forces;
        Characters = characters;
    }
}

public sealed partial class PhysicsModule : IUpdatableModule, IFixedUpdateModule, IFramePreparationModule, IFixedPreparationModule, INetworkLocalStateStore
{
    public const string LogCategory = "Physics";
    private static readonly ConditionalWeakTable<Type, FieldInfo[]> RollbackFields = new();

    private readonly Dictionary<GameObject, Registration> _bodies = [];
    private readonly HashSet<(Guid ObjectId, string Message)> _warnedBodies = [];
    private readonly Dictionary<Component, List<ConstraintHandle>> _joints = [];
    private readonly Dictionary<Component, string> _jointSignatures = [];
    private readonly List<WheelCollider> _groundedWheels = [];
    private readonly Action<float> _applyWheelColliders;
    private bool _wheelSubstep;

    public PhysicsModule() => _applyWheelColliders = ApplyWheelColliders;

    private PhysicsWorld? _world;
    private ILogger? _log;
    private Scene.Scene? _attachedScene;
    private bool _framePrepared;
    private NetworkManager[] _networkManagers = [];
    private SceneNetworkSession? _networkSession;
    private NetworkMode _networkAttemptedMode;
    private GameObject? _offlinePlayer;
    private NetworkManager? _offlineManager;

    private readonly record struct Configuration(RigidBodyKind Kind, string ConfigKey);

    private sealed class Registration(Configuration configuration)
    {
        public Configuration Configuration = configuration;
        public Rigidbody? RigidBody;
        public BodyHandle Body;
        public StaticHandle Static;
        public bool HasBody;
        public long Generation;
        public float Mass;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 CenterOfMassOffset;
        public Vector3 PreviousPosition;
        public Quaternion PreviousRotation = Quaternion.Identity;
        public Vector3 RenderPosition;
        public Quaternion RenderRotation = Quaternion.Identity;
    }

    public string Name => "Physics";
    public Vector3 Gravity { get; set; } = new(0f, -9.81f, 0f);
    public bool SimulationActive { get; set; } = true;
    public bool MeasureNetworkingTime { get; set; }
    public TimeSpan NetworkingUpdateTime { get; private set; }
    public ulong? PredictedTick => _networkSession is { Mode: NetworkMode.Client, Manager: { ClientPrediction: true, SimulationTick: > 0 } manager }
        ? (ulong)manager.SimulationTick : null;
    public int RemoteNetworkPeerCount => _networkSession?.RemotePeerCount ?? 0;
    private readonly long[] _layerMasks = Enumerable.Repeat(-1L, PhysicsLayers.MaxLayers).ToArray();
    public Func<GameObject, bool>? MeshLoadPending { get; set; }
    public Func<GameObject, PhysicsMeshData?>? MeshDataResolver { get; set; }
    public Func<AssetReference, PrefabAsset>? PlayerPrefabResolver { get; set; }
    public Action<Scene.Scene, FrameTime, Action?>? ReplayScripts { get; set; }
    private int _fixedStepOperation;
    private ulong _lastReplayTick;

    private readonly struct FixedStepOperation(PhysicsModule owner) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref owner._fixedStepOperation, 0);
    }

    private FixedStepOperation EnterFixedStep()
    {
        if (Interlocked.CompareExchange(ref _fixedStepOperation, 1, 0) != 0)
            throw new InvalidOperationException("Concurrent or nested physics steps are not supported.");
        return new FixedStepOperation(this);
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public int? NetworkPortOverride { get; set; }
    public float RenderInterpolationAlpha { get; private set; } = 1f;
    public bool IsWorldInitialized => _world is not null;

    public PhysicsWorld World => _world ?? throw new InvalidOperationException("Physics module is not initialized.");

    object INetworkLocalStateStore.Capture() => CaptureRollbackState();

    void INetworkLocalStateStore.Restore(object state) => RestoreRollbackState(state as PhysicsRollbackSnapshot
        ?? throw new ArgumentException("Invalid physics rollback state.", nameof(state)));

    public PhysicsRollbackSnapshot CaptureRollbackState()
    {
        if (_attachedScene is null)
            throw new InvalidOperationException("No physics scene is attached.");
        Synchronize();
        var wheels = _attachedScene.ComponentsOfType<WheelCollider>()
            .ToDictionary(wheel => wheel, wheel => wheel.CaptureRollbackState());
        var components = _attachedScene.ComponentsOfType<IRollbackParticipant>()
            .ToDictionary(component => (Component)component, component => (component.CaptureRollbackState()
                ?? throw new InvalidOperationException($"Rollback participant '{component.GetType().FullName}' returned a null state.")).ToArray());
        PhysicsRollbackScriptField[] scriptFields = CaptureScriptRollbackFields(_attachedScene);
        PhysicsRollbackScriptParticipant[] scriptParticipants = _attachedScene.ComponentsOfType<Script>()
            .Where(script => script.Instance is IRollbackParticipant)
            .Select(script => new PhysicsRollbackScriptParticipant(script, (IRollbackParticipant)script.Instance!,
                (((IRollbackParticipant)script.Instance!).CaptureRollbackState()
                    ?? throw new InvalidOperationException("A script rollback participant returned a null state.")).ToArray())).ToArray();
        PhysicsRollbackBodyBinding[] bodies = _bodies
            .Select(entry => new PhysicsRollbackBodyBinding(entry.Key, entry.Value, entry.Value.Generation, entry.Value.HasBody,
                entry.Value.Configuration.ConfigKey, entry.Value.RigidBody, entry.Value.Configuration.Kind, entry.Value.Mass,
                entry.Key.Transform.Position, entry.Key.Transform.Rotation))
            .ToArray();
        PhysicsRollbackRigidbodyState[] rigidbodies = _attachedScene.ComponentsOfType<Rigidbody>()
            .Select(rigidbody => new PhysicsRollbackRigidbodyState(rigidbody, rigidbody.Settings, rigidbody.Mass))
            .ToArray();
        PhysicsRollbackJointState[] joints = _attachedScene.ComponentsOfType<PhysicsJoint>()
            .Select(joint => new PhysicsRollbackJointState(joint, joint.BuildSignature(), joint.IsActiveInHierarchy,
                _joints.TryGetValue(joint, out var handles) ? handles.ToArray() : null,
                joint is HingeJoint { UseMotor: true }, joint is HingeJoint hinge ? hinge.TargetVelocityDegreesPerSecond : 0f,
                joint is HingeJoint motor ? motor.MotorStrength : 0f)).ToArray();
        PhysicsRollbackForceState[] forces = _attachedScene.ComponentsOfType<ConstantForce>()
            .Select(force => new PhysicsRollbackForceState(force, force.Force, force.Torque, force.Space, force.Enabled)).ToArray();
        var characters = _attachedScene.ComponentsOfType<CharacterController>()
            .ToDictionary(character => character, character => character.CaptureRollbackState());
        return new PhysicsRollbackSnapshot(this, _attachedScene, World.CaptureLocal(), wheels, components, scriptFields, scriptParticipants, bodies, rigidbodies, Gravity, _layerMasks, joints, forces, characters);
    }

    public void RestoreRollbackState(PhysicsRollbackSnapshot state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (_attachedScene is null || !ReferenceEquals(state.Module, this) || !ReferenceEquals(state.Scene, _attachedScene))
            throw new InvalidOperationException("Rollback snapshot belongs to a different physics module or scene.");

        var scene = _attachedScene;
        AssertSameReferences(scene.AllComponents.OfType<WheelCollider>(), state.Wheels.Keys, "wheel components");
        AssertSameReferences(scene.AllComponents.OfType<IRollbackParticipant>().Cast<Component>(), state.Components.Keys, "rollback participants");
        AssertSameReferences(scene.AllComponents.OfType<Rigidbody>(), state.Rigidbodies.Select(binding => binding.Rigidbody), "rigidbody components");
        AssertSameReferences(scene.AllComponents.OfType<PhysicsJoint>(), state.Joints.Select(binding => binding.Joint), "joint components");
        AssertSameReferences(scene.AllComponents.OfType<ConstantForce>(), state.Forces.Select(binding => binding.Component), "constant force components");
        AssertSameReferences(scene.AllComponents.OfType<CharacterController>(), state.Characters.Keys, "character controller components");
        foreach (PhysicsRollbackJointState joint in state.Joints)
        {
            bool hasHandles = _joints.TryGetValue(joint.Joint, out var handles);
            if (joint.Active != joint.Joint.IsActiveInHierarchy || joint.Signature != joint.Joint.BuildSignature()
                || hasHandles != (joint.Handles is not null)
                || hasHandles && !handles!.SequenceEqual(joint.Handles!))
                throw new InvalidOperationException("Physics joint topology changed after the rollback snapshot was captured.");
        }
        PhysicsRollbackScriptField[] currentScriptFields = CaptureScriptRollbackFields(scene);
        AssertSameScriptFields(currentScriptFields, state.ScriptFields);
        var currentScriptParticipants = scene.AllComponents.OfType<Script>().Where(script => script.Instance is IRollbackParticipant).ToArray();
        if (currentScriptParticipants.Length != state.ScriptParticipants.Length || state.ScriptParticipants.Any(saved =>
            !currentScriptParticipants.Any(script => ReferenceEquals(script, saved.Script) && ReferenceEquals(script.Instance, saved.Instance))))
            throw new InvalidOperationException("The set of script rollback participants changed after the snapshot was captured.");

        PhysicsRollbackBodyCandidate[] currentBodies = CaptureSceneBodyTopology(scene);
        if (state.Bodies.Length != currentBodies.Length || state.Bodies.Any(binding => !currentBodies.Any(candidate =>
                ReferenceEquals(binding.Owner, candidate.Owner)
                && ReferenceEquals(binding.Rigidbody, candidate.Rigidbody)
                && binding.Kind == candidate.Kind
                && StringComparer.Ordinal.Equals(binding.ConfigKey, candidate.ConfigKey)))
            || state.Bodies.Length != _bodies.Count || state.Bodies.Any(binding =>
            !_bodies.TryGetValue(binding.Owner, out Registration? registration)
            || !ReferenceEquals(binding.Registration, registration)
            || binding.Generation != registration.Generation
            || binding.HasBody != registration.HasBody
            || binding.Kind != registration.Configuration.Kind
            || !StringComparer.Ordinal.Equals(binding.ConfigKey, registration.Configuration.ConfigKey)))
            throw new InvalidOperationException("Physics world topology changed after the rollback snapshot was captured.");

        World.RestoreLocal(state.World);
        _lastReplayTick = 0;
        Gravity = state.Gravity;
        World.Gravity = state.Gravity;
        for (int i = 0; i < _layerMasks.Length; i++)
        {
            _layerMasks[i] = state.LayerMasks[i];
            World.SetLayerMask(i, state.LayerMasks[i]);
        }
        foreach (PhysicsRollbackBodyBinding binding in state.Bodies)
            if (_bodies.TryGetValue(binding.Owner, out Registration? registration))
            {
                registration.Mass = binding.Mass;
                if (registration.Configuration.Kind == RigidBodyKind.Static)
                {
                    binding.Owner.Transform.Position = binding.Position;
                    binding.Owner.Transform.Rotation = binding.Rotation;
                    binding.Owner.Transform.ClearRenderPose();
                    registration.Position = binding.Position;
                    registration.Rotation = binding.Rotation;
                }
            }
        foreach (PhysicsRollbackRigidbodyState binding in state.Rigidbodies)
        {
            Rigidbody body = binding.Rigidbody;
            RigidbodySettings settings = binding.Settings;
            body.Mass = binding.Mass;
            body.LinearDamping = settings.LinearDamping;
            body.AngularDamping = settings.AngularDamping;
            body.UseGravity = settings.UseGravity;
            body.DetectCollisions = settings.DetectCollisions;
            body.Constraints = settings.Constraints;
            body.CollisionDetection = settings.CollisionDetection;
            if (!_bodies.TryGetValue(body.Owner, out Registration? registration) || !registration.HasBody)
                continue;
            if (registration.Configuration.Kind == RigidBodyKind.Static)
                World.SetStaticCollisionEnabled(registration.Static, settings.DetectCollisions);
            else
                World.ConfigureBody(registration.Body, settings, force: true);
        }
        foreach (var (wheel, snapshot) in state.Wheels)
            wheel.RestoreRollbackState(snapshot);
        foreach (PhysicsRollbackJointState joint in state.Joints)
            if (joint.Joint is HingeJoint hinge)
            {
                hinge.UseMotor = joint.UseMotor;
                hinge.TargetVelocityDegreesPerSecond = joint.TargetVelocity;
                hinge.MotorStrength = joint.MotorStrength;
            }
        foreach (PhysicsRollbackForceState force in state.Forces)
        {
            force.Component.Force = force.Force;
            force.Component.Torque = force.Torque;
            force.Component.Space = force.Space;
            force.Component.Enabled = force.Enabled;
        }
        foreach (var (character, snapshot) in state.Characters)
            character.RestoreRollbackState(snapshot);
        foreach (var (component, snapshot) in state.Components)
            ((IRollbackParticipant)component).RestoreRollbackState(snapshot);
        foreach (PhysicsRollbackScriptParticipant participant in state.ScriptParticipants)
            participant.Instance.RestoreRollbackState(participant.State);
        foreach (PhysicsRollbackScriptField field in state.ScriptFields)
            field.Field.SetValue(field.Instance, field.Value);
        ReadBackTransforms();
        foreach (var (gameObject, registration) in _bodies)
            SetPreviousPose(gameObject, registration);
    }

    private static void AssertSameReferences<T>(IEnumerable<T> current, IEnumerable<T> captured, string name) where T : class
    {
        var currentSet = new HashSet<T>(current, ReferenceEqualityComparer.Instance);
        var capturedSet = new HashSet<T>(captured, ReferenceEqualityComparer.Instance);
        if (!currentSet.SetEquals(capturedSet))
            throw new InvalidOperationException($"The set of {name} changed after the rollback snapshot was captured.");
    }

    private static void AssertSameScriptFields(PhysicsRollbackScriptField[] current, PhysicsRollbackScriptField[] captured)
    {
        if (current.Length != captured.Length || current.Any(field => !captured.Any(saved =>
            ReferenceEquals(field.Script, saved.Script)
            && ReferenceEquals(field.Instance, saved.Instance)
            && field.Field.Equals(saved.Field))))
            throw new InvalidOperationException("The set of rollback fields on script instances changed after the snapshot was captured.");
    }

    private static PhysicsRollbackScriptField[] CaptureScriptRollbackFields(Scene.Scene scene)
    {
        List<PhysicsRollbackScriptField> snapshots = [];
        foreach (Script script in scene.AllComponents.OfType<Script>())
        {
            if (script.Instance is not { } instance)
                continue;
            foreach (FieldInfo field in RollbackFields.GetValue(instance.GetType(), FindRollbackFields))
                snapshots.Add(new PhysicsRollbackScriptField(script, instance, field, field.GetValue(instance)));
        }
        return snapshots.ToArray();
    }

    private static FieldInfo[] FindRollbackFields(Type instanceType)
    {
        List<FieldInfo> fields = [];
        for (Type? type = instanceType; type is not null && type != typeof(object); type = type.BaseType)
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!field.IsDefined(typeof(RollbackStateAttribute), inherit: false))
                    continue;
                ValidateRollbackField(field);
                fields.Add(field);
            }
        return fields.ToArray();
    }

    private static void ValidateRollbackField(FieldInfo field)
    {
        if (field.IsStatic || field.IsLiteral || field.IsInitOnly)
            throw new InvalidOperationException($"Rollback field '{field.DeclaringType?.FullName}.{field.Name}' must be a writable instance field.");
        if (!IsRollbackFieldType(field.FieldType))
            throw new InvalidOperationException($"Rollback field '{field.DeclaringType?.FullName}.{field.Name}' must be a value type without references or a string.");
    }

    private static bool IsRollbackFieldType(Type type) => type == typeof(string) || IsRollbackValueType(type);

    private static bool IsRollbackValueType(Type type)
    {
        if (!type.IsValueType)
            return false;
        if (type.IsPrimitive || type.IsEnum || type == typeof(IntPtr) || type == typeof(UIntPtr))
            return true;
        return type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .All(field => IsRollbackValueType(field.FieldType));
    }

    private PhysicsRollbackBodyCandidate[] CaptureSceneBodyTopology(Scene.Scene scene)
    {
        var network = _networkSession?.Manager;
        if (network is null && SimulationActive)
            network = _networkManagers.FirstOrDefault(manager => manager.Owner is not null
                && manager.IsActiveInHierarchy && manager.Mode != NetworkMode.Offline);
        List<PhysicsRollbackBodyCandidate> bodies = [];
        foreach (GameObject gameObject in scene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy || network is not null && UsesRemotePhysics(gameObject, network))
                continue;
            Rigidbody? rigidBody = gameObject.GetComponent<Rigidbody>();
            if (rigidBody is { Enabled: false })
                continue;
            bool hasCollider = gameObject.Components.OfType<Collider>().Any(collider => collider.IsActiveInHierarchy);
            bool foldedIntoAncestor = hasCollider && rigidBody is null && HasRigidBodyAncestor(gameObject);
            if ((rigidBody is null && !hasCollider) || foldedIntoAncestor)
                continue;
            RigidBodyKind kind = rigidBody?.Kind ?? RigidBodyKind.Static;
            List<PhysicsColliderSpec> specs = CollectSpecs(gameObject, kind, out _);
            if (specs.Count == 0)
                continue;
            bodies.Add(new PhysicsRollbackBodyCandidate(gameObject, rigidBody, kind, BuildConfigKey(kind, specs)));
        }
        return bodies.ToArray();
    }

    public bool TryGetBodyHandle(GameObject gameObject, out BodyHandle body, bool synchronize = true)
    {
        if (synchronize || !_bodies.ContainsKey(gameObject))
            Synchronize();
        return TryGetRegisteredBody(gameObject, out body);
    }

    internal bool TryGetRegisteredBody(GameObject gameObject, out BodyHandle body)
    {
        body = default;
        if (_world is null || !_bodies.TryGetValue(gameObject, out Registration? registration))
            return false;
        if (!registration.HasBody || registration.Configuration.Kind == RigidBodyKind.Static || registration.RigidBody is { IsActiveInHierarchy: false })
            return false;
        body = registration.Body;
        return true;
    }

    public bool TryGetStaticHandle(GameObject gameObject, out StaticHandle staticBody)
    {
        staticBody = default;
        Synchronize();
        if (_world is null || !_bodies.TryGetValue(gameObject, out Registration? registration))
            return false;
        if (!registration.HasBody || registration.Configuration.Kind != RigidBodyKind.Static || registration.RigidBody is { IsActiveInHierarchy: false })
            return false;
        staticBody = registration.Static;
        return true;
    }

    private float _lastFixedDeltaTime = 1f / 60f;

    public bool TryGetRenderPose(GameObject gameObject, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        if (_world is null || !_bodies.TryGetValue(gameObject, out Registration? registration))
            return false;
        RigidbodyInterpolation interpolation = registration.RigidBody?.Interpolation ?? RigidbodyInterpolation.Interpolate;
        if (!SimulationActive || registration.Configuration.Kind != RigidBodyKind.Dynamic || !registration.HasBody || interpolation == RigidbodyInterpolation.None)
        {
            position = gameObject.Transform.Position;
            rotation = gameObject.Transform.Rotation;
            return true;
        }
        if (interpolation == RigidbodyInterpolation.Extrapolate)
        {
            float dt = _lastFixedDeltaTime * RenderInterpolationAlpha;
            Vector3 linear = _world.GetBodyLinearVelocity(registration.Body);
            Vector3 angular = _world.GetBodyAngularVelocity(registration.Body);
            position = gameObject.Transform.Position + linear * dt;
            rotation = angular.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon
                ? Quaternion.FromAxisAngle(angular.Normalized, angular.Length * dt) * gameObject.Transform.Rotation
                : gameObject.Transform.Rotation;
            return true;
        }
        position = Vector3.Lerp(registration.PreviousPosition, gameObject.Transform.Position, RenderInterpolationAlpha);
        rotation = Quaternion.Slerp(registration.PreviousRotation, gameObject.Transform.Rotation, RenderInterpolationAlpha);
        return true;
    }

    public void Synchronize()
    {
        if (_world is not null && _attachedScene is not null)
            SyncBodies();
    }

    public void AttachScene(Scene.Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ClearRegistrations();
        StopNetworking();
        RemoveOfflinePlayer();
        _attachedScene = scene;
        _lastReplayTick = 0;
        _networkManagers = scene.ComponentsOfType<NetworkManager>().ToArray();
        if (_world is not null || _log is not null)
        {
            _world?.Dispose();
            _world = CreateWorld();
        }
    }

    public void DetachScene(Scene.Scene scene)
    {
        if (!ReferenceEquals(_attachedScene, scene))
            return;
        StopNetworking();
        RemoveOfflinePlayer();
        _networkManagers = [];
        ClearRegistrations();
        _world?.Dispose();
        _world = null;
        _attachedScene = null;
    }

    public void Initialize(IEngineContext context)
    {
        _log = context.Logging.CreateLogger(LogCategory);
        ComponentRegistry.RegisterGlobal(() => new Rigidbody());
        ComponentRegistry.RegisterGlobal(() => new BoxCollider());
        ComponentRegistry.RegisterGlobal(() => new SphereCollider());
        ComponentRegistry.RegisterGlobal(() => new CapsuleCollider());
        ComponentRegistry.RegisterGlobal(() => new MeshCollider());
        ComponentRegistry.RegisterGlobal(() => new TerrainCollider());
        ComponentRegistry.RegisterGlobal(() => new FixedJoint());
        ComponentRegistry.RegisterGlobal(() => new HingeJoint());
        ComponentRegistry.RegisterGlobal(() => new SpringJoint());
        ComponentRegistry.RegisterGlobal(() => new CharacterJoint());
        ComponentRegistry.RegisterGlobal(() => new ConfigurableJoint());
        ComponentRegistry.RegisterGlobal(() => new ConstantForce());
        ComponentRegistry.RegisterGlobal(() => new WheelCollider());
        ComponentRegistry.RegisterGlobal(() => new CharacterController());
        _world = CreateWorld();
        _log.Information($"Physics initialized (gravity {Gravity.Y} m/s^2)");
    }

    public void PrepareFrame(in FrameTime frameTime)
    {
        _framePrepared = false;
        Update(frameTime);
        _framePrepared = true;
    }

    public void Update(in FrameTime frameTime)
    {
        if (_framePrepared)
        {
            _framePrepared = false;
            return;
        }
        if (_world is null || _attachedScene is null)
            return;
        SyncBodies();
        RenderInterpolationAlpha = SimulationActive ? Math.Clamp(frameTime.FixedInterpolationAlpha, 0f, 1f) : 1f;
        _lastFixedDeltaTime = MathF.Max(frameTime.FixedDeltaTime, 1e-4f);
        foreach ((GameObject gameObject, Registration registration) in _bodies)
        {
            RigidbodyInterpolation interpolation = registration.RigidBody?.Interpolation ?? RigidbodyInterpolation.Interpolate;
            if (!SimulationActive || registration.Configuration.Kind != RigidBodyKind.Dynamic || !registration.HasBody || interpolation == RigidbodyInterpolation.None)
            {
                gameObject.Transform.ClearRenderPose();
                registration.RenderPosition = gameObject.Transform.Position;
                registration.RenderRotation = gameObject.Transform.Rotation;
                continue;
            }
            if (interpolation == RigidbodyInterpolation.Extrapolate)
            {
                float dt = frameTime.FixedDeltaTime * RenderInterpolationAlpha;
                Vector3 position = gameObject.Transform.Position + _world.GetBodyLinearVelocity(registration.Body) * dt;
                Vector3 angular = _world.GetBodyAngularVelocity(registration.Body);
                Quaternion rotation = angular.LengthSquared > MathUtil.Epsilon * MathUtil.Epsilon
                    ? Quaternion.FromAxisAngle(angular.Normalized, angular.Length * dt) * gameObject.Transform.Rotation
                    : gameObject.Transform.Rotation;
                gameObject.Transform.SetRenderPose(position, rotation, overridesCurrent: true);
                registration.RenderPosition = position;
                registration.RenderRotation = rotation;
            }
            else
            {
                registration.RenderPosition = Vector3.Lerp(registration.PreviousPosition, gameObject.Transform.Position, RenderInterpolationAlpha);
                registration.RenderRotation = Quaternion.Slerp(registration.PreviousRotation, gameObject.Transform.Rotation, RenderInterpolationAlpha);
                gameObject.Transform.SetRenderPose(registration.RenderPosition, registration.RenderRotation, overridesCurrent: true);
            }
        }
        ApplyWheelVisuals();
        if (!SimulationActive)
            return;
        if (!MeasureNetworkingTime)
        {
            UpdateNetworking(frameTime.DeltaTime);
            return;
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            UpdateNetworking(frameTime.DeltaTime);
        }
        finally
        {
            NetworkingUpdateTime += System.Diagnostics.Stopwatch.GetElapsedTime(start);
        }
    }

    private void UpdateNetworking(float deltaSeconds)
    {
        if (_networkManagers.Length == 0)
            return;
        var active = _networkManagers.Where(manager => manager.Owner is not null && manager.IsActiveInHierarchy && manager.Mode != NetworkMode.Offline).ToArray();
        if (active.Length == 0)
        {
            StopNetworking();
            SpawnOfflinePlayer();
            return;
        }

        RemoveOfflinePlayer();
        if (active.Length > 1)
        {
            StopNetworking();
            foreach (var manager in active)
                manager.Status = "Only one active NetworkManager is supported per scene.";
            return;
        }

        NetworkManager current = active[0];
        if (_networkSession is { } running && (!ReferenceEquals(running.Manager, current) || running.Mode != current.Mode
            || running.Predicting != (current.Mode == NetworkMode.Client && current.ClientPrediction)))
            StopNetworking();
        try
        {
            if (_networkSession is null && _networkAttemptedMode != current.Mode)
            {
                _networkAttemptedMode = current.Mode;
                _networkSession = new SceneNetworkSession(current, this, ResolvePlayerPrefab(current));
            }
            _networkSession?.Advance(deltaSeconds);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or FormatException or OverflowException or InvalidDataException or IOException or System.Text.Json.JsonException or System.Net.Sockets.SocketException)
        {
            StopNetworking();
            _networkAttemptedMode = current.Mode;
            current.Status = exception.Message;
            _log?.Warning($"Networking: {exception.Message}");
        }
    }

    private PrefabAsset? ResolvePlayerPrefab(NetworkManager manager)
    {
        if (manager.PlayerPrefab.IsEmpty)
            return null;
        return PlayerPrefabResolver?.Invoke(manager.PlayerPrefab)
            ?? throw new InvalidOperationException("The player prefab resolver is unavailable.");
    }

    private void SpawnOfflinePlayer()
    {
        var manager = _networkManagers.FirstOrDefault(manager => manager.Owner is not null
            && manager.IsActiveInHierarchy && !manager.PlayerPrefab.IsEmpty);
        if (ReferenceEquals(_offlineManager, manager))
            return;

        RemoveOfflinePlayer();
        if (manager is null)
            return;
        _offlineManager = manager;
        try
        {
            GameObject player = ResolvePlayerPrefab(manager)!.Instantiate(manager.Scene);
            _offlinePlayer = player;
            var start = manager.Scene.EnumerateHierarchy().Select(gameObject => gameObject.GetComponent<NetworkPlayerStart>())
                .OfType<NetworkPlayerStart>().Where(start => start.IsActiveInHierarchy).MinBy(start => start.Order);
            if (start is not null)
            {
                player.Transform.Position = start.Transform.Position;
                player.Transform.Rotation = start.Transform.Rotation;
            }
            if (!string.IsNullOrWhiteSpace(manager.LocalPlayerTag))
                player.Tag = manager.LocalPlayerTag;
            player.Active = true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or IOException or System.Text.Json.JsonException)
        {
            manager.Status = exception.Message;
            _log?.Warning($"Player prefab: {exception.Message}");
        }
    }

    private void RemoveOfflinePlayer()
    {
        if (_offlinePlayer is { } player)
            player.Scene.Remove(player);
        _offlinePlayer = null;
        _offlineManager = null;
    }

    private void StopNetworking()
    {
        _networkSession?.Dispose();
        _networkSession = null;
        _networkAttemptedMode = NetworkMode.Offline;
    }

    public void PrepareFixedStep(in FrameTime frameTime)
    {
        if (SimulationActive && _networkSession is { } session)
        {
            using var operation = EnterFixedStep();
            session.PrepareFixedStep(frameTime);
        }
    }

    public void FixedUpdate(in FrameTime frameTime)
    {
        using var operation = EnterFixedStep();
        if (_world is null || _attachedScene is null)
            return;
        SyncBodies();
        if (SimulationActive)
            DoFixedUpdate(frameTime);
    }

    public void SimulateOnce(in FrameTime frameTime)
    {
        using var operation = EnterFixedStep();
        if (_world is null || _attachedScene is null)
            return;
        SyncBodies();
        DoFixedUpdate(frameTime);
    }

    public void ReplayFixedUpdate(in FrameTime frameTime, NetworkInputFrame? inputs = null)
    {
        using var operation = EnterFixedStep();
        if (_world is null || _attachedScene is null)
            throw new InvalidOperationException("No physics scene is attached.");
        if (inputs is not null)
            ValidateReplayTick(frameTime, inputs);
        if (frameTime.FixedTick != 0 && frameTime.FixedTick <= _lastReplayTick)
            throw new InvalidOperationException("Restore a checkpoint before replaying an earlier or repeated tick.");
        if (inputs is null)
            ReplayStep(frameTime, null, false);
        else
            ReplayFrame(frameTime, inputs, _attachedScene);
        _lastReplayTick = frameTime.FixedTick;
    }

    private void ReplayFrame(FrameTime frameTime, NetworkInputFrame inputs, Scene.Scene scene)
    {
        var manager = scene.AllComponents.OfType<NetworkManager>().Single(m => m.IsActiveInHierarchy);
        var identities = scene.AllComponents.OfType<NetworkIdentity>().Where(identity => identity.IsActiveInHierarchy)
            .ToDictionary(SceneNetworkSession.GetNetworkId);
        var commands = inputs.Commands.OrderBy(command => command.PlayerId).ThenBy(command => command.EntityId)
            .Select(command => command with { Input = command.Input.ToArray() }).ToArray();
        var seen = new HashSet<int>();
        foreach (var command in commands)
            if (command.PlayerId <= 0 || command.EntityId <= 0 || !seen.Add(command.EntityId)
                || !identities.TryGetValue(command.EntityId, out var identity) || identity.OwnerId != command.PlayerId)
                throw new InvalidOperationException("Replay input has an invalid owner or entity.");
        ReplayStep(frameTime, () =>
        {
            foreach (var command in commands)
                manager.DispatchInput(identities[command.EntityId], command.Input);
        }, true);
    }

    internal void ReplayNetworkStep(FrameTime time, NetworkInputFrame frame, Action<NetworkInputFrame> dispatch)
    {
        ValidateReplayTick(time, frame);
        ReplayStep(time, () => dispatch(frame), true);
    }

    private static void ValidateReplayTick(FrameTime time, NetworkInputFrame frame)
    {
        if (frame.Tick <= 0 || (ulong)frame.Tick != time.FixedTick)
            throw new InvalidOperationException("Replay input does not match the simulation tick.");
    }

    private void ReplayStep(FrameTime frameTime, Action? applyInputs, bool allowPhysicsOnly)
    {
        if (_attachedScene is null)
            throw new InvalidOperationException("No physics scene is attached.");
        var runner = ReplayScripts;
        if (runner is null && (!allowPhysicsOnly || _attachedScene.ComponentsOfType<Script>().Any(script => script.IsActiveInHierarchy)))
            throw new InvalidOperationException("No replay script runner is attached.");
        var managers = _attachedScene.AllComponents.OfType<NetworkManager>()
            .Select(manager => (Manager: manager, WasReplaying: manager.IsReplaying, Tick: manager.SimulationTick)).ToArray();
        try
        {
            foreach (var (manager, _, _) in managers)
            {
                manager.IsReplaying = true;
                manager.SimulationTick = checked((long)frameTime.FixedTick);
            }
            if (runner is null)
            {
                applyInputs?.Invoke();
                if (_attachedScene.ComponentsOfType<Script>().Any(script => script.IsActiveInHierarchy))
                    throw new InvalidOperationException("Scripts were added during physics-only replay.");
            }
            else if (applyInputs is null)
                runner(_attachedScene, frameTime, null);
            else
            {
                int thread = Environment.CurrentManagedThreadId;
                bool pending = true;
                try
                {
                    runner(_attachedScene, frameTime, () =>
                    {
                        if (thread != Environment.CurrentManagedThreadId || !pending)
                            throw new InvalidOperationException("Replay input must run once on the simulation thread.");
                        pending = false;
                        applyInputs();
                    });
                    if (pending)
                        throw new InvalidOperationException("The replay script runner skipped input application.");
                }
                finally
                {
                    pending = false;
                }
            }
            SyncBodies();
            DoFixedUpdate(frameTime, replaying: true);
        }
        finally
        {
            foreach (var (manager, wasReplaying, tick) in managers)
            {
                manager.IsReplaying = wasReplaying;
                manager.SimulationTick = tick;
            }
        }
    }

    private void DoFixedUpdate(in FrameTime frameTime, bool replaying = false)
    {
        if (!replaying)
            _networkSession?.ValidatePreparedStep();
        foreach ((GameObject gameObject, Registration registration) in _bodies)
            if (registration.Configuration.Kind == RigidBodyKind.Dynamic && registration.HasBody)
                SetPreviousPose(gameObject, registration);
        float deltaTime = frameTime.FixedDeltaTime;
        int substeps = WheelSubsteps(deltaTime);
        float stepTime = deltaTime / substeps;
        try
        {
            for (int step = 0; step < substeps; step++)
            {
                _wheelSubstep = step > 0;
                ApplyConstantForces(stepTime);
                _world!.Step(stepTime, _applyWheelColliders);
                ApplyJointMotors(stepTime);
                ReadBackTransforms();
            }
        }
        finally
        {
            _wheelSubstep = false;
        }
        if (!replaying)
            _networkSession?.CompleteFixedStep(deltaTime);
    }

    private int WheelSubsteps(float deltaTime)
    {
        int substeps = 1;
        foreach (GameObject gameObject in _attachedScene!.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            foreach (WheelCollider wheel in gameObject.Components.OfType<WheelCollider>())
            {
                if (!wheel.Enabled || wheel.Radius <= 0f
                    || !_bodies.TryGetValue(wheel.ResolveChassis(), out Registration? registration)
                    || registration.Configuration.Kind != RigidBodyKind.Dynamic || !registration.HasBody)
                    continue;
                float speed = _world!.GetBodyLinearVelocity(registration.Body).Length
                    + _world.GetBodyAngularVelocity(registration.Body).Length * (wheel.LocalAnchor.Length + wheel.Radius);
                float travel = MathF.Max(wheel.Radius * 0.5f, 0.05f);
                substeps = Math.Max(substeps, (int)MathF.Ceiling(MathF.Min(speed * deltaTime / travel, 32f)));
            }
        }
        return substeps;
    }

    private void ApplyConstantForces(float deltaTime)
    {
        if (_world is null || _attachedScene is null)
            return;
        foreach (GameObject gameObject in _attachedScene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy || !_bodies.TryGetValue(gameObject, out Registration? registration))
                continue;
            if (registration.Configuration.Kind != RigidBodyKind.Dynamic || !registration.HasBody)
                continue;
            foreach (ConstantForce force in gameObject.Components.OfType<ConstantForce>())
            {
                if (!force.Enabled)
                    continue;
                force.Apply(_world, registration.Body, gameObject.Transform.Rotation, deltaTime);
            }
        }
    }

    private void ApplyWheelVisuals()
    {
        foreach (GameObject gameObject in _attachedScene!.EnumerateHierarchy())
        {
            foreach (WheelCollider wheel in gameObject.Components.OfType<WheelCollider>())
            {
                GameObject chassis = wheel.ResolveChassis();
                wheel.GizmoGravityMagnitude = _world is null ? MathF.Abs(Gravity.Y) : MathF.Abs(_world.Gravity.Y);
                wheel.RenderInterpolationAlpha = RenderInterpolationAlpha;
                if (!wheel.HasVisual || !_bodies.TryGetValue(chassis, out Registration? registration) || !registration.HasBody)
                    continue;
                Quaternion rotation = registration.RenderRotation;
                Vector3 position = registration.RenderPosition;
                Vector3 up = rotation.Rotate(Vector3.Up);
                Vector3 forward = rotation.Rotate(Vector3.Forward);
                float gravityMagnitude = _world is null ? 9.81f : MathF.Abs(_world.Gravity.Y);
                Vector3 anchor = WheelCollider.SuspensionTopWorld(position, rotation, wheel.LocalAnchor, wheel.SuspensionDistance, wheel.Frequency, gravityMagnitude);
                float alpha = registration.RigidBody?.Interpolation == RigidbodyInterpolation.None ? 1f : RenderInterpolationAlpha;
                float travel = MathUtil.Lerp(wheel.PreviousTravel, wheel.LastTravel, alpha);
                if (wheel.VisualCompressionLimit > 0f)
                {
                    float neutralTravel = WheelCollider.ComputeNeutralTravel(wheel.SuspensionDistance, wheel.Frequency, gravityMagnitude);
                    travel = MathF.Max(travel, neutralTravel - wheel.VisualCompressionLimit);
                }
                if (_world is not null && WheelCollider.ProbeSupport(_world, registration.Body, anchor, up, wheel.SuspensionDistance, wheel.Radius,
                    out _, out Vector3 surfaceNormal, out Vector3 contact) == SuspensionProbeState.Supported)
                    travel = WheelCollider.ConstrainVisualTravel(travel, anchor, up, wheel.Radius, surfaceNormal, contact);
                float roll = MathUtil.Lerp(wheel.PreviousRoll, wheel.LastRoll, alpha);
                float steer = MathUtil.Lerp(wheel.PreviousSteer, wheel.LastSteer, alpha) * MathF.PI / 180f;
                wheel.UpdateVisualOnly(wheel.Owner.Transform, rotation, anchor, -up, travel, up, forward, steer, roll, renderOnly: true);
            }
        }
    }

    private void ApplyJointMotors(float deltaTime)
    {
        foreach ((Component component, _) in _joints)
        {
            if (component is HingeJoint hinge)
                hinge.ApplyMotor(this, deltaTime);
        }
    }

    private void ApplyWheelColliders(float deltaTime)
    {
        if (_world is null || _attachedScene is null)
            return;
        _groundedWheels.Clear();
        Dictionary<GameObject, List<(WheelCollider Wheel, Engine.Scene.Transform Transform)>> wheelsByChassis = [];
        foreach (GameObject gameObject in _attachedScene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            foreach (WheelCollider wheel in gameObject.Components.OfType<WheelCollider>())
            {
                if (!wheel.Enabled)
                    continue;
                GameObject chassis = wheel.ResolveChassis();
                if (!wheelsByChassis.TryGetValue(chassis, out List<(WheelCollider Wheel, Engine.Scene.Transform Transform)>? list))
                    wheelsByChassis[chassis] = list = [];
                list.Add((wheel, wheel.Owner.Transform));
            }
        }
        foreach ((GameObject chassis, List<(WheelCollider Wheel, Engine.Scene.Transform Transform)> wheels) in wheelsByChassis)
        {
            if (!_bodies.TryGetValue(chassis, out Registration? registration))
                continue;
            if (registration.Configuration.Kind != RigidBodyKind.Dynamic || !registration.HasBody)
                continue;
            float sprungMass = MathF.Max(registration.Mass / wheels.Count, 0.1f);
            foreach ((WheelCollider wheel, Engine.Scene.Transform transform) in wheels)
            {
                wheel.Apply(_world, registration.Body, chassis.Transform, transform, sprungMass, deltaTime, !_wheelSubstep);
                if (wheel.IsGrounded)
                    _groundedWheels.Add(wheel);
            }
            ApplyAntiRollBars(_world, registration.Body, chassis.Transform, wheels, deltaTime);
        }
    }

    private static void ApplyAntiRollBars(
        PhysicsWorld world,
        BodyHandle body,
        Transform chassisTransform,
        List<(WheelCollider Wheel, Engine.Scene.Transform Transform)> wheels,
        float deltaTime)
    {
        Quaternion rotation = chassisTransform.Rotation;
        Vector3 up = rotation.Rotate(Vector3.Up);
        Vector3 position = chassisTransform.Position;
        for (int i = 0; i < wheels.Count; i++)
        {
            (WheelCollider leftWheel, _) = wheels[i];
            if (leftWheel.ForceModel is not null || leftWheel.AntiRollStiffness <= 0f)
                continue;
            for (int j = i + 1; j < wheels.Count; j++)
            {
                (WheelCollider rightWheel, _) = wheels[j];
                if (rightWheel.ForceModel is not null)
                    continue;
                if (MathF.Abs(MathF.Abs(rightWheel.LocalAnchor.Z) - MathF.Abs(leftWheel.LocalAnchor.Z)) > 0.05f)
                    continue;
                if (leftWheel.LocalAnchor.X * rightWheel.LocalAnchor.X >= 0f)
                    continue;
                float stiffness = (leftWheel.AntiRollStiffness + rightWheel.AntiRollStiffness) * 0.5f;
                if (stiffness <= 0f)
                    break;
                float compressionDifference = leftWheel.Compression - rightWheel.Compression;
                if (MathF.Abs(compressionDifference) < MathUtil.Epsilon)
                    break;
                float impulse = compressionDifference * stiffness * deltaTime;
                float gravityMagnitude = MathF.Abs(world.Gravity.Y);
                Vector3 leftAnchor = WheelCollider.SuspensionTopWorld(position, rotation, leftWheel.LocalAnchor, leftWheel.SuspensionDistance, leftWheel.Frequency, gravityMagnitude);
                Vector3 rightAnchor = WheelCollider.SuspensionTopWorld(position, rotation, rightWheel.LocalAnchor, rightWheel.SuspensionDistance, rightWheel.Frequency, gravityMagnitude);
                world.ApplyImpulseAtPoint(body, up * impulse, leftAnchor);
                world.ApplyImpulseAtPoint(body, -up * impulse, rightAnchor);
                break;
            }
        }
    }

    internal bool TryGetJointBody(GameObject gameObject, out BodyHandle body)
    {
        body = default;
        if (_world is null || !_bodies.TryGetValue(gameObject, out Registration? registration) || !registration.HasBody)
            return false;
        if (registration.Configuration.Kind == RigidBodyKind.Static)
            return false;
        body = registration.Body;
        return true;
    }

    internal Vector3 GetBodyAngularVelocityDifference(BodyHandle a, BodyHandle b) =>
        _world is null ? Vector3.Zero : _world.GetBodyAngularVelocity(a) - _world.GetBodyAngularVelocity(b);

    internal float GetJointMass(BodyHandle body) =>
        _bodies.Values.FirstOrDefault(registration => registration.HasBody && registration.Body == body) is { } registration
            ? MathF.Max(registration.Mass, 0.1f)
            : 1f;

    internal void ApplyJointImpulse(BodyHandle body, Vector3 impulse)
    {
        if (_world is null)
            return;
        _world.ApplyAngularImpulse(body, impulse);
    }

    internal Vector3 GetJointBodyAngularVelocity(BodyHandle body) =>
        _world is null ? Vector3.Zero : _world.GetBodyAngularVelocity(body);

    internal Vector3 GetJointBodyPosition(BodyHandle body) =>
        _world is null ? Vector3.Zero : _world.GetBodyPosition(body);

    internal Vector3 GetJointBodyLinearVelocity(BodyHandle body) =>
        _world is null ? Vector3.Zero : _world.GetBodyLinearVelocity(body);

    internal void SetJointBodyVelocity(BodyHandle body, Vector3 linearVelocity, Vector3 angularVelocity)
    {
        if (_world is null)
            return;
        _world.SetBodyVelocity(body, linearVelocity, angularVelocity);
        _world.SetBodyAwake(body, true);
    }

    private void SyncJoints()
    {
        if (_world is null || _attachedScene is null)
            return;
        HashSet<Component> active = [];
        foreach (GameObject gameObject in _attachedScene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            foreach (Component component in gameObject.Components)
            {
                if (component is not PhysicsJoint joint || !joint.Enabled)
                    continue;
                if (joint.ConnectedBody.Resolve(_attachedScene) is not { } connected
                    || !TryGetJointBody(gameObject, out BodyHandle bodyA)
                    || !TryGetJointBody(connected, out BodyHandle bodyB))
                    continue;
                if (bodyA == bodyB)
                    continue;
                active.Add(component);
                string signature = $"{joint.BuildSignature()}|B{bodyA}|B{bodyB}|G{_bodies[gameObject].Generation}|G{_bodies[connected].Generation}";
                if (_joints.TryGetValue(component, out List<ConstraintHandle>? existing)
                    && _jointSignatures.TryGetValue(component, out string? current)
                    && current == signature)
                    continue;
                RemoveJointState(component);
                try
                {
                    _joints[component] =
                    [
                        .. joint.CreateConstraints(_world, bodyA, bodyB, gameObject.Transform, connected.Transform),
                    ];
                    _jointSignatures[component] = signature;
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
                {
                    _log?.Warning($"Joint '{component.GetType().Name}' on '{gameObject.Name}' failed: {exception.Message}");
                    _joints.Remove(component);
                    _jointSignatures.Remove(component);
                }
            }
        }
        foreach (Component component in _joints.Keys.Where(key => !active.Contains(key)).ToArray())
            RemoveJointState(component);
    }

    private void RemoveJointState(Component component)
    {
        if (!_joints.Remove(component, out List<ConstraintHandle>? handles))
            return;
        _jointSignatures.Remove(component);
        foreach (ConstraintHandle handle in handles)
        {
            try
            {
                _world?.RemoveJoint(handle);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException or KeyNotFoundException)
            {
            }
        }
    }

    private void SyncBodies()
    {
        _world!.Gravity = Gravity;
        SyncTerrainBodies();
        var network = _networkSession?.Manager;
        if (network is null && SimulationActive)
            network = _networkManagers.FirstOrDefault(manager => manager.Owner is not null
                && manager.IsActiveInHierarchy && manager.Mode != NetworkMode.Offline);
        HashSet<GameObject> candidates = [];
        foreach (Rigidbody rigidbody in _attachedScene!.ComponentsOfType<Rigidbody>())
            candidates.Add(rigidbody.Owner);
        foreach (Collider collider in _attachedScene.ComponentsOfType<Collider>())
        {
            for (GameObject? current = collider.Owner; current is not null; current = current.Parent)
            {
                if (current.GetComponent<Rigidbody>() is not null || current == collider.Owner)
                    candidates.Add(current);
                if (current.GetComponent<Rigidbody>() is not null)
                    break;
            }
        }
        foreach (WheelCollider wheel in _attachedScene.ComponentsOfType<WheelCollider>())
            candidates.Add(wheel.Owner);
        foreach (CharacterController characterController in _attachedScene.ComponentsOfType<CharacterController>())
            candidates.Add(characterController.Owner);
        List<GameObject> active = [];
        foreach (GameObject gameObject in candidates)
        {
            if (!gameObject.IsActiveInHierarchy || network is not null && UsesRemotePhysics(gameObject, network))
                continue;
            if (gameObject.GetComponent<CharacterController>() is { } characterController)
                characterController.World = _world;
            Rigidbody? rigidBody = gameObject.GetComponent<Rigidbody>();
            if (rigidBody is { Enabled: false })
                continue;
            bool hasCollider = gameObject.Components.OfType<Collider>().Any(collider => collider.IsActiveInHierarchy);
            bool foldedIntoAncestor = hasCollider
                && gameObject.GetComponent<Rigidbody>() is null
                && HasRigidBodyAncestor(gameObject);
            if ((rigidBody is not null || hasCollider) && !foldedIntoAncestor)
                active.Add(gameObject);
        }
        HashSet<GameObject> activeSet = [.. active];
        foreach (GameObject gameObject in _bodies.Keys.Where(gameObject => !activeSet.Contains(gameObject)).ToArray())
        {
            RemoveWorldBody(gameObject, _bodies[gameObject]);
            _bodies.Remove(gameObject);
        }
        foreach (GameObject gameObject in active)
        {
            Rigidbody? rigidBody = gameObject.GetComponent<Rigidbody>();
            RigidBodyKind kind = rigidBody?.Kind ?? RigidBodyKind.Static;
            float mass = rigidBody?.Mass ?? 1f;
            List<PhysicsColliderSpec> specs = CollectSpecs(gameObject, kind, out bool meshPending);
            if (specs.Count == 0)
            {
                if (_bodies.TryGetValue(gameObject, out Registration? pending))
                {
                    RemoveWorldBody(gameObject, pending);
                    _bodies.Remove(gameObject);
                }
                if (!meshPending)
                    WarnOnce(gameObject, $"{(rigidBody is null ? "Collider" : "RigidBody")} on '{gameObject.Name}' has no valid collider; object is not simulated.");
                continue;
            }
            Configuration configuration = new(kind, BuildConfigKey(kind, specs));
            if (!_bodies.TryGetValue(gameObject, out Registration? registration))
            {
                registration = new Registration(configuration) { RigidBody = rigidBody };
                _bodies.Add(gameObject, registration);
                CreateWorldBody(gameObject, registration, specs, mass);
            }
            else if (registration.RigidBody != rigidBody || registration.Configuration != configuration)
            {
                bool preserveVelocity = registration.HasBody && registration.Configuration.Kind != RigidBodyKind.Static && kind != RigidBodyKind.Static;
                Vector3 linear = preserveVelocity ? _world.GetBodyLinearVelocity(registration.Body) : Vector3.Zero;
                Vector3 angular = preserveVelocity ? _world.GetBodyAngularVelocity(registration.Body) : Vector3.Zero;
                RemoveWorldBody(gameObject, registration);
                registration.Configuration = configuration;
                registration.RigidBody = rigidBody;
                registration.CenterOfMassOffset = Vector3.Zero;
                CreateWorldBody(gameObject, registration, specs, mass);
                if (preserveVelocity && registration.HasBody)
                {
                    _world.SetBodyVelocity(registration.Body, linear, angular);
                }
                SetPreviousPose(gameObject, registration);
            }
            if (!registration.HasBody)
                continue;
            int bodyLayer = ResolveBodyLayer(gameObject);
            if (kind != RigidBodyKind.Static)
            {
                if (kind == RigidBodyKind.Dynamic && registration.Mass != mass)
                    _world.SetBodyMass(registration.Body, mass);
                registration.Mass = mass;
                _world.ConfigureBody(registration.Body, rigidBody?.Settings ?? RigidbodySettings.Default);
                _world.SetBodyLayer(registration.Body, bodyLayer);
            }
            else
            {
                _world.SetStaticCollisionEnabled(registration.Static, rigidBody?.DetectCollisions ?? true);
                _world.SetStaticLayer(registration.Static, bodyLayer);
            }
            Vector3 position = gameObject.Transform.Position;
            Quaternion rotation = gameObject.Transform.Rotation;
            if (position != registration.Position || rotation != registration.Rotation)
            {
                gameObject.Transform.ClearRenderPose();
                Vector3 physicsPosition = position + rotation.Rotate(registration.CenterOfMassOffset);
                if (kind == RigidBodyKind.Static)
                    _world.SetStaticPose(registration.Static, physicsPosition, rotation);
                else
                    _world.SetBodyPosePreservingVelocity(registration.Body, physicsPosition, rotation);
                SetPreviousPose(gameObject, registration);
            }
            CaptureTransform(gameObject, registration);
        }
        SyncJoints();
    }

    private bool CanSimulate(PhysicsColliderSpec spec, GameObject owner, RigidBodyKind kind, ref bool meshPending)
    {
        if (spec.Kind != PhysicsColliderKind.Mesh)
            return true;
        if (spec.Mesh is null || spec.Mesh.Indices.Length < 3)
        {
            if (MeshLoadPending?.Invoke(owner) == true)
                meshPending = true;
            else
                WarnOnce(owner, $"MeshCollider on '{owner.Name}' has no usable mesh. Check its MeshRenderer and mesh asset.");
            return false;
        }
        if (kind != RigidBodyKind.Dynamic || spec.Convex)
            return true;
        WarnOnce(owner, $"RigidBody on '{owner.Name}' is dynamic but has a triangle MeshCollider; enable Convex on it or use another collider.");
        return false;
    }

    private List<PhysicsColliderSpec> CollectSpecs(GameObject gameObject, RigidBodyKind kind, out bool meshPending)
    {
        meshPending = false;
        Vector3 scale = gameObject.Transform.Scale;
        scale = new Vector3(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z));
        List<PhysicsColliderSpec> specs = [];
        foreach (Collider collider in gameObject.Components.OfType<Collider>())
        {
            if (!collider.IsActiveInHierarchy)
                continue;
            PhysicsColliderSpec spec = collider.CreateSpec(scale, MeshDataResolver);
            if (CanSimulate(spec, gameObject, kind, ref meshPending))
                specs.Add(spec with { Layer = Math.Clamp(collider.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1) });
        }
        CollectDescendantColliders(gameObject, gameObject, specs, kind, ref meshPending);
        CollectWheelSpecs(gameObject, specs);
        return specs;
    }

    private void CollectDescendantColliders(GameObject node, GameObject root, List<PhysicsColliderSpec> specs, RigidBodyKind kind, ref bool meshPending)
    {
        foreach (GameObject child in node.Children)
        {
            if (!child.IsActiveInHierarchy)
                continue;
            if (child.GetComponent<Rigidbody>() is not null)
                continue;
            foreach (Collider collider in child.Components.OfType<Collider>())
            {
                if (!collider.IsActiveInHierarchy)
                    continue;
                Vector3 childScale = new(
                    MathF.Abs(child.Transform.Scale.X),
                    MathF.Abs(child.Transform.Scale.Y),
                    MathF.Abs(child.Transform.Scale.Z));
                PhysicsColliderSpec spec = collider.CreateSpec(childScale, MeshDataResolver);
                if (!CanSimulate(spec, child, kind, ref meshPending))
                    continue;
                Matrix4x4 relative = RelativeMatrix(child, root);
                relative.Decompose(out _, out Quaternion childRotation, out Vector3 childCenter);
                Vector3 localCenter = childCenter + childRotation.Rotate(spec.Center);
                Quaternion localRotation = childRotation * spec.Rotation;
                specs.Add(new PhysicsColliderSpec(
                    spec.Kind, localCenter, localRotation, spec.Size, spec.Radius, spec.MeshKey, spec.Mesh,
                    spec.WeightScale, spec.Length, Math.Clamp(collider.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1),
                    spec.Convex));
            }
            CollectDescendantColliders(child, root, specs, kind, ref meshPending);
        }
    }

    private static Matrix4x4 RelativeMatrix(GameObject child, GameObject root) =>
        ReferenceEquals(child, root)
            ? Matrix4x4.Identity
            : RelativeMatrix(child.Parent ?? root, root) * child.Transform.LocalMatrix;

    private void CollectWheelSpecs(GameObject gameObject, List<PhysicsColliderSpec> specs)
    {
        foreach (GameObject child in gameObject.Children)
        {
            if (!child.IsActiveInHierarchy)
                continue;
            foreach (WheelCollider wheel in child.Components.OfType<WheelCollider>())
            {
                if (!wheel.IsActiveInHierarchy || wheel.Radius <= 0f)
                    continue;
                float neutralTravel = WheelCollider.ComputeNeutralTravel(wheel.SuspensionDistance, wheel.Frequency, MathF.Abs(Gravity.Y));
                Vector3 cylinderCenter = wheel.LocalAnchor + new Vector3(0f, neutralTravel, 0f);
                specs.Add(new PhysicsColliderSpec(
                    PhysicsColliderKind.Cylinder,
                    cylinderCenter,
                    Quaternion.FromAxisAngle(new Vector3(0f, 0f, 1f), -MathF.PI * 0.5f),
                    Vector3.Zero,
                    wheel.Radius,
                    string.Empty,
                    null,
                    0.15f,
                    MathF.Max(wheel.Width, 0.05f),
                    Math.Clamp(wheel.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1), SuspensionWheel: true));
            }
        }
    }

    private static bool UsesRemotePhysics(GameObject gameObject, NetworkManager manager)
    {
        if (manager.Mode == NetworkMode.Offline)
            return false;

        for (GameObject? current = gameObject; current is not null; current = current.Parent)
        {
            if (current.GetComponent<NetworkIdentity>() is not { Enabled: true } identity)
                continue;
            var transform = current.GetComponent<NetworkTransform>();
            if (transform is { Enabled: true, OwnerSimulatesPhysics: true })
                return identity.OwnerId == 0 ? manager.Mode == NetworkMode.Client : identity.OwnerId != manager.LocalPlayerId;
            if (manager.Mode == NetworkMode.Client && !manager.ClientPrediction && (transform is { Enabled: true, ServerSimulatesPhysics: true }
                || current.GetComponent<NetworkRigidbody>() is { Enabled: true }))
                return true;
        }
        return false;
    }

    private static bool HasRigidBodyAncestor(GameObject gameObject)
    {
        for (GameObject? current = gameObject.Parent; current is not null; current = current.Parent)
            if (current.GetComponent<Rigidbody>() is not null)
                return true;
        return false;
    }

    private int ResolveBodyLayer(GameObject gameObject)
    {
        foreach (Collider collider in gameObject.Components.OfType<Collider>())
        {
            if (!collider.IsActiveInHierarchy)
                continue;
            return Math.Clamp(collider.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1);
        }
        foreach (GameObject child in gameObject.Children)
        {
            if (!child.IsActiveInHierarchy)
                continue;
            if (child.GetComponent<Rigidbody>() is not null)
                continue;
            foreach (Collider collider in child.Components.OfType<Collider>())
            {
                if (!collider.IsActiveInHierarchy)
                    continue;
                return Math.Clamp(collider.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1);
            }
            int descendant = ResolveBodyLayer(child);
            if (descendant != 0)
                return descendant;
        }
        return 0;
    }

    private PhysicsWorld CreateWorld()
    {
        var world = new PhysicsWorld(Gravity);
        for (int i = 0; i < _layerMasks.Length; i++)
            world.SetLayerMask(i, _layerMasks[i]);
        return world;
    }

    public void SetLayerMasks(IReadOnlyList<long> masks)
    {
        for (int i = 0; i < _layerMasks.Length; i++)
        {
            _layerMasks[i] = i < masks.Count ? masks[i] : -1L;
            _world?.SetLayerMask(i, _layerMasks[i]);
        }
    }

    private static string BuildConfigKey(RigidBodyKind kind, IReadOnlyList<PhysicsColliderSpec> specs) =>
        $"{kind}|{string.Join(";", specs.Select(spec => $"{spec.Kind}:{FormatVector(spec.Center)}:{FormatQuaternion(spec.Rotation)}:{FormatVector(spec.Size)}:{FormatFloat(spec.Radius)}:{FormatFloat(spec.Length)}:{FormatFloat(spec.WeightScale)}:{spec.Convex}:{spec.SuspensionWheel}:{spec.MeshKey}:{spec.Layer}"))}";

    private static string FormatFloat(float value) =>
        MathF.Round(value, 4).ToString("R", CultureInfo.InvariantCulture);

    private static string FormatVector(Vector3 value) =>
        $"{FormatFloat(value.X)},{FormatFloat(value.Y)},{FormatFloat(value.Z)}";

    private static string FormatQuaternion(Quaternion value) =>
        $"{FormatFloat(value.X)},{FormatFloat(value.Y)},{FormatFloat(value.Z)},{FormatFloat(value.W)}";

    private void CreateWorldBody(GameObject gameObject, Registration registration, IReadOnlyList<PhysicsColliderSpec> specs, float mass)
    {
        if (specs.Count == 0)
        {
            WarnOnce(gameObject, $"{(registration.RigidBody is null ? "Collider" : "RigidBody")} on '{gameObject.Name}' has no valid collider; object is not simulated.");
            return;
        }
        Quaternion rotation = gameObject.Transform.Rotation;
        bool awake = registration.RigidBody?.InitialAwake ?? true;
        switch (registration.Configuration.Kind)
        {
            case RigidBodyKind.Static:
                registration.Static = _world!.AddStatic(gameObject.Transform.Position, rotation, specs);
                _world.SetStaticCollisionEnabled(registration.Static, registration.RigidBody?.DetectCollisions ?? true);
                break;
            case RigidBodyKind.Kinematic:
                registration.Body = _world!.AddKinematic(gameObject.Transform.Position, rotation, specs);
                break;
            default:
                registration.Body = _world!.AddDynamic(gameObject.Transform.Position, rotation, specs, mass, out Vector3 centerOfMassOffset);
                registration.CenterOfMassOffset = centerOfMassOffset;
                break;
        }
        registration.Generation++;
        registration.HasBody = true;
        registration.Mass = mass;
        if (registration.Configuration.Kind != RigidBodyKind.Static)
        {
            _world!.ConfigureBody(registration.Body, registration.RigidBody?.Settings ?? RigidbodySettings.Default);
            _world.SetBodyAwake(registration.Body, awake);
        }
        if (registration.RigidBody is not null)
        {
            registration.RigidBody.Body = registration.Body;
            registration.RigidBody.Static = registration.Static;
            registration.RigidBody.World = _world;
            registration.RigidBody.HasBody = true;
        }
        SetPreviousPose(gameObject, registration);
        CaptureTransform(gameObject, registration);
        registration.RenderPosition = gameObject.Transform.Position;
        registration.RenderRotation = gameObject.Transform.Rotation;
    }

    private void WarnOnce(GameObject gameObject, string message)
    {
        if (_warnedBodies.Add((gameObject.Id, message)))
            _log?.Warning(message);
    }

    private static void CaptureTransform(GameObject gameObject, Registration registration)
    {
        registration.Position = gameObject.Transform.Position;
        registration.Rotation = gameObject.Transform.Rotation;
    }

    private void SetPreviousPose(GameObject gameObject, Registration registration)
    {
        if (registration.Configuration.Kind == RigidBodyKind.Dynamic && registration.HasBody)
        {
            Quaternion rotation = _world!.GetBodyRotation(registration.Body);
            registration.PreviousRotation = rotation;
            registration.PreviousPosition = _world.GetBodyPosition(registration.Body) - rotation.Rotate(registration.CenterOfMassOffset);
        }
        else
        {
            gameObject.Transform.ClearRenderPose();
            registration.PreviousPosition = gameObject.Transform.Position;
            registration.PreviousRotation = gameObject.Transform.Rotation;
        }
    }

    private void RemoveWorldBody(GameObject gameObject, Registration registration)
    {
        gameObject.Transform.ClearRenderPose();
        if (registration.RigidBody is not null)
        {
            registration.RigidBody.HasBody = false;
            registration.RigidBody.World = null;
        }
        if (!registration.HasBody || _world is null)
            return;
        if (registration.Configuration.Kind == RigidBodyKind.Static)
            _world.RemoveStatic(registration.Static);
        else
            _world.RemoveBody(registration.Body);
        registration.HasBody = false;
    }

    private void ReadBackTransforms()
    {
        foreach ((GameObject gameObject, Registration registration) in _bodies)
        {
            if (registration.Configuration.Kind == RigidBodyKind.Static || !registration.HasBody)
                continue;
            Quaternion rotation = _world!.GetBodyRotation(registration.Body);
            gameObject.Transform.Rotation = rotation;
            gameObject.Transform.Position = _world.GetBodyPosition(registration.Body) - rotation.Rotate(registration.CenterOfMassOffset);
        }
        foreach ((GameObject gameObject, Registration registration) in _bodies)
            CaptureTransform(gameObject, registration);
    }

    private void ClearRegistrations()
    {
        ClearTerrainBodies();
        foreach ((GameObject gameObject, Registration registration) in _bodies)
        {
            gameObject.Transform.ClearRenderPose();
            if (registration.RigidBody is null)
                continue;
            registration.RigidBody.HasBody = false;
            registration.RigidBody.World = null;
        }
        _bodies.Clear();
        foreach (Component component in _joints.Keys.ToArray())
            RemoveJointState(component);
        _joints.Clear();
        _jointSignatures.Clear();
        _groundedWheels.Clear();
    }

    public void Shutdown()
    {
        StopNetworking();
        RemoveOfflinePlayer();
        _networkManagers = [];
        ClearRegistrations();
        _world?.Dispose();
        _world = null;
        _attachedScene = null;
        _log?.Information("Physics shut down");
    }
}
