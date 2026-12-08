using BepuPhysics;
using System.Globalization;
using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;
using Engine.Physics.Networking;

namespace Engine.Physics;

public sealed class PhysicsModule : IUpdatableModule, IFixedUpdateModule, IFramePreparationModule
{
    public const string LogCategory = "Physics";

    private readonly Dictionary<GameObject, Registration> _bodies = [];
    private readonly HashSet<(Guid ObjectId, string Message)> _warnedBodies = [];
    private readonly Dictionary<Component, List<ConstraintHandle>> _joints = [];
    private readonly Dictionary<Component, string> _jointSignatures = [];
    private readonly List<WheelCollider> _groundedWheels = [];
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
    public int RemoteNetworkPeerCount => _networkSession?.RemotePeerCount ?? 0;
    public Func<GameObject, PhysicsMeshData?>? MeshDataResolver { get; set; }
    public Func<AssetReference, PrefabAsset>? PlayerPrefabResolver { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public int? NetworkPortOverride { get; set; }
    public float RenderInterpolationAlpha { get; private set; } = 1f;
    public bool IsWorldInitialized => _world is not null;

    public PhysicsWorld World => _world ?? throw new InvalidOperationException("Physics module is not initialized.");

    public bool TryGetBodyHandle(GameObject gameObject, out BodyHandle body, bool synchronize = true)
    {
        body = default;
        if (synchronize || !_bodies.ContainsKey(gameObject))
            Synchronize();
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
        _networkManagers = scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>()).ToArray();
        if (_world is not null)
        {
            _world.Dispose();
            _world = new PhysicsWorld(Gravity);
        }
    }

