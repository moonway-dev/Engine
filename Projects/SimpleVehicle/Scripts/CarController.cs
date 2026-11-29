using Engine.Mathematics;
using Engine.Platform;
using Engine.Physics;
using Engine.Scene;
using Engine.Scripting;

public sealed class CarController : ScriptBehaviour
{
    public float MotorTorque = 1800f;
    public float ReverseTorque = 1200f;
    [InspectorRange(20f, 260f)]
    public float MaxSpeedKmh = 190f;
    [InspectorRange(100f, 20000f)]
    public float BrakeTorque = 5200f;
    [InspectorRange(0f, 1f)]
    public float FrontBrakeBias = 0.62f;
    [InspectorRange(100f, 20000f)]
    public float HandbrakeTorque = 6800f;
    [InspectorRange(0f, 1f)]
    public float HandbrakeFrontBrakeFraction = 0.12f;
    [InspectorRange(0.05f, 1f)]
    public float HandbrakeRearGrip = 0.28f;
    [InspectorRange(5f, 45f)]
    public float MaxSteerDegrees = 38f;
    [InspectorRange(2f, 30f)]
    public float HighSpeedSteerDegrees = 9f;
    [InspectorRange(20f, 260f)]
    public float SteerFadeSpeedKmh = 170f;
    [InspectorRange(1f, 12f)]
    public float SteeringRate = 6.5f;
    [InspectorRange(0f, 20f)]
    public float Downforce = 2.2f;
    [InspectorRange(0f, 5f)]
    public float DragCoefficient = 0.65f;
    [InspectorRange(0f, 3f)]
    public float AirStabilization = 2.5f;
    [InspectorRange(0f, 6f)]
    public float AirPitchAuthority = 2.6f;
    [InspectorRange(0f, 6f)]
    public float AirRollAuthority = 2.6f;
    [InspectorRange(0f, 1f)]
    public float EngineBrakingFraction = 0.05f;
    public bool AllWheelDrive;
    [InspectorRange(1f, 15f)]
    public float BurnoutTorqueMultiplier = 8f;
    [InspectorRange(0.2f, 10f)]
    public float BurnoutBuildupTime = 2.5f;
    [InspectorRange(0f, 10f)]
    public float BurnoutYawAuthority = 3.2f;
    [InspectorRange(100f, 30000f)]
    public float BurnoutHoldBrakeTorque = 20000f;
    [InspectorRange(0.5f, 10f)]
    public float BurnoutEntrySpeedKmh = 4f;
    public KeyCode HandbrakeKey = KeyCode.Space;

    private WheelCollider[] _wheels = [];
    private float _steer;
    private float _airborneTime;
    private float _throttle;
    private float _steeringInput;
    private bool _handbrake;
    private bool _burnoutComboWasActive;
    private bool _stationaryBurnout;
    private float _burnoutCharge;

    public override void OnStart()
    {
        _wheels = [.. Owner.GetComponentsInChildren<WheelCollider>()];
    }

    public override void OnUpdate()
    {
        _throttle = MathUtil.Clamp(ScriptInput.GetAxis("Vertical"), -1f, 1f);
        _steeringInput = MathUtil.Clamp(ScriptInput.GetAxis("Horizontal"), -1f, 1f);
        _handbrake = ScriptInput.IsKeyDown(HandbrakeKey);
    }

