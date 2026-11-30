using System.Linq;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Platform;
using Engine.Scene;
using Engine.Scripting;

public sealed class CarController : ScriptBehaviour
{
    [InspectorRange(100f, 12000f)]
    public float MotorTorque = 3800f;
    [InspectorRange(100f, 8000f)]
    public float ReverseTorque = 2300f;
    [InspectorRange(20f, 350f)]
    public float MaxSpeedKmh = 265f;
    [InspectorRange(100f, 25000f)]
    public float BrakeTorque = 7800f;
    [InspectorRange(0f, 1f)]
    public float FrontBrakeBias = 0.65f;
    [InspectorRange(100f, 35000f)]
    public float HandbrakeTorque = 9200f;
    [InspectorRange(0f, 1f)]
    public float HandbrakeFrontBrakeFraction = 0.1f;
    [InspectorRange(0.05f, 1f)]
    public float HandbrakeRearGrip = 0.22f;
    [InspectorRange(5f, 50f)]
    public float MaxSteerDegrees = 44f;
    [InspectorRange(2f, 35f)]
    public float HighSpeedSteerDegrees = 13f;
    [InspectorRange(20f, 350f)]
    public float SteerFadeSpeedKmh = 200f;
    [InspectorRange(1f, 25f)]
    public float SteeringRate = 16f;
    [InspectorRange(0f, 25f)]
    public float Downforce = 3.2f;
    [InspectorRange(0f, 5f)]
    public float DragCoefficient = 0.38f;
    [InspectorRange(0f, 4f)]
    public float AirStabilization = 2.4f;
    [InspectorRange(0f, 8f)]
    public float AirPitchAuthority = 3f;
    [InspectorRange(0f, 8f)]
    public float AirRollAuthority = 3.2f;
    [InspectorRange(0f, 1f)]
    public float EngineBrakingFraction = 0.025f;

    public bool AllWheelDrive;

    [InspectorRange(0.5f, 6f)]
    public float BurnoutTorqueMultiplier = 1.35f;
    [InspectorRange(0.2f, 8f)]
    public float BurnoutTurnTorque = 1.85f;
    [InspectorRange(0f, 5f)]
    public float BurnoutPivotForwardOffset = 2f;
    [InspectorRange(0.2f, 3.5f)]
    public float BurnoutMaxYawRate = 1.15f;
    [InspectorRange(100f, 35000f)]
    public float BurnoutHoldBrakeTorque = 28000f;
    [InspectorRange(0.5f, 20f)]
    public float BurnoutEntrySpeedKmh = 9f;
    [InspectorRange(0.02f, 1.5f)]
    public float BurnoutRearGrip = 0.28f;
    [InspectorRange(0.2f, 2.5f)]
    public float BurnoutFrontLateralGrip = 1.85f;
    [InspectorRange(0.2f, 5f)]
    public float BurnoutSpinUpTime = 1.4f;

    [InspectorRange(1f, 4f)]
    public float PostBurnoutLaunchMultiplier = 2.1f;
    [InspectorRange(0.1f, 3f)]
    public float PostBurnoutLaunchDuration = 1.1f;
    [InspectorRange(0f, 20f)]
    public float PostBurnoutLaunchAccel = 9.5f;

    public KeyCode HandbrakeKey = KeyCode.Space;
    public KeyCode BurnoutForwardKey = KeyCode.W;
    public KeyCode BurnoutReverseKey = KeyCode.S;

    private WheelCollider[] _wheels = [];
    private float _steer;
    private float _airborneTime;
    private float _throttle;
    private float _steeringInput;
    private bool _handbrake;
    private bool _burnoutInput;
    private bool _stationaryBurnout;
    private float _burnoutIntensity;
    private float _burnoutSpin;
    private float _launchBoostTimer;

    public override void OnStart()
    {
        _wheels = [.. Owner.GetComponentsInChildren<WheelCollider>()];
    }

    public override void OnUpdate()
    {
        _burnoutInput = Input.IsKeyDown(BurnoutForwardKey) &&
                        Input.IsKeyDown(BurnoutReverseKey);
        _throttle = _burnoutInput ? 1f : MathUtil.Clamp(Input.GetAxis("Vertical"), -1f, 1f);
        _steeringInput = MathUtil.Clamp(Input.GetAxis("Horizontal"), -1f, 1f);
        _handbrake = Input.IsKeyDown(HandbrakeKey);
    }

    public override void OnDisable()
    {
        _throttle = 0f;
        _steeringInput = 0f;
        _handbrake = false;
        _burnoutInput = false;
        _stationaryBurnout = false;
        _burnoutIntensity = 0f;
        _burnoutSpin = 0f;
        _launchBoostTimer = 0f;
        _steer = 0f;

        foreach (WheelCollider wheel in _wheels)
        {
            wheel.MotorTorque = 0f;
            wheel.BrakeTorque = 0f;
            wheel.SteerAngle = 0f;
            wheel.LateralGrip = 1f;
            wheel.SpinInPlace = false;
        }
    }