    public void Initialize(IEngineContext context)
    {
        _log = context.Logging.CreateLogger(LogCategory);
        ComponentRegistry.RegisterGlobal(() => new Rigidbody());
        ComponentRegistry.RegisterGlobal(() => new BoxCollider());
        ComponentRegistry.RegisterGlobal(() => new SphereCollider());
        ComponentRegistry.RegisterGlobal(() => new CapsuleCollider());
        ComponentRegistry.RegisterGlobal(() => new MeshCollider());
        ComponentRegistry.RegisterGlobal(() => new FixedJoint());
        ComponentRegistry.RegisterGlobal(() => new HingeJoint());
        ComponentRegistry.RegisterGlobal(() => new SpringJoint());
        ComponentRegistry.RegisterGlobal(() => new CharacterJoint());
        ComponentRegistry.RegisterGlobal(() => new ConfigurableJoint());
        ComponentRegistry.RegisterGlobal(() => new ConstantForce());
        ComponentRegistry.RegisterGlobal(() => new WheelCollider());
        ComponentRegistry.RegisterGlobal(() => new CharacterController());
        _world = new PhysicsWorld(Gravity);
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
                gameObject.Transform.SetRenderPose(registration.PreviousPosition, registration.PreviousRotation);
                registration.RenderPosition = Vector3.Lerp(registration.PreviousPosition, gameObject.Transform.Position, RenderInterpolationAlpha);
                registration.RenderRotation = Quaternion.Slerp(registration.PreviousRotation, gameObject.Transform.Rotation, RenderInterpolationAlpha);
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
        if (_networkSession is { } running && (!ReferenceEquals(running.Manager, current) || running.Mode != current.Mode))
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

    public void FixedUpdate(in FrameTime frameTime)
    {
        if (_world is null || _attachedScene is null)
            return;
        SyncBodies();
        if (SimulationActive)
            DoFixedUpdate(frameTime);
    }

    public void SimulateOnce(in FrameTime frameTime)
    {
        if (_world is null || _attachedScene is null)
            return;
        SyncBodies();
        DoFixedUpdate(frameTime);
    }

    private void DoFixedUpdate(in FrameTime frameTime)
    {

        foreach ((GameObject gameObject, Registration registration) in _bodies)
            if (registration.Configuration.Kind == RigidBodyKind.Dynamic && registration.HasBody)
                SetPreviousPose(gameObject, registration);
        float deltaTime = frameTime.FixedDeltaTime;
        ApplyConstantForces(deltaTime);
        ApplyWheelColliders(deltaTime);
        _world!.Step(deltaTime);
        ApplyJointMotors(deltaTime);
        ReadBackTransforms();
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
                wheel.Apply(_world, registration.Body, chassis.Transform, transform, sprungMass, deltaTime);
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
            if (leftWheel.AntiRollStiffness <= 0f)
                continue;
            for (int j = i + 1; j < wheels.Count; j++)
            {
                (WheelCollider rightWheel, _) = wheels[j];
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
                if (bodyA.Value == bodyB.Value)
                    continue;
                active.Add(component);
                string signature = $"{joint.BuildSignature()}|B{bodyA.Value}|B{bodyB.Value}|G{_bodies[gameObject].Generation}|G{_bodies[connected].Generation}";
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
        var network = _networkSession?.Manager;
        if (network is null && SimulationActive)
            network = _networkManagers.FirstOrDefault(manager => manager.Owner is not null
                && manager.IsActiveInHierarchy && manager.Mode != NetworkMode.Offline);
        List<GameObject> active = [];
        foreach (GameObject gameObject in _attachedScene!.EnumerateHierarchy())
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
            List<PhysicsColliderSpec> specs = CollectSpecs(gameObject, kind);
            if (!HasUsableCollider(specs))
            {
                if (_bodies.TryGetValue(gameObject, out Registration? pending))
                {
                    RemoveWorldBody(gameObject, pending);
                    _bodies.Remove(gameObject);
                }
                if (specs.Count == 0)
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

    private static bool HasUsableCollider(List<PhysicsColliderSpec> specs)
    {
        foreach (PhysicsColliderSpec spec in specs)
        {
            if (spec.Kind != PhysicsColliderKind.Mesh || (spec.Mesh is not null && spec.Mesh.Indices.Length >= 3))
                return true;
        }
        return false;
    }

    private List<PhysicsColliderSpec> CollectSpecs(GameObject gameObject, RigidBodyKind kind)
    {
        Vector3 scale = gameObject.Transform.Scale;
        scale = new Vector3(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z));
        List<PhysicsColliderSpec> specs = [];
        foreach (Collider collider in gameObject.Components.OfType<Collider>())
        {
            if (!collider.IsActiveInHierarchy)
                continue;
            PhysicsColliderSpec spec = collider.CreateSpec(scale, MeshDataResolver);
            if (spec.Kind == PhysicsColliderKind.Mesh)
            {
                if (spec.Mesh is null)
                {
                    WarnOnce(gameObject, $"MeshCollider on '{gameObject.Name}' has no mesh to simulate; add a MeshRenderer with a mesh to the object.");
                    continue;
                }
                if (kind == RigidBodyKind.Dynamic && !spec.Convex)
                {
                    WarnOnce(gameObject, $"RigidBody on '{gameObject.Name}' is dynamic but has a triangle MeshCollider; enable Convex on it or use another collider.");
                    continue;
                }
            }
            specs.Add(spec);
        }
        CollectDescendantColliders(gameObject, gameObject, specs);
        CollectWheelSpecs(gameObject, specs);
        return specs;
    }

    private void CollectDescendantColliders(GameObject node, GameObject root, List<PhysicsColliderSpec> specs)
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
                Matrix4x4 relative = RelativeMatrix(child, root);
                relative.Decompose(out _, out Quaternion childRotation, out Vector3 childCenter);
                Vector3 localCenter = childCenter + childRotation.Rotate(spec.Center);
                Quaternion localRotation = childRotation * spec.Rotation;
                specs.Add(new PhysicsColliderSpec(
                    spec.Kind, localCenter, localRotation, spec.Size, spec.Radius, spec.MeshKey, spec.Mesh,
                    spec.WeightScale, spec.Length, Math.Clamp(collider.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1),
                    spec.Convex));
            }
            CollectDescendantColliders(child, root, specs);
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
                    Math.Clamp(wheel.PhysicsLayer, 0, PhysicsLayers.MaxLayers - 1)));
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
            if (manager.Mode == NetworkMode.Client && (transform is { Enabled: true, ServerSimulatesPhysics: true }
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

    public void SetLayerMasks(IReadOnlyList<long> masks)
    {
        if (_world is null || masks is null)
            return;
        for (int i = 0; i < masks.Count && i < PhysicsLayers.MaxLayers; i++)
            _world.SetLayerMask(i, masks[i]);
    }

    private static string BuildConfigKey(RigidBodyKind kind, IReadOnlyList<PhysicsColliderSpec> specs) =>
        $"{kind}|{string.Join(";", specs.Select(spec => $"{spec.Kind}:{FormatVector(spec.Center)}:{FormatQuaternion(spec.Rotation)}:{FormatVector(spec.Size)}:{FormatFloat(spec.Radius)}:{spec.MeshKey}:{spec.Layer}"))}";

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