    public override void OnDisable()
    {
        _throttle = 0f;
        _steeringInput = 0f;
        _handbrake = false;
        _burnoutComboWasActive = false;
        _stationaryBurnout = false;
        _burnoutCharge = 0f;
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
        if (_wheels.Length == 0 || !ScriptPhysics.HasBody(Owner))
            return;
        float throttle = _throttle;
        float steerInput = _steeringInput;
        bool handbrake = _handbrake;
        float deltaTime = ScriptTime.FixedDeltaTime;
        if (MathF.Abs(throttle) > MathUtil.Epsilon || handbrake)
            ScriptPhysics.Wake(Owner);

        Vector3 velocity = ScriptPhysics.GetLinearVelocity(Owner);
        float forwardSpeed = Vector3.Dot(velocity, Transform.Forward);
        float speedKmh = MathF.Abs(forwardSpeed) * 3.6f;
        bool burnoutRequested = handbrake && throttle > 0.1f;
        if (!burnoutRequested)
        {
            _stationaryBurnout = false;
        }
        else if (!_burnoutComboWasActive)
        {
            _stationaryBurnout = speedKmh <= BurnoutEntrySpeedKmh;
        }
        _burnoutComboWasActive = burnoutRequested;
        bool burnout = _stationaryBurnout;

        if (burnout)
        {
            float buildupRate = 1f / MathF.Max(BurnoutBuildupTime, 0.05f);
            _burnoutCharge = MathUtil.MoveTowards(_burnoutCharge, 1f, buildupRate * throttle * deltaTime);
        }
        else
        {
            _burnoutCharge = MathUtil.MoveTowards(_burnoutCharge, 0f, 2.5f * deltaTime);
        }

        float steerFade = MathUtil.Clamp(speedKmh / MathF.Max(SteerFadeSpeedKmh, 1f), 0f, 1f);
        float steerLock = MathUtil.Lerp(MaxSteerDegrees, HighSpeedSteerDegrees, steerFade);
        float maxSteerStep = SteeringRate * MaxSteerDegrees * deltaTime;
        _steer = MathUtil.MoveTowards(_steer, steerInput * steerLock, maxSteerStep);

        bool reversing = throttle < 0f && forwardSpeed < 1.5f;
        bool braking = (throttle < 0f && forwardSpeed >= 1.5f) || (throttle > 0f && forwardSpeed < -1.5f);
        float speedLimit = MathUtil.Clamp(1f - speedKmh / MathF.Max(MaxSpeedKmh, 1f), 0f, 1f);
        float driveTorque = (reversing ? ReverseTorque : MotorTorque) * throttle * speedLimit;
        float frontBrake = braking ? BrakeTorque * FrontBrakeBias : 0f;
        float rearBrake = braking ? BrakeTorque * (1f - FrontBrakeBias) : 0f;

        float currentBurnoutMultiplier = MathUtil.Lerp(1f, BurnoutTorqueMultiplier, _burnoutCharge);
        float currentBurnoutRearGrip = MathUtil.Lerp(0.6f, HandbrakeRearGrip * 0.4f, _burnoutCharge);

        foreach (WheelCollider wheel in _wheels)
        {
            bool front = wheel.LocalAnchor.Z < 0f;
            wheel.SteerAngle = front ? _steer : 0f;
            wheel.LateralGrip = 1f;
            wheel.MotorTorque = 0f;
            wheel.BrakeTorque = 0f;
            wheel.SpinInPlace = false;
            if (burnoutRequested)
            {
                if (burnout)
                {
                    if (front)
                    {
                        wheel.BrakeTorque = BurnoutHoldBrakeTorque;
                    }
                    else
                    {
                        wheel.MotorTorque = driveTorque * currentBurnoutMultiplier;
                        wheel.SpinInPlace = true;
                        wheel.LateralGrip = currentBurnoutRearGrip;
                    }
                }
                else
                {
                    bool burnoutDriven = AllWheelDrive || !front;
                    if (burnoutDriven)
                        wheel.MotorTorque = driveTorque;
                    if (!front)
                        wheel.LateralGrip = HandbrakeRearGrip;
                }
                continue;
            }
            if (handbrake)
            {
                if (front)
                {
                    wheel.BrakeTorque = BrakeTorque * HandbrakeFrontBrakeFraction;
                }
                else
                {
                    wheel.BrakeTorque = HandbrakeTorque;
                    wheel.LateralGrip = HandbrakeRearGrip;
                }
                continue;
            }
            if (braking)
            {
                wheel.BrakeTorque = front ? frontBrake : rearBrake;
                continue;
            }
            bool driven = AllWheelDrive || !front;
            if (driven && MathF.Abs(driveTorque) > MathUtil.Epsilon)
            {
                wheel.MotorTorque = driveTorque;
            }
            else if (driven && MathF.Abs(throttle) < MathUtil.Epsilon)
            {
                wheel.BrakeTorque = BrakeTorque * EngineBrakingFraction;
            }
            else if (MathF.Abs(throttle) < MathUtil.Epsilon && speedKmh < 3f)
            {
                wheel.BrakeTorque = BrakeTorque * 0.08f;
            }
        }

        if (burnout && _wheels.Any(w => w.IsGrounded))
        {
            float inertiaEstimate = ScriptPhysics.GetMass(Owner) * 1.8f;
            float spinFactor = MathUtil.Lerp(0.35f, 1f, _burnoutCharge);
            float yawDirection = -steerInput;
            Vector3 yawImpulse = Transform.Up * (yawDirection * BurnoutYawAuthority * spinFactor * inertiaEstimate * deltaTime);
            ScriptPhysics.AddAngularImpulse(Owner, yawImpulse);
        }

        float speed = velocity.Length;
        Vector3 extraForce = Transform.Up * (-speed * speed * Downforce) - velocity * (speed * DragCoefficient);
        ScriptPhysics.AddImpulse(Owner, extraForce * deltaTime);

        _airborneTime = _wheels.All(w => !w.IsGrounded) ? _airborneTime + deltaTime : 0f;
        if (_airborneTime > 0.25f)
        {
            float inertiaEstimate = ScriptPhysics.GetMass(Owner) * 1.8f;
            Vector3 angularVelocity = ScriptPhysics.GetAngularVelocity(Owner);
            ScriptPhysics.AddAngularImpulse(Owner, -angularVelocity * (inertiaEstimate * AirStabilization * deltaTime));
            Vector3 pitchAxis = Transform.Right;
            Vector3 rollAxis = Transform.Forward;
            ScriptPhysics.AddAngularImpulse(Owner, pitchAxis * (-throttle * AirPitchAuthority * inertiaEstimate * deltaTime));
            ScriptPhysics.AddAngularImpulse(Owner, rollAxis * (-steerInput * AirRollAuthority * inertiaEstimate * deltaTime));
        }
    }
}