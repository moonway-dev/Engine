using Engine.Mathematics;
using Engine.Scene;
using Engine.Scripting;

public sealed class ChaseCamera : ScriptBehaviour
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;

    public EntityReference Target;
    public Vector3 Offset = new(0f, 3.2f, 8.5f);
    public Vector3 LookOffset = new(0f, 1.4f, 0f);

    [InspectorRange(20f, 240f)]
    public float SpeedFovKmh = 140f;
    [InspectorRange(0f, 25f)]
    public float SpeedFovKick = 10f;
    [InspectorRange(0.5f, 15f)]
    public float OrbitSpeed = 5f;
    [InspectorRange(0.1f, 8f)]
    public float OrbitReturnSpeed = 1.4f;
    [InspectorRange(0f, 5f)]
    public float OrbitIdleDelay = 1.8f;
    [InspectorRange(0.5f, 16f)]
    public float YawFollowSpeed = 8.5f;

    [InspectorRange(-0.5f, 0.5f)]
    public float MinPitch = 0.05f;
    [InspectorRange(0.5f, 1.45f)]
    public float MaxPitch = 1.25f;

    [InspectorRange(0.1f, 1.2f)]
    public float CollisionRadius = 0.45f;
    [InspectorRange(0f, 1f)]
    public float CollisionMargin = 0.22f;
    [InspectorRange(2f, 25f)]
    public float CollisionRecovery = 9f;
    [InspectorRange(0.5f, 4f)]
    public float CollisionProbeHeight = 2.1f;

    [InspectorRange(2f, 12f)]
    public float MinZoomDistance = 4f;
    [InspectorRange(8f, 35f)]
    public float MaxZoomDistance = 20f;
    [InspectorRange(1f, 35f)]
    public float ZoomSpeed = 14f;
    [InspectorRange(1f, 25f)]
    public float ZoomSmooth = 12f;

    private Camera? _camera;
    private float _baseFov;
    private float _orbitYaw;
    private float _orbitPitch;
    private float _orbitIdleTime;
    private float _heading;
    private float _boomDistance;
    private float _zoomDistance;
    private float _targetZoomDistance;
    private Vector3 _previousTarget;
    private bool _initialized;

    public float CurrentYawRadians { get; private set; }

    public override void OnEnable()
    {
        _initialized = false;
        Input.SetCursorLocked(true);
    }

    public override void OnDisable()
    {
        Input.SetCursorLocked(false);
        if (_camera is not null)
            _camera.FieldOfViewY = _baseFov;
        _initialized = false;
    }

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public override void OnStart()
    {
        _camera = Owner.GetComponent<Camera>();
        _baseFov = _camera?.FieldOfViewY ?? MathUtil.DegToRad * 60f;
    }

    public override void OnUpdate()
    {
        if (Scene.FindById(Target.Id) is not { } target)
            return;

        float deltaTime = MathF.Max(Time.DeltaTime, 0f);
        (Vector3 position, Quaternion rotation) = Physics.GetInterpolatedPose(target);
        Vector3 backward = rotation.Rotate(Vector3.Backward);
        float heading = MathF.Atan2(backward.X, backward.Z);
        bool reset = !_initialized || Vector3.Distance(position, _previousTarget) > 20f;

        if (reset)
        {
            _heading = heading;
            _boomDistance = 0f;
            _zoomDistance = MathUtil.Clamp(Offset.Length, MinZoomDistance, MaxZoomDistance);
            _targetZoomDistance = _zoomDistance;
        }
        else
        {
            _heading += AngleDelta(_heading, heading) *
                        Blend(MathF.Max(YawFollowSpeed, 0.1f) * 3.5f, deltaTime);
        }

        UpdateOrbit(deltaTime);
        UpdateZoom(deltaTime);

        float baseDistance = MathF.Max(Offset.Length, 0.1f);
        float distance = MathF.Max(_zoomDistance, 0.1f);
        float yaw = _heading + MathF.Atan2(Offset.X, Offset.Z) + _orbitYaw;
        float basePitch = MathF.Asin(MathUtil.Clamp(Offset.Y / baseDistance, -1f, 1f));
        float pitch = MathUtil.Clamp(basePitch + _orbitPitch, MinPitch, MaxPitch);

        Vector3 offset = new(
            MathF.Sin(yaw) * MathF.Cos(pitch) * distance,
            MathF.Sin(pitch) * distance,
            MathF.Cos(yaw) * MathF.Cos(pitch) * distance);

        Vector3 anchor = position + LookOffset;
        Vector3 desiredCameraPosition = anchor + offset;

        Vector3 probeOrigin = position + rotation.Rotate(Vector3.Up) * CollisionProbeHeight;
        Vector3 cameraVector = desiredCameraPosition - probeOrigin;
        float desiredDistance = cameraVector.Length;
        if (desiredDistance <= MathUtil.Epsilon)
            return;

        Vector3 direction = cameraVector / desiredDistance;
        float allowedDistance = desiredDistance;
        if (Physics.SphereCast(probeOrigin, direction, desiredDistance,
                MathF.Max(CollisionRadius, 0.01f), target) is { } hit)
        {
            allowedDistance = MathUtil.Clamp(
                hit.Distance - MathF.Max(CollisionMargin, 0f),
                0.35f,
                desiredDistance);
        }

        if (reset || allowedDistance < _boomDistance)
            _boomDistance = allowedDistance;
        else
            _boomDistance += (allowedDistance - _boomDistance) *
                             Blend(CollisionRecovery, deltaTime);

        _boomDistance = MathF.Min(_boomDistance, allowedDistance);
        Vector3 finalPosition = probeOrigin + direction * _boomDistance;
        Transform.Position = finalPosition;
        Transform.LookAt(anchor, Vector3.Up);

        if (_camera is not null)
        {
            Vector3 velocity = Physics.GetLinearVelocity(target);
            float speed = velocity.Length * 3.6f;
            float kick = MathUtil.Clamp(speed / MathF.Max(SpeedFovKmh, 1f), 0f, 1f);
            float fov = MathUtil.Clamp(
                _baseFov + kick * SpeedFovKick * MathUtil.DegToRad,
                0.3f,
                2.4f);
            _camera.FieldOfViewY = reset
                ? fov
                : MathUtil.Lerp(_camera.FieldOfViewY, fov, Blend(6f, deltaTime));
        }

        _previousTarget = position;
        _initialized = true;
        CurrentYawRadians = yaw;
    }

    private void UpdateZoom(float deltaTime)
    {
        if (Input.HasWindow && !Input.IsCursorLocked)
            return;
        if (RadioController.CapturesInput)
            return;
        float scroll = Actions.ReadValue("Camera.Zoom") * 0.1f;
        if (MathF.Abs(scroll) > 0.001f)
        {
            _targetZoomDistance = MathUtil.Clamp(
                _targetZoomDistance - scroll * ZoomSpeed,
                MinZoomDistance,
                MaxZoomDistance);
        }

        _zoomDistance = MathUtil.Lerp(
            _zoomDistance,
            _targetZoomDistance,
            Blend(ZoomSmooth, deltaTime));
    }

    private void UpdateOrbit(float deltaTime)
    {
        if (Input.HasWindow && !Input.IsCursorLocked)
            return;
        Vector2 mouse = new(Actions.ReadValue("Camera.LookX"), Actions.ReadValue("Camera.LookY"));
        if (mouse.LengthSquared > 0.01f)
        {
            _orbitIdleTime = 0f;
            _orbitYaw -= mouse.X * 0.003f * OrbitSpeed;
            _orbitPitch = MathUtil.Clamp(_orbitPitch + mouse.Y * 0.003f * OrbitSpeed,
                -0.35f, 1.05f);
        }
        else
        {
            float previousIdle = _orbitIdleTime;
            _orbitIdleTime += deltaTime;
            float returnTime = MathF.Max(_orbitIdleTime - OrbitIdleDelay, 0f) -
                               MathF.Max(previousIdle - OrbitIdleDelay, 0f);
            float decay = MathF.Exp(-MathF.Max(OrbitReturnSpeed, 0f) * returnTime);
            _orbitYaw *= decay;
            _orbitPitch *= decay;
        }

        _orbitYaw = AngleDelta(0f, _orbitYaw);
    }

    private static float Blend(float rate, float deltaTime) =>
        1f - MathF.Exp(-MathF.Max(rate, 0f) * deltaTime);

    private static float AngleDelta(float from, float to)
    {
        float delta = (to - from) % (MathF.PI * 2f);
        if (delta > MathF.PI)
            delta -= MathF.PI * 2f;
        if (delta < -MathF.PI)
            delta += MathF.PI * 2f;
        return delta;
    }
}