    public override void OnFixedUpdate()
    {
        if (_wheels.Length == 0 || !Physics.HasBody(Owner))
            return;

        float deltaTime = Time.FixedDeltaTime;
        float throttle = _throttle;
        float steerInput = _steeringInput;
        bool handbrake = _handbrake;

        if (MathF.Abs(throttle) > MathUtil.Epsilon || handbrake || _burnoutInput || MathF.Abs(steerInput) > MathUtil.Epsilon || _launchBoostTimer > 0f)
            Physics.Wake(Owner);

        Vector3 velocity = Physics.GetLinearVelocity(Owner);
        float forwardSpeed = Vector3.Dot(velocity, Transform.Forward);
        float speedKmh = MathF.Abs(forwardSpeed) * 3.6f;

        bool wasBurnout = _stationaryBurnout;
        if (!_burnoutInput)
            _stationaryBurnout = false;
        else if (!_stationaryBurnout && speedKmh <= BurnoutEntrySpeedKmh)
            _stationaryBurnout = true;

        bool burnout = _burnoutInput && _stationaryBurnout;

        if (burnout)
        {
            _burnoutIntensity = MathUtil.MoveTowards(_burnoutIntensity, 1f, 2.2f * deltaTime);
            _burnoutSpin = MathUtil.MoveTowards(_burnoutSpin, 1f, deltaTime / MathF.Max(BurnoutSpinUpTime, 0.05f));
            _launchBoostTimer = PostBurnoutLaunchDuration * MathUtil.Lerp(0.45f, 1f, _burnoutIntensity);
        }
        else
        {
            if (wasBurnout && throttle > 0.1f && _launchBoostTimer > 0f)
                _launchBoostTimer = MathF.Max(_launchBoostTimer, PostBurnoutLaunchDuration * 0.75f);
            else if (throttle <= 0.05f || forwardSpeed < -1f)
                _launchBoostTimer = MathUtil.MoveTowards(_launchBoostTimer, 0f, 3f * deltaTime);

            _burnoutIntensity = MathUtil.MoveTowards(_burnoutIntensity, 0f, 4f * deltaTime);
            _burnoutSpin = MathUtil.MoveTowards(_burnoutSpin, 0f, 3f * deltaTime);
        }

        float launchFactor = (!burnout && throttle > 0.1f && _launchBoostTimer > 0f)
            ? MathUtil.Clamp(_launchBoostTimer / MathF.Max(PostBurnoutLaunchDuration, 0.05f), 0f, 1f)
            : 0f;

        if (launchFactor > 0f)
            _launchBoostTimer = MathF.Max(0f, _launchBoostTimer - deltaTime);

        float steerFade = MathUtil.Clamp(speedKmh / MathF.Max(SteerFadeSpeedKmh, 1f), 0f, 1f);
        float steerLock = MathUtil.Lerp(MaxSteerDegrees, HighSpeedSteerDegrees, steerFade);
        float targetSteer = burnout ? steerInput * MaxSteerDegrees : steerInput * steerLock;
        _steer = MathUtil.MoveTowards(_steer, targetSteer, SteeringRate * MaxSteerDegrees * deltaTime);

        bool reversing = throttle < 0f && forwardSpeed < 1.5f;
        bool braking = (throttle < 0f && forwardSpeed >= 1.5f) ||
                       (throttle > 0f && forwardSpeed < -1.5f);
        float speedLimit = MathUtil.Clamp(1f - speedKmh / MathF.Max(MaxSpeedKmh, 1f), 0f, 1f);
        float launchTorqueScale = 1f + (PostBurnoutLaunchMultiplier - 1f) * launchFactor;
        float driveTorque = (reversing ? ReverseTorque : MotorTorque) * throttle * speedLimit * launchTorqueScale;

        foreach (WheelCollider wheel in _wheels)
        {
            bool front = wheel.LocalAnchor.Z < 0f;
            wheel.SteerAngle = front ? _steer : 0f;
            wheel.LateralGrip = front ? 1.05f : 1f;
            wheel.MotorTorque = 0f;
            wheel.BrakeTorque = 0f;
            wheel.SpinInPlace = false;

            if (_burnoutInput && !burnout)
            {
                wheel.BrakeTorque = front ? BrakeTorque * 1.15f : BrakeTorque * 0.75f;
                continue;
            }

            if (burnout)
            {
                if (front)
                {
                    wheel.BrakeTorque = BurnoutHoldBrakeTorque;
                    wheel.LateralGrip = BurnoutFrontLateralGrip;
                }
                else
                {
                    wheel.MotorTorque = driveTorque * BurnoutTorqueMultiplier * _burnoutSpin;
                    wheel.SpinInPlace = true;
                    wheel.LateralGrip = BurnoutRearGrip;
                }
                continue;
            }

            if (handbrake)
            {
                wheel.BrakeTorque = front ? BrakeTorque * HandbrakeFrontBrakeFraction : HandbrakeTorque;
                if (!front)
                    wheel.LateralGrip = HandbrakeRearGrip;
                continue;
            }

            if (braking)
            {
                wheel.BrakeTorque = front ? BrakeTorque * FrontBrakeBias : BrakeTorque * (1f - FrontBrakeBias);
                continue;
            }

            bool driven = AllWheelDrive || !front;
            if (driven && MathF.Abs(driveTorque) > MathUtil.Epsilon)
            {
                wheel.MotorTorque = driveTorque;
                if (!front && launchFactor > 0f)
                    wheel.LateralGrip = MathUtil.Lerp(1f, 1.35f, launchFactor);
            }
            else if (driven && MathF.Abs(throttle) < MathUtil.Epsilon)
            {
                wheel.BrakeTorque = BrakeTorque * EngineBrakingFraction;
            }
            else if (MathF.Abs(throttle) < MathUtil.Epsilon && speedKmh < 3f)
            {
                wheel.BrakeTorque = BrakeTorque * 0.1f;
            }
        }

        float mass = Physics.GetMass(Owner);

        if (launchFactor > 0f && _wheels.Any(w => !w.SpinInPlace && w.IsGrounded))
        {
            float launchImpulse = PostBurnoutLaunchAccel * launchFactor * throttle * mass * deltaTime;
            Physics.AddImpulse(Owner, Transform.Forward * launchImpulse);
        }

        if (burnout && _wheels.Any(w => w.IsGrounded))
        {
            float inertiaEstimate = mass * 2.1f;
            Vector3 up = Transform.Up;
            float currentYawRate = Vector3.Dot(Physics.GetAngularVelocity(Owner), up);
            float targetYawRate = -steerInput * BurnoutMaxYawRate;
            float desiredYawAccel = MathUtil.Clamp((targetYawRate - currentYawRate) * BurnoutTurnTorque, -BurnoutTurnTorque * 2f, BurnoutTurnTorque * 2f);
            Physics.AddAngularImpulse(Owner, up * (desiredYawAccel * inertiaEstimate * deltaTime));

            float pivotDistance = GetFrontAxleDistance() + BurnoutPivotForwardOffset;
            Vector3 pivotWorld = Transform.Position + Transform.Forward * pivotDistance;
            Vector3 offsetFromPivot = Transform.Position - pivotWorld;
            float controlledYawRate = currentYawRate + desiredYawAccel * deltaTime;
            Vector3 expectedCenterVelocity = Cross(up * controlledYawRate, offsetFromPivot);
            Vector3 centerError = expectedCenterVelocity - velocity;
            Vector3 lateralCenterError = centerError - Transform.Forward * Vector3.Dot(centerError, Transform.Forward);
            if (lateralCenterError.Length > 3.5f && lateralCenterError.Length > MathUtil.Epsilon)
                lateralCenterError = lateralCenterError.Normalized * 3.5f;

            Physics.AddImpulse(Owner, lateralCenterError * (mass * MathUtil.Clamp(deltaTime * 5f, 0f, 1f)));
        }

        float speed = velocity.Length;
        Vector3 extraForce = Transform.Up * (-speed * speed * Downforce) - velocity * (speed * DragCoefficient);
        Physics.AddImpulse(Owner, extraForce * deltaTime);

        _airborneTime = _wheels.All(w => !w.IsGrounded) ? _airborneTime + deltaTime : 0f;
        if (_airborneTime > 0.2f)
        {
            float inertiaEstimate = mass * 1.8f;
            Vector3 angularVelocity = Physics.GetAngularVelocity(Owner);
            Physics.AddAngularImpulse(Owner, -angularVelocity * (inertiaEstimate * AirStabilization * deltaTime));
            Physics.AddAngularImpulse(Owner, Transform.Right * (-throttle * AirPitchAuthority * inertiaEstimate * deltaTime));
            Physics.AddAngularImpulse(Owner, Transform.Forward * (-steerInput * AirRollAuthority * inertiaEstimate * deltaTime));
        }
    }

    private float GetFrontAxleDistance()
    {
        float sum = 0f;
        int count = 0;
        foreach (WheelCollider wheel in _wheels)
        {
            if (wheel.LocalAnchor.Z < 0f)
            {
                sum += MathF.Abs(wheel.LocalAnchor.Z);
                count++;
            }
        }
        return count > 0 ? sum / count : 1.35f;
    }

    private static Vector3 Cross(Vector3 a, Vector3 b) => new(
        a.Y * b.Z - a.Z * b.Y,
        a.Z * b.X - a.X * b.Z,
        a.X * b.Y - a.Y * b.X);
}