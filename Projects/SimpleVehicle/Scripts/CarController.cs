using System.Linq;
using Engine.Audio;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;

public sealed class CarController : ScriptBehaviour, IReplayableFixedScript
{
    [InspectorAssetDrop("InputActions")]
    public AssetReference InputActions;

    [InspectorRange(100f, 12000f)]
    public float MotorTorque = 3800f;
    [InspectorRange(100f, 8000f)]
    public float ReverseTorque = 2300f;
    [InspectorRange(0f, 1500f)]
    public float EnginePowerKw;
    [InspectorRange(0.5f, 1f)]
    public float DrivetrainEfficiency = 0.86f;
    [InspectorRange(0f, 80f)]
    public float MaxReverseSpeedKmh;
    [InspectorRange(20f, 450f)]
    public float MaxSpeedKmh = 265f;
    [InspectorRange(1f, 8f)]
    public float SpeedLimiterExponent = 1f;
    [InspectorRange(100f, 50000f)]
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
    [InspectorTooltip("Steering wheel node that turns together with the front wheels.")]
    public Transform? SteeringWheel;
    public GameObject? LeftHeadlight;
    public GameObject? RightHeadlight;
    [InspectorTooltip("Local Euler axis the steering wheel spins around.")]
    public Vector3 SteeringWheelAxis = new(0f, 1f, 0f);
    [InspectorRange(1f, 12f)]
    [InspectorTooltip("How many degrees the steering wheel turns per degree of front wheel steer.")]
    public float SteeringWheelRatio = 6f;
    [InspectorRange(0f, 25f)]
    public float Downforce = 3.2f;
    [InspectorRange(0f, 5f)]
    public float DragCoefficient = 0.38f;
    [InspectorRange(0f, 1f)]
    public float EngineBrakingFraction = 0.025f;

    public bool AllWheelDrive;
    [InspectorTooltip("Use the front axle when all-wheel drive is disabled.")]
    public bool FrontWheelDrive;
    [InspectorRange(0.1f, 2f)]
    public float FrontLateralGrip = 1.05f;
    [InspectorRange(0.1f, 2f)]
    public float RearLateralGrip = 1f;
    [InspectorRange(0f, 0.9f)]
    public float SteeringTractionReserve;
    [InspectorRange(0f, 60f)]
    public float SteeringLateralAcceleration;

    [InspectorRange(500f, 3000f)]
    public float IdleRpm = 650f;
    [InspectorRange(2000f, 12000f)]
    public float MaxRpm = 6500f;
    [InspectorRange(0f, 1f)]
    public float EngineVolume = 0.5f;
    [InspectorRange(0.7f, 1.3f)]
    public float EngineSamplePitch = 1f;
    [InspectorRange(20f, 240f)]
    public float ExhaustResonance = 38f;
    [InspectorRange(0f, 2f)]
    public float ExhaustBass = 1f;
    [InspectorRange(0f, 2f)]
    public float ExhaustHarmonics = 1f;
    [InspectorRange(0f, 2f)]
    public float ExhaustPulse = 1f;
    [InspectorRange(200f, 1600f)]
    public float ExhaustFilterHz = 540f;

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

    private NetworkManager? _network;
    private NetworkIdentity? _identity;
    private string _username = "Player";
    private string _inputUsername = string.Empty;
    [RollbackState] private float _remoteAge;
    private IDisposable? _inputSubscription;
    private byte _driveFlags;
    private WheelCollider[] _wheels = [];
    private bool _headlightsOn;
    private bool _headlightKeyDown;
    private bool _respawnKeyDown;
    private bool _respawnRequested;
    private Quaternion _steeringWheelRestRotation = Quaternion.Identity;
    private readonly record struct EngineAudioLayer(AudioSource Source, float Rpm);
    private EngineAudioLayer[] _engineLayers = [];
    private EngineAudioLayer[] _intakeLayers = [];
    private float _layerRpm;
    private float _layerLoad;
    private AudioSource? _audioSource;
    private int _audioSampleRate = 44100;
    [RollbackState] private float _steer;
    [RollbackState] private volatile float _throttle;
    [RollbackState] private float _steeringInput;
    [RollbackState] private bool _handbrake;
    [RollbackState] private bool _burnoutInput;
    [RollbackState] private bool _stationaryBurnout;
    [RollbackState] private float _burnoutIntensity;
    [RollbackState] private float _burnoutSpin;
    [RollbackState] private float _launchBoostTimer;
    [RollbackState] private volatile float _engineRpm = 650f;
    private ParticleSystem[] _tireSmoke = [];
    private float _smokeIntensity;
    private float _smokeApplied = -1f;
    private float _frontSmokeIntensity;
    private float _frontSmokeApplied = -1f;
    private GameObject? _tireMarkGroup;
    private DecalTrail[] _tireTrails = [];
    private Vector3[] _lastTireMarkPositions = [];
    private bool[] _hasLastTireMarkPosition = [];
    private int _nextWheelForTireMark;
    private ParticleCurve? _smokeBaseRate;
    private ParticleCurve? _smokeBaseSpeed;
    private ParticleCurve? _smokeBaseSize;
    private ParticleCurve? _smokeBaseLifetime;
    private ParticleGradient? _smokeBaseColor;

    private float _audioRpm = 650f;
    private float _audioLoad;
    private float _engineCyclePhase;
    private float _engineOscSin;
    private float _engineOscCos = 1f;
    private float _leftLowPass;
    private float _rightLowPass;
    private float _leftMuffler;
    private float _rightMuffler;
    private uint _exhaustNoiseSeed = 0x92D68CA2u;
    private float _exhaustNoise;
    private float _leftBurst, _rightBurst;
    private readonly float[] _exhaustPipeLeft = new float[8192];
    private readonly float[] _exhaustPipeRight = new float[8192];
    private int _exhaustPipePosition;
    private float _exhaustOutputLeft, _exhaustOutputRight;
    private float _exhaustDcLeft, _exhaustDcRight;
    private float _pulseDecay;
    private float _pulseSin1, _pulseCos1;
    private float _pulseSin2, _pulseCos2;
    private float _pulseSin3, _pulseCos3;
    private float _lowPassCoefficient;
    private float _mufflerCoefficient;

    private float _leftRes1Sin, _leftRes1Cos;
    private float _leftRes2Sin, _leftRes2Cos;
    private float _leftRes3Sin, _leftRes3Cos;
    private float _rightRes1Sin, _rightRes1Cos;
    private float _rightRes2Sin, _rightRes2Cos;
    private float _rightRes3Sin, _rightRes3Cos;

    private float _leftAttackTime = 0.0018f;
    private float _rightAttackTime = 0.0018f;
    private float _leftAttackRes1Sin, _leftAttackRes1Cos;
    private float _leftAttackRes2Sin, _leftAttackRes2Cos;
    private float _leftAttackRes3Sin, _leftAttackRes3Cos;
    private float _rightAttackRes1Sin, _rightAttackRes1Cos;
    private float _rightAttackRes2Sin, _rightAttackRes2Cos;
    private float _rightAttackRes3Sin, _rightAttackRes3Cos;

    private static readonly float[] LeftBankAngles = [0f, 180f, 450f, 630f];
    private static readonly float[] RightBankAngles = [90f, 270f, 360f, 540f];
    private static readonly float Sin08 = MathF.Sin(0.08f);
    private static readonly float Cos08 = MathF.Cos(0.08f);
    private static readonly float Sin24 = MathF.Sin(0.24f);
    private static readonly float Cos24 = MathF.Cos(0.24f);
    private static readonly float Sin18 = MathF.Sin(0.18f);
    private static readonly float Cos18 = MathF.Cos(0.18f);
    private static readonly float Sin34 = MathF.Sin(0.34f);
    private static readonly float Cos34 = MathF.Cos(0.34f);
    private static readonly float SinPulse2 = MathF.Sin(0.10f);
    private static readonly float CosPulse2 = MathF.Cos(0.10f);
    private static readonly float SinPulse3 = MathF.Sin(0.20f);
    private static readonly float CosPulse3 = MathF.Cos(0.20f);

    [RollbackState] private int _currentGear = 1;
    [RollbackState] private float _gearShiftTimer;

    private static readonly float[] GearSpeedFractions = [0.23f, 0.43f, 0.68f, 1f];
    private static readonly float[] GearTorqueMultipliers = [1f, 0.90f, 0.82f, 0.75f];

    public int CurrentGear => _currentGear;
public float RpmNormalized => MathUtil.Clamp((_engineRpm - IdleRpm) / MathF.Max(MaxRpm - IdleRpm, 1f), 0f, 1f);

    private InputActionAsset Actions => VehicleInput.Get(Scene, InputActions).Actions;

    public override void OnStart()
    {
        _network = Scene.FindComponent<NetworkManager>();
        _identity = Owner.GetComponent<NetworkIdentity>();
        SubscribeInput();
        _wheels = [.. Owner.GetComponentsInChildren<WheelCollider>()];
        SetHeadlights(false);
        _lastTireMarkPositions = new Vector3[_wheels.Length];
        _hasLastTireMarkPosition = new bool[_wheels.Length];
        if (_wheels.Length > 0)
            EnsureTireMarkTrails();
        if (SteeringWheel is not null)
            _steeringWheelRestRotation = SteeringWheel.LocalRotation;
        _engineLayers = FindEngineLayers("EngineRPM_");
        _intakeLayers = FindEngineLayers("EngineIntake_");
        _layerRpm = IdleRpm;
        _layerLoad = 0f;
        _audioSource = GetComponent<AudioSource>();
        _audioSampleRate = Math.Max(1, _audioSource?.ProceduralSampleRate ?? 44100);
        InitializeAudioCoefficients();
        _engineRpm = IdleRpm;
        _audioRpm = IdleRpm;
        _audioLoad = 0f;
        _engineCyclePhase = 0f;
        _engineOscSin = 0f;
        _engineOscCos = 1f;
        _leftLowPass = 0f;
        _rightLowPass = 0f;
        _leftMuffler = 0f;
        _rightMuffler = 0f;
        ResetExhaustResonators();
        TriggerLeftExhaustPulse();
        _currentGear = 1;
        _gearShiftTimer = 0f;
        _tireSmoke = [.. Owner.GetComponentsInChildren<ParticleSystem>()];
        if (_tireSmoke.Length > 0)
        {
            _smokeBaseRate = _tireSmoke[0].Emission.RateOverTime;
            _smokeBaseSpeed = _tireSmoke[0].Main.StartSpeed;
            _smokeBaseSize = _tireSmoke[0].Main.StartSize;
            _smokeBaseLifetime = _tireSmoke[0].Main.StartLifetime;
            _smokeBaseColor = _tireSmoke[0].Main.StartColor;
        }
        _smokeIntensity = 0f;
        _smokeApplied = -1f;
        _frontSmokeIntensity = 0f;
        _frontSmokeApplied = -1f;
    }

    private void SubscribeInput()
    {
        _inputSubscription?.Dispose();
        _inputSubscription = _network?.SubscribeInput<VehicleCommand>(ReceiveNetworkInput);
    }

    private void ReceiveNetworkInput(NetworkIdentity identity, VehicleCommand input)
    {
        if (_network is null || _network.IsOffline || identity != _identity)
            return;
        string username = (input.Username ?? string.Empty).Trim();
        if (username.Length > 32) username = username[..32];
        if (username.Length > 0) _username = username;
        ApplyDriveFlags(input.Flags);
        if (_identity?.IsLocalPlayer != true)
            SetHeadlights(input.HeadlightsOn);
        if (input.RespawnRequested && _network.IsServer)
            RespawnAtRandomSpawn();
        _remoteAge = 0f;
    }

    private void ApplyDriveFlags(byte flags)
    {
        bool forward = (flags & 1) != 0, reverse = (flags & 2) != 0;
        _burnoutInput = forward && reverse;
        _throttle = _burnoutInput ? 1f : (forward ? 1f : 0f) - (reverse ? 1f : 0f);
        _steeringInput = ((flags & 8) != 0 ? 1f : 0f) - ((flags & 4) != 0 ? 1f : 0f);
        _handbrake = (flags & 16) != 0;
    }

    private void SetHeadlights(bool enabled)
    {
        _headlightsOn = enabled;
        if (LeftHeadlight is not null)
            LeftHeadlight.Active = enabled;
        if (RightHeadlight is not null)
            RightHeadlight.Active = enabled;
    }

    private void RespawnAtRandomSpawn()
    {
        NetworkPlayerStart[] starts = [.. Scene.EnumerateHierarchy()
            .Select(gameObject => gameObject.GetComponent<NetworkPlayerStart>())
            .OfType<NetworkPlayerStart>()
            .Where(start => start.IsActiveInHierarchy)];
        if (starts.Length == 0)
            return;

        Transform spawn = starts[Random.Shared.Next(starts.Length)].Transform;
        Owner.Transform.Position = spawn.Position;
        Owner.Transform.Rotation = spawn.Rotation;
        if (Owner.GetComponent<Rigidbody>() is { } rigidbody)
        {
            rigidbody.LinearVelocity = Vector3.Zero;
            rigidbody.AngularVelocity = Vector3.Zero;
            rigidbody.WakeUp();
        }
    }

    private void PublishPresentation()
    {
        if (_identity is null) return;
        var wheels = new VehicleWheelPresentation[_wheels.Length];
        for (int i = 0; i < _wheels.Length; i++)
        {
            if (!_wheels[i].TryGetNetworkVisualState(out WheelVisualState state)) return;
            if (!float.IsFinite(state.Travel) || !float.IsFinite(state.Roll) || !float.IsFinite(state.SteeringDegrees)) return;
            wheels[i] = new(state.Travel, state.Roll, state.SteeringDegrees);
        }
        if (float.IsFinite(_smokeIntensity))
            _identity.SetState(new VehicleState(_username, _smokeIntensity, wheels, _engineRpm, _throttle, _frontSmokeIntensity, _headlightsOn));
    }

    private void ApplyPresentation()
    {
        if (_identity is null || !_identity.TryGetState(out VehicleState? state) || state?.Wheels is null
            || state.Wheels.Length != _wheels.Length || !float.IsFinite(state.Smoke) || state.Smoke < 0f || state.Smoke > 1f
            || !float.IsFinite(state.FrontSmoke) || state.FrontSmoke < 0f || state.FrontSmoke > 1f)
            return;
        foreach (VehicleWheelPresentation wheel in state.Wheels)
            if (!float.IsFinite(wheel.Travel) || !float.IsFinite(wheel.Roll) || !float.IsFinite(wheel.Steering)) return;
        for (int i = 0; i < _wheels.Length; i++)
        {
            VehicleWheelPresentation wheel = state.Wheels[i];
            _wheels[i].ApplyNetworkVisualState(new WheelVisualState(wheel.Travel, wheel.Roll, wheel.Steering));
        }
        _smokeIntensity = state.Smoke;
        _frontSmokeIntensity = state.FrontSmoke;
        if (_identity?.IsLocalPlayer != true)
            SetHeadlights(state.Headlights);
        if (float.IsFinite(state.EngineRpm) && state.EngineRpm > 0f)
            _engineRpm = Math.Clamp(state.EngineRpm, IdleRpm, MaxRpm);
        if (float.IsFinite(state.Throttle))
            _throttle = Math.Clamp(state.Throttle, -1f, 1f);
        UpdateTireSmoke();
        if (!Time.IsReplaying)
            UpdateTireMarkTrails(true);
    }

    public override void OnUpdate()
    {
        bool ownerPhysics = Owner.GetComponent<NetworkTransform>()?.OwnerSimulatesPhysics == true;
        bool localOwner = _network is not null && _identity?.IsLocalPlayer == true;
        if (localOwner)
        {
            string username = Preferences.GetString("Username", "Player").Trim();
            if (string.IsNullOrWhiteSpace(username)) username = "Player";
            if (username.Length > 32) username = username[..32];
            if (_network!.IsHost || ownerPhysics) _username = username;
            _inputUsername = username;
        }
        if (ownerPhysics && _network?.IsNetworked == true)
        {
            if (localOwner) PublishPresentation();
            else ApplyPresentation();
        }
        else if (_network?.IsServer == true) PublishPresentation();
        else if (_network?.IsClientOnly == true && !(localOwner && _network.ClientPrediction)) ApplyPresentation();
        UpdateEngineLayers();
        if (_network?.IsNetworked != true || localOwner)
        {
            InputActionAsset headlightActions = Actions;
            bool headlightsDown = !Input.CursorCaptureSuppressed && headlightActions.IsDown("Vehicle.Headlights");
            if (headlightsDown && !_headlightKeyDown)
                SetHeadlights(!_headlightsOn);
            _headlightKeyDown = headlightsDown;

            bool respawnDown = !Input.CursorCaptureSuppressed && headlightActions.IsDown("Vehicle.Respawn");
            if (respawnDown && !_respawnKeyDown)
            {
                if (_network?.IsNetworked == true)
                    _respawnRequested = true;
                else
                    RespawnAtRandomSpawn();
            }
            _respawnKeyDown = respawnDown;
        }
        if (_network is not null && _network.IsNetworked && _identity is not null)
        {
            if (!localOwner) return;
            if (_network.IsClient)
            {
                var networkActions = Actions;
                byte flags = 0;
                if (!Input.CursorCaptureSuppressed)
                {
                    if (networkActions.IsDown("Drive.Forward")) flags |= 1;
                    if (networkActions.IsDown("Drive.Reverse")) flags |= 2;
                    if (networkActions.IsDown("Drive.Left")) flags |= 4;
                    if (networkActions.IsDown("Drive.Right")) flags |= 8;
                    if (networkActions.IsDown("Drive.Handbrake")) flags |= 16;
                }
                _driveFlags = flags;
                return;
            }
        }
        if (Input.CursorCaptureSuppressed)
        {
            _burnoutInput = false;
            _throttle = 0f;
            _steeringInput = 0f;
            _handbrake = false;
            return;
        }

        InputActionAsset actions = Actions;
        _burnoutInput = actions.IsDown("Drive.Forward", 0) && actions.IsDown("Drive.Reverse", 0);
        _throttle = _burnoutInput ? 1f : Axis("Drive.Forward", "Drive.Reverse");
        _steeringInput = Axis("Drive.Right", "Drive.Left");
        _handbrake = actions.IsDown("Drive.Handbrake");

        float Axis(string positive, string negative) =>
            (actions.IsDown(positive) ? 1f : 0f) - (actions.IsDown(negative) ? 1f : 0f);
    }

    private EngineAudioLayer[] FindEngineLayers(string prefix) => Owner.GetComponentsInChildren<AudioSource>()
        .Where(source => source.Owner.Name.StartsWith(prefix, StringComparison.Ordinal))
        .Select(source => (Source: source, Valid: float.TryParse(source.Owner.Name.AsSpan(prefix.Length), out float rpm), Rpm: rpm))
        .Where(layer => layer.Valid && layer.Rpm > 0f)
        .Select(layer => new EngineAudioLayer(layer.Source, layer.Rpm))
        .OrderBy(layer => layer.Rpm).ToArray();

    private void UpdateEngineLayers()
    {
        if (_engineLayers.Length == 0 && _intakeLayers.Length == 0)
            return;
        float dt = Math.Clamp(Time.DeltaTime, 0f, 0.1f);
        _layerRpm += (Math.Clamp(_engineRpm, IdleRpm, MaxRpm) - _layerRpm) * (1f - MathF.Exp(-dt / 0.025f));
        _layerLoad += (Math.Clamp(MathF.Abs(_throttle), 0f, 1f) - _layerLoad) * (1f - MathF.Exp(-dt / 0.12f));
        float volume = Math.Clamp(EngineVolume, 0f, 1f) * (0.65f + 0.35f * _layerLoad);
        float loadBlend = 0.30f + 0.55f * _layerLoad;
        SetEngineLayerVolumes(_engineLayers, volume * (_intakeLayers.Length == 0 ? 1f : loadBlend));
        SetEngineLayerVolumes(_intakeLayers, volume * (_engineLayers.Length == 0 ? 1f : 1f - loadBlend));
    }

    private void SetEngineLayerVolumes(EngineAudioLayer[] layers, float volume)
    {
        if (layers.Length == 0)
            return;
        int upper = 0;
        while (upper < layers.Length && layers[upper].Rpm < _layerRpm)
            upper++;
        int lower = Math.Clamp(upper - 1, 0, layers.Length - 1);
        upper = Math.Clamp(upper, 0, layers.Length - 1);
        float blend = lower == upper ? 0f : Math.Clamp((_layerRpm - layers[lower].Rpm)
            / (layers[upper].Rpm - layers[lower].Rpm), 0f, 1f);
        for (int i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            float weight = lower == upper ? (i == lower ? 1f : 0f)
                : i == lower ? 1f - blend
                : i == upper ? blend : 0f;
            layer.Source.Volume = volume * weight;
            layer.Source.Pitch = Math.Clamp(_layerRpm / (layer.Rpm * 0.92f) * EngineSamplePitch, 0.45f, 2f);
        }
    }

    private void UpdateTireSmoke()
    {
        if (_tireSmoke.Length == 0)
            return;
        if (MathF.Abs(_smokeIntensity - _smokeApplied) < 0.05f
            && MathF.Abs(_frontSmokeIntensity - _frontSmokeApplied) < 0.05f
            && (_smokeIntensity <= 0.01f) == (_smokeApplied <= 0.01f)
            && (_frontSmokeIntensity <= 0.01f) == (_frontSmokeApplied <= 0.01f))
            return;
        _smokeApplied = _smokeIntensity;
        _frontSmokeApplied = _frontSmokeIntensity;
        foreach (ParticleSystem particles in _tireSmoke)
        {
            float intensity = particles.Owner.Name.StartsWith("TireSmokeF", StringComparison.OrdinalIgnoreCase) ? _frontSmokeIntensity : _smokeIntensity;
            float rate = intensity <= 0.01f ? 0f : MathUtil.Lerp(12f, 85f, intensity);
            float speedMin = MathUtil.Lerp(0.4f, 0.9f, intensity);
            float speedMax = MathUtil.Lerp(0.8f, 1.6f, intensity);
            float sizeMin = MathUtil.Lerp(0.35f, 0.55f, intensity);
            float sizeMax = MathUtil.Lerp(0.55f, 0.85f, intensity);
            float lifeMin = MathUtil.Lerp(1.1f, 1.6f, intensity);
            float lifeMax = MathUtil.Lerp(1.8f, 2.6f, intensity);
            float alphaMin = MathUtil.Lerp(0.18f, 0.34f, intensity);
            float alphaMax = MathUtil.Lerp(0.28f, 0.46f, intensity);
            particles.Emission.RateOverTime = ParticleCurve.ConstantValue(rate);
            particles.Main.StartSpeed = ParticleCurve.ConstantValue(speedMin, speedMax);
            particles.Main.StartSize = ParticleCurve.ConstantValue(sizeMin, sizeMax);
            particles.Main.StartLifetime = ParticleCurve.ConstantValue(lifeMin, lifeMax);
            particles.Main.StartColor = new ParticleGradient
            {
                Mode = ParticleGradientMode.TwoColors,
                Color = new Color(0.72f, 0.74f, 0.78f, alphaMin),
                ColorMax = new Color(0.85f, 0.87f, 0.9f, alphaMax),
            };
        }
    }

    public override void OnEnable()
    {
        SubscribeInput();
    }

    public override void OnDisable()
    {
        foreach (var layer in _engineLayers)
            layer.Source.Volume = 0f;
        foreach (var layer in _intakeLayers)
            layer.Source.Volume = 0f;
        _inputSubscription?.Dispose();
        _inputSubscription = null;
        _throttle = 0f;
        _steeringInput = 0f;
        _handbrake = false;
        _burnoutInput = false;
        _stationaryBurnout = false;
        _burnoutIntensity = 0f;
        _burnoutSpin = 0f;
        _launchBoostTimer = 0f;
        _steer = 0f;
        RestoreTireSmoke();
        BreakTireMarks();
        _engineRpm = IdleRpm;
        _audioRpm = IdleRpm;
        _audioLoad = 0f;
        _engineCyclePhase = 0f;
        _engineOscSin = 0f;
        _engineOscCos = 1f;
        _leftLowPass = 0f;
        _rightLowPass = 0f;
        _leftMuffler = 0f;
        _rightMuffler = 0f;
        ResetExhaustResonators();
        _currentGear = 1;
        _gearShiftTimer = 0f;

        foreach (WheelCollider wheel in _wheels)
        {
            wheel.MotorTorque = 0f;
            wheel.BrakeTorque = 0f;
            wheel.SteerAngle = 0f;
            wheel.LateralGrip = 1f;
            wheel.SpinInPlace = false;
        }
    }

    public override void OnDestroy()
    {
        BreakTireMarks();
        if (!_tireTrails.Any(trail => trail.Segments.Count != 0))
            _tireMarkGroup?.Destroy();
        _tireMarkGroup = null;
        _tireTrails = [];
        _lastTireMarkPositions = [];
        _hasLastTireMarkPosition = [];
    }

    private void SendDriveInput()
    {
        if (_network is null || _identity is null)
            return;
        if (_network.SendCommand(_identity, new VehicleCommand(_driveFlags, _inputUsername, _headlightsOn, _respawnRequested))
            && _respawnRequested)
            _respawnRequested = false;
    }

    public override void OnFixedUpdate()
    {
        if (Time.IsReplaying)
            BreakTireMarks();
        if (_network is not null && _network.IsNetworked && _identity is not null)
        {
            if (!Time.IsReplaying && _network.IsHost && _identity.IsLocalPlayer)
                SendDriveInput();
            if (Owner.GetComponent<NetworkTransform>()?.OwnerSimulatesPhysics == true)
            {
                if (!_identity.IsLocalPlayer) return;
                if (!Time.IsReplaying && _network.IsClientOnly)
                {
                    ApplyDriveFlags(_driveFlags);
                    SendDriveInput();
                }
            }
            else if (_network.IsClientOnly)
            {
                if (!Time.IsReplaying)
                {
                    if (_identity.IsLocalPlayer)
                        SendDriveInput();
                }
                if (!_network.ClientPrediction && !Time.IsReplaying)
                    return;
                if (!_identity.IsLocalPlayer)
                {
                    _remoteAge += Time.FixedDeltaTime;
                    if (_remoteAge > 0.5f)
                    {
                        _throttle = _steeringInput = 0f;
                        _handbrake = _burnoutInput = false;
                    }
                }
            }
            else if (!_identity.IsLocalPlayer)
            {
                _remoteAge += Time.FixedDeltaTime;
                if (_remoteAge > 0.5f)
                {
                    _throttle = _steeringInput = 0f;
                    _handbrake = _burnoutInput = false;
                }
            }
        }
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

        bool reversingAtLowSpeed = throttle < -0.05f && forwardSpeed < 1.5f;
        bool airborne = _wheels.All(w => !w.IsGrounded);
        if (!reversingAtLowSpeed)
            UpdateAutomaticTransmission(speedKmh, throttle, deltaTime);
        else
            _gearShiftTimer = MathF.Max(0f, _gearShiftTimer - deltaTime);

        float rpmTarget = CalculateEngineRpmTarget(speedKmh, throttle, reversingAtLowSpeed, airborne);
        float rpmRate = rpmTarget > _engineRpm ? 4200f : 3600f;
        _engineRpm = MathUtil.MoveTowards(_engineRpm, rpmTarget, rpmRate * deltaTime);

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
        if (SteeringLateralAcceleration > 0f && speedKmh > 5f && !burnout)
        {
            float wheelbase = GetFrontAxleDistance() + GetRearAxleDistance();
            float speedSquared = MathF.Max(forwardSpeed * forwardSpeed, 1f);
            float gripSteer = MathF.Atan(SteeringLateralAcceleration * wheelbase / speedSquared) * MathUtil.RadToDeg;
            steerLock = MathF.Min(steerLock, gripSteer);
        }
        float targetSteer = burnout ? steerInput * MaxSteerDegrees : steerInput * steerLock;
        _steer = MathUtil.MoveTowards(_steer, targetSteer, SteeringRate * MaxSteerDegrees * deltaTime);

        bool reversing = throttle < 0f && forwardSpeed < 1.5f;
        bool braking = (throttle < 0f && forwardSpeed >= 1.5f) ||
                       (throttle > 0f && forwardSpeed < -1.5f);
        float speedLimitKmh = reversing && MaxReverseSpeedKmh > 0f ? MaxReverseSpeedKmh : MaxSpeedKmh;
        float speedFraction = MathUtil.Clamp(speedKmh / MathF.Max(speedLimitKmh, 1f), 0f, 1f);
        float speedLimit = 1f - MathF.Pow(speedFraction, Math.Clamp(SpeedLimiterExponent, 1f, 8f));
        float launchTorqueScale = 1f + (PostBurnoutLaunchMultiplier - 1f) * launchFactor;
        float gearTorqueScale = reversing ? 1f : GearTorqueMultipliers[Math.Clamp(_currentGear - 1, 0, GearTorqueMultipliers.Length - 1)];
        float shiftTorqueScale = _gearShiftTimer > 0f ? 0.88f : 1f;
        float driveTorque = (reversing ? ReverseTorque : MotorTorque) * throttle * speedLimit * launchTorqueScale * gearTorqueScale * shiftTorqueScale;
        float airWheelTorque = (reversing ? ReverseTorque : MotorTorque) * throttle * launchTorqueScale * gearTorqueScale * shiftTorqueScale;
        if (!AllWheelDrive)
            airWheelTorque *= 0.5f;
        if (EnginePowerKw > 0f)
        {
            float forcePerTorque = 0f;
            foreach (WheelCollider wheel in _wheels)
            {
                bool front = wheel.LocalAnchor.Z < 0f;
                if (AllWheelDrive || front == FrontWheelDrive)
                    forcePerTorque += wheel.ForwardGrip / MathF.Max(wheel.Radius, 0.05f);
            }
            float wheelPower = EnginePowerKw * 1000f * Math.Clamp(DrivetrainEfficiency, 0.5f, 1f) * MathF.Abs(throttle);
            float powerLimitedTorque = wheelPower / (MathF.Max(MathF.Abs(forwardSpeed), 1f) * MathF.Max(forcePerTorque, 0.1f));
            driveTorque = MathF.CopySign(MathF.Min(MathF.Abs(driveTorque), powerLimitedTorque), driveTorque);
        }

        bool spinWheelsInAir = airborne && !handbrake && !braking && MathF.Abs(throttle) > 0.02f;

        foreach (WheelCollider wheel in _wheels)
        {
            bool front = wheel.LocalAnchor.Z < 0f;
            wheel.SteerAngle = front ? _steer : 0f;
            wheel.LateralGrip = front ? FrontLateralGrip : RearLateralGrip;
            wheel.MotorTorque = 0f;
            wheel.BrakeTorque = 0f;
            wheel.SpinInPlace = false;
            bool driven = AllWheelDrive || front == FrontWheelDrive;

            if (_burnoutInput && !burnout)
            {
                wheel.BrakeTorque = front ? BrakeTorque * 1.15f : BrakeTorque * 0.75f;
                continue;
            }

            if (burnout)
            {
                if (!driven)
                {
                    wheel.BrakeTorque = BurnoutHoldBrakeTorque;
                    wheel.LateralGrip = BurnoutFrontLateralGrip;
                }
                else
                {
                    wheel.MotorTorque = driveTorque * BurnoutTorqueMultiplier * _burnoutSpin * (AllWheelDrive ? 0.5f : 1f);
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

            if (spinWheelsInAir)
            {
                if (driven)
                {
                    wheel.MotorTorque = airWheelTorque;
                    wheel.SpinInPlace = true;
                }
                continue;
            }

            if (driven && MathF.Abs(throttle) > 0.02f)
            {
                wheel.MotorTorque = driveTorque;
                if (SteeringTractionReserve > 0f && wheel.IsGrounded)
                {
                    float lateralSpeed = MathF.Abs(Vector3.Dot(velocity, Transform.Right));
                    float turning = MathF.Max(MathF.Abs(steerInput), MathUtil.Clamp(lateralSpeed / 4f, 0f, 1f));
                    float reserve = MathUtil.Clamp(SteeringTractionReserve * turning, 0f, 0.95f);
                    float traction = wheel.FrictionCoefficient * wheel.Load * MathF.Sqrt(1f - reserve * reserve);
                    float torqueLimit = traction * wheel.Radius / MathF.Max(wheel.ForwardGrip, 0.1f);
                    wheel.MotorTorque = MathUtil.Clamp(wheel.MotorTorque, -torqueLimit, torqueLimit);
                }
                wheel.SpinInPlace = !wheel.IsGrounded;
                if (!front && launchFactor > 0f)
                    wheel.LateralGrip = MathUtil.Lerp(RearLateralGrip, RearLateralGrip * 1.35f, launchFactor);
            }
            else if (driven && MathF.Abs(driveTorque) > MathUtil.Epsilon)
            {
                wheel.MotorTorque = driveTorque;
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

        if (!Time.IsReplaying)
        {
            float lateralSpeed = MathF.Abs(Vector3.Dot(velocity, Transform.Right));
            float driftSmoke = !airborne && speedKmh > 12f && lateralSpeed > 1.2f
                ? MathUtil.Clamp((lateralSpeed - 1.2f) / 3.5f, 0f, 1f)
                : 0f;
            float handbrakeSmoke = !airborne && handbrake && speedKmh > 10f
                ? MathUtil.Clamp(speedKmh / 70f, 0.35f, 1f)
                : 0f;
            float burnoutSmoke = burnout ? MathUtil.Clamp(_burnoutIntensity, 0f, 1f) : 0f;
            float smokeTarget = MathF.Max(AllWheelDrive || !FrontWheelDrive ? burnoutSmoke : 0f, MathF.Max(driftSmoke, handbrakeSmoke));
            _smokeIntensity = MathUtil.MoveTowards(_smokeIntensity, smokeTarget, 3.5f * deltaTime);
            float frontSmokeTarget = AllWheelDrive || FrontWheelDrive ? burnoutSmoke : 0f;
            _frontSmokeIntensity = MathUtil.MoveTowards(_frontSmokeIntensity, frontSmokeTarget, 3.5f * deltaTime);
            UpdateTireSmoke();
            UpdateTireMarks();
            UpdateSteeringWheel();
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
            float targetYawRate = (FrontWheelDrive && !AllWheelDrive ? steerInput : -steerInput) * BurnoutMaxYawRate;
            float desiredYawAccel = MathUtil.Clamp((targetYawRate - currentYawRate) * BurnoutTurnTorque, -BurnoutTurnTorque * 2f, BurnoutTurnTorque * 2f);
            Physics.AddAngularImpulse(Owner, up * (desiredYawAccel * inertiaEstimate * deltaTime));

            float pivotDistance = AllWheelDrive ? 0f : FrontWheelDrive
                ? -GetRearAxleDistance() - BurnoutPivotForwardOffset
                : GetFrontAxleDistance() + BurnoutPivotForwardOffset;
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

    }

    public void OnReplayFixedUpdate() => OnFixedUpdate();

    private void UpdateTireMarks()
    {
        if (_network?.IsNetworked == true && _identity is not null
            && (Owner.GetComponent<NetworkTransform>()?.OwnerSimulatesPhysics == true
                ? !_identity.IsLocalPlayer
                : _network.IsClientOnly && !(_identity.IsLocalPlayer && _network.ClientPrediction)))
            return;
        UpdateTireMarkTrails(false);
    }

    private void UpdateTireMarkTrails(bool interpolated)
    {
        const float spacing = 0.06f;
        const int maximumPerTick = 24;
        int wheelCount = _wheels.Length;
        int maximumPerWheel = Math.Max(1, maximumPerTick / Math.Max(1, wheelCount));
        int firstWheel = _nextWheelForTireMark;
        for (int offset = 0; offset < wheelCount; offset++)
        {
            int index = (firstWheel + offset) % wheelCount;
            WheelCollider wheel = _wheels[index];
            float intensity = wheel.LocalAnchor.Z < 0f ? _frontSmokeIntensity : _smokeIntensity;
            if (intensity <= 0.01f || !TryGetTireMarkContact(wheel, interpolated, out Vector3 position, out Vector3 normal))
            {
                if (index < _tireTrails.Length)
                    _tireTrails[index].Break();
                _hasLastTireMarkPosition[index] = false;
                continue;
            }
            EnsureTireMarkTrails();
            DecalTrail trail = _tireTrails[index];
            Vector3 movement = position - _lastTireMarkPositions[index];
            float distance = movement.Length;
            if (!_hasLastTireMarkPosition[index] || distance > 8f)
            {
                _lastTireMarkPositions[index] = position;
                _hasLastTireMarkPosition[index] = true;
                trail.Break();
                trail.AddPoint(position, normal);
                continue;
            }
            if (distance < spacing)
                continue;

            int count = Math.Min(maximumPerWheel, (int)(distance / spacing));
            float step = distance >= maximumPerWheel * spacing ? distance / count : spacing;
            Vector3 start = _lastTireMarkPositions[index];
            float strength = MathUtil.Lerp(0.5f, 0.7f, MathUtil.Clamp(intensity, 0f, 1f));
            for (int sample = 1; sample <= count; sample++)
            {
                Vector3 point = start + movement * (sample * step / distance);
                Vector3 surfaceNormal = normal;
                if (Physics.RayCaster is not null)
                {
                    if (Physics.RayCast(point + normal * 0.2f, -normal, 0.4f, Owner) is not { } hit
                        || Vector3.Dot(hit.Normal, normal) < 0.35f)
                    {
                        trail.Break();
                        _hasLastTireMarkPosition[index] = false;
                        break;
                    }
                    point = hit.Point;
                    surfaceNormal = hit.Normal;
                }
                trail.AddPoint(point, surfaceNormal, strength);
                _lastTireMarkPositions[index] = point;
            }
            _nextWheelForTireMark = (index + 1) % wheelCount;
        }
    }

    private bool TryGetTireMarkContact(WheelCollider wheel, bool interpolated, out Vector3 position, out Vector3 normal)
    {
        normal = GetTireMarkNormal(wheel);
        position = wheel.ContactPoint;
        if (!interpolated)
        {
            if (!wheel.IsGrounded)
                return false;
            if (Physics.RayCaster is null)
                return true;
            if (Physics.RayCast(position + normal * 0.2f, -normal, 0.4f, Owner) is not { } contact
                || Vector3.Dot(contact.Normal, normal) < 0.35f)
                return false;
            position = contact.Point;
            normal = contact.Normal;
            return true;
        }

        Transform.RenderWorldMatrix.Decompose(out _, out Quaternion rotation, out _);
        normal = rotation.Rotate(Vector3.Up);
        wheel.Transform.RenderWorldMatrix.Decompose(out _, out _, out Vector3 center);
        float reach = wheel.Radius + 0.05f;
        if (Physics.RayCast(center + normal * reach, -normal, reach * 2f, Owner) is not { } hit
            || Vector3.Dot(hit.Normal, normal) < 0.35f)
            return false;
        position = hit.Point;
        normal = hit.Normal;
        return true;
    }

    private void BreakTireMarks()
    {
        Array.Clear(_hasLastTireMarkPosition);
        _nextWheelForTireMark = 0;
        foreach (DecalTrail trail in _tireTrails)
            trail.Break();
    }

    private Vector3 GetTireMarkNormal(WheelCollider wheel)
    {
        Vector3 normal = wheel.ContactNormal.Normalized;
        return normal.LengthSquared < MathUtil.Epsilon * MathUtil.Epsilon ? Transform.Up : normal;
    }

    private void EnsureTireMarkTrails()
    {
        _tireMarkGroup ??= Scene.CreateObject("TireMarkTrail");
        if (_tireTrails.Length == _wheels.Length)
            return;
        _tireTrails = new DecalTrail[_wheels.Length];
        for (int index = 0; index < _wheels.Length; index++)
        {
            GameObject trailObject = Scene.CreateObject($"TireTrail{index}");
            trailObject.SetParent(_tireMarkGroup);
            DecalTrail trail = trailObject.AddComponent<DecalTrail>();
            trail.MaterialAsset = new AssetReference("Materials/Effects/TireMark.mat");
            trail.Color = Color.White;
            trail.Width = MathF.Max(_wheels[index].Width * 0.84f, 0.12f);
            _tireTrails[index] = trail;
        }
    }

    private void RestoreTireSmoke()
    {
        _smokeIntensity = 0f;
        _smokeApplied = -1f;
        _frontSmokeIntensity = 0f;
        _frontSmokeApplied = -1f;
        if (_tireSmoke.Length == 0 || _smokeBaseRate is null)
            return;
        foreach (ParticleSystem particles in _tireSmoke)
        {
            particles.Emission.RateOverTime = _smokeBaseRate;
            particles.Main.StartSpeed = _smokeBaseSpeed!;
            particles.Main.StartSize = _smokeBaseSize!;
            particles.Main.StartLifetime = _smokeBaseLifetime!;
            particles.Main.StartColor = _smokeBaseColor!;
        }
    }

    public override void OnAudioFilterRead(float[] data, int channels)
    {
        int ch = Math.Max(1, channels);
        int frames = data.Length / ch;
        if (frames <= 0)
            return;

        int rate = Math.Max(1, _audioSampleRate);

        const float rpmSmoothingSeconds = 0.09f;
        const float loadSmoothingSeconds = 0.12f;
        float rpmTarget = Math.Clamp(_engineRpm, IdleRpm, MaxRpm);
        float rpmStart = Math.Clamp(_audioRpm, IdleRpm, MaxRpm);
        float rpmDecayPerSample = MathF.Exp(-1f / (rate * rpmSmoothingSeconds));
        float rpmEnd = rpmTarget + (rpmStart - rpmTarget) * MathF.Pow(rpmDecayPerSample, frames);
        float rpmFirstSample = rpmTarget + (rpmStart - rpmTarget) * rpmDecayPerSample;
        _audioRpm = rpmStart;

        float targetLoad = Math.Clamp(MathF.Abs(_throttle), 0f, 1f);
        float loadStart = Math.Clamp(_audioLoad, 0f, 1f);
        float loadDecayPerSample = MathF.Exp(-1f / (rate * loadSmoothingSeconds));
        _audioLoad = loadStart;
        float engineVolume = Math.Clamp(EngineVolume, 0f, 1f);

        float firstStepRadians = rpmFirstSample * 6f / rate * (MathF.PI / 360f);
        float lastStepRadians = rpmEnd * 6f / rate * (MathF.PI / 360f);
        float engineStepSin = MathF.Sin(firstStepRadians);
        float engineStepCos = MathF.Cos(firstStepRadians);
        float lastStepSin = MathF.Sin(lastStepRadians);
        float lastStepCos = MathF.Cos(lastStepRadians);
        float stepDenominator = Math.Max(1, frames - 1);
        float engineStepSinDelta = (lastStepSin - engineStepSin) / stepDenominator;
        float engineStepCosDelta = (lastStepCos - engineStepCos) / stepDenominator;

        float decay = _pulseDecay;
        float pulseSin1 = _pulseSin1;
        float pulseCos1 = _pulseCos1;
        float pulseSin2 = _pulseSin2;
        float pulseCos2 = _pulseCos2;
        float pulseSin3 = _pulseSin3;
        float pulseCos3 = _pulseCos3;
        float lowPass = _lowPassCoefficient;
        float mufflerPass = _mufflerCoefficient;
        float bass = Math.Clamp(ExhaustBass, 0f, 2f);
        float harmonics = Math.Clamp(ExhaustHarmonics, 0f, 2f);
        float pulse = Math.Clamp(ExhaustPulse, 0f, 2f);
        float noiseFilter = 1f - MathF.Exp(-2f * MathF.PI * 650f / rate);
        float burstDecay = MathF.Exp(-1f / (rate * 0.006f));
        float exhaustFilter = 1f - MathF.Exp(-2f * MathF.PI * Math.Clamp(ExhaustFilterHz, 200f, 1600f) / rate);
        float dcFilter = 1f - MathF.Exp(-2f * MathF.PI * 22f / rate);
        int pipeDelay = Math.Clamp((int)(rate * 0.0037f), 1, _exhaustPipeLeft.Length - 1);
        int reflectionDelay = Math.Clamp((int)(rate * 0.0083f), 1, _exhaustPipeLeft.Length - 1);

        float phaseRadians = _engineCyclePhase * (MathF.PI / 360f);
        _engineOscSin = MathF.Sin(phaseRadians);
        _engineOscCos = MathF.Cos(phaseRadians);

        for (int i = 0; i < frames; i++)
        {
            _audioRpm = rpmTarget + (_audioRpm - rpmTarget) * rpmDecayPerSample;
            float phaseStepDegrees = _audioRpm * 6f / rate;

            _audioLoad = targetLoad + (_audioLoad - targetLoad) * loadDecayPerSample;
            float sampleLoad = Math.Clamp(_audioLoad, 0f, 1f);
            float volume = engineVolume * (0.72f + sampleLoad * 0.28f);
            float loadGain = 0.92f + sampleLoad * 0.32f;

            float previousPhase = _engineCyclePhase;
            float nextPhase = previousPhase + phaseStepDegrees;
            bool wrapped = nextPhase >= 720f;
            if (wrapped)
                nextPhase -= 720f;

            for (int eventIndex = 0; eventIndex < LeftBankAngles.Length; eventIndex++)
            {
                float angle = LeftBankAngles[eventIndex];
                if (wrapped ? (angle > previousPhase || angle <= nextPhase)
                            : (angle > previousPhase && angle <= nextPhase))
                    TriggerLeftExhaustPulse();
            }

            for (int eventIndex = 0; eventIndex < RightBankAngles.Length; eventIndex++)
            {
                float angle = RightBankAngles[eventIndex];
                if (wrapped ? (angle > previousPhase || angle <= nextPhase)
                            : (angle > previousPhase && angle <= nextPhase))
                    TriggerRightExhaustPulse();
            }

            _engineCyclePhase = nextPhase;

            float baseSin = _engineOscSin * engineStepCos + _engineOscCos * engineStepSin;
            float baseCos = _engineOscCos * engineStepCos - _engineOscSin * engineStepSin;
            _engineOscSin = baseSin;
            _engineOscCos = baseCos;

            float sin2 = 2f * baseSin * baseCos;
            float cos2 = baseCos * baseCos - baseSin * baseSin;
            float sin4 = 2f * sin2 * cos2;
            float cos4 = cos2 * cos2 - sin2 * sin2;
            float sin8 = 2f * sin4 * cos4;
            float cos8 = cos4 * cos4 - sin4 * sin4;
            float sin16 = 2f * sin8 * cos8;
            float cos16 = cos8 * cos8 - sin8 * sin8;
            float sin24 = sin16 * cos8 + cos16 * sin8;
            float cos24 = cos16 * cos8 - sin16 * sin8;

            float subBass = baseSin * Cos08 + baseCos * Sin08;
            float rumble = sin4 * Cos24 + cos4 * Sin24;
            float firingFundamental = sin8;
            float secondHarmonic = sin16 * Cos18 + cos16 * Sin18;
            float thirdHarmonic = sin24 * Cos34 + cos24 * Sin34;
            float engineBody = (subBass * 0.08f + rumble * 0.26f) * bass +
                               (firingFundamental * 0.10f + secondHarmonic * (0.025f + sampleLoad * 0.02f) +
                               thirdHarmonic * 0.006f) * harmonics;
            _exhaustNoiseSeed ^= _exhaustNoiseSeed << 13;
            _exhaustNoiseSeed ^= _exhaustNoiseSeed >> 17;
            _exhaustNoiseSeed ^= _exhaustNoiseSeed << 5;
            float noise = (_exhaustNoiseSeed & 0x00FFFFFFu) / 8388608f - 1f;
            _exhaustNoise += (noise - _exhaustNoise) * noiseFilter;
            _leftBurst *= burstDecay;
            _rightBurst *= burstDecay;

            float leftAttack = 1f;
            if (_leftAttackTime < 0.0018f)
            {
                float t = Math.Clamp(_leftAttackTime / 0.0018f, 0f, 1f);
                leftAttack = t * t * (3f - 2f * t);
            }
            float rightAttack = 1f;
            if (_rightAttackTime < 0.0018f)
            {
                float t = Math.Clamp(_rightAttackTime / 0.0018f, 0f, 1f);
                rightAttack = t * t * (3f - 2f * t);
            }

            float leftPulse = _leftRes1Sin + _leftRes2Sin + _leftRes3Sin +
                (_leftAttackRes1Sin + _leftAttackRes2Sin + _leftAttackRes3Sin) * leftAttack;
            float rightPulse = _rightRes1Sin + _rightRes2Sin + _rightRes3Sin +
                (_rightAttackRes1Sin + _rightAttackRes2Sin + _rightAttackRes3Sin) * rightAttack;

            _leftLowPass += (leftPulse - _leftLowPass) * lowPass;
            _rightLowPass += (rightPulse - _rightLowPass) * lowPass;
            _leftMuffler += (_leftLowPass - _leftMuffler) * mufflerPass;
            _rightMuffler += (_rightLowPass - _rightMuffler) * mufflerPass;

            int near = (_exhaustPipePosition - pipeDelay + _exhaustPipeLeft.Length) % _exhaustPipeLeft.Length;
            int far = (_exhaustPipePosition - reflectionDelay + _exhaustPipeLeft.Length) % _exhaustPipeLeft.Length;
            float turbulence = 1f + _exhaustNoise * (0.25f + sampleLoad * 0.25f);
            float sourceL = _leftBurst * turbulence;
            float sourceR = _rightBurst * turbulence;
            float pipeL = sourceL + _exhaustPipeLeft[near] * 0.45f - _exhaustPipeLeft[far] * 0.30f;
            float pipeR = sourceR + _exhaustPipeRight[near] * 0.45f - _exhaustPipeRight[far] * 0.30f;
            _exhaustPipeLeft[_exhaustPipePosition] = sourceL + _exhaustPipeLeft[far] * 0.2f;
            _exhaustPipeRight[_exhaustPipePosition] = sourceR + _exhaustPipeRight[far] * 0.2f;
            _exhaustPipePosition = (_exhaustPipePosition + 1) % _exhaustPipeLeft.Length;
            _exhaustOutputLeft += (pipeL - _exhaustOutputLeft) * exhaustFilter;
            _exhaustOutputRight += (pipeR - _exhaustOutputRight) * exhaustFilter;
            _exhaustDcLeft += (_exhaustOutputLeft - _exhaustDcLeft) * dcFilter;
            _exhaustDcRight += (_exhaustOutputRight - _exhaustDcRight) * dcFilter;
            float rawL = (engineBody * 0.12f + (_exhaustOutputLeft - _exhaustDcLeft) * pulse * 0.9f + _leftMuffler * 0.08f) * loadGain;
            float rawR = (engineBody * 0.12f + (_exhaustOutputRight - _exhaustDcRight) * pulse * 0.9f + _rightMuffler * 0.08f) * loadGain;
            float outL = rawL / (1f + MathF.Abs(rawL) * 0.28f);
            float outR = rawR / (1f + MathF.Abs(rawR) * 0.28f);
            outL = Math.Clamp(outL * volume, -1f, 1f);
            outR = Math.Clamp(outR * volume, -1f, 1f);

            int index = i * ch;
            if (ch == 1)
            {
                data[index] = (outL + outR) * 0.5f;
            }
            else
            {
                data[index] = outL;
                data[index + 1] = outR;
                float mono = (outL + outR) * 0.5f;
                for (int c = 2; c < ch; c++)
                    data[index + c] = mono;
            }

            AdvanceResonator(ref _leftRes1Sin, ref _leftRes1Cos, pulseCos1, pulseSin1, decay);
            AdvanceResonator(ref _leftRes2Sin, ref _leftRes2Cos, pulseCos2, pulseSin2, decay);
            AdvanceResonator(ref _leftRes3Sin, ref _leftRes3Cos, pulseCos3, pulseSin3, decay);
            AdvanceResonator(ref _rightRes1Sin, ref _rightRes1Cos, pulseCos1, pulseSin1, decay);
            AdvanceResonator(ref _rightRes2Sin, ref _rightRes2Cos, pulseCos2, pulseSin2, decay);
            AdvanceResonator(ref _rightRes3Sin, ref _rightRes3Cos, pulseCos3, pulseSin3, decay);

            AdvanceResonator(ref _leftAttackRes1Sin, ref _leftAttackRes1Cos, pulseCos1, pulseSin1, decay);
            AdvanceResonator(ref _leftAttackRes2Sin, ref _leftAttackRes2Cos, pulseCos2, pulseSin2, decay);
            AdvanceResonator(ref _leftAttackRes3Sin, ref _leftAttackRes3Cos, pulseCos3, pulseSin3, decay);
            AdvanceResonator(ref _rightAttackRes1Sin, ref _rightAttackRes1Cos, pulseCos1, pulseSin1, decay);
            AdvanceResonator(ref _rightAttackRes2Sin, ref _rightAttackRes2Cos, pulseCos2, pulseSin2, decay);
            AdvanceResonator(ref _rightAttackRes3Sin, ref _rightAttackRes3Cos, pulseCos3, pulseSin3, decay);

            if (_leftAttackTime < 0.0018f)
            {
                _leftAttackTime += 1f / rate;
                if (_leftAttackTime >= 0.0018f)
                    MergeLeftAttackToTail();
            }
            if (_rightAttackTime < 0.0018f)
            {
                _rightAttackTime += 1f / rate;
                if (_rightAttackTime >= 0.0018f)
                    MergeRightAttackToTail();
            }

            engineStepSin += engineStepSinDelta;
            engineStepCos += engineStepCosDelta;
        }

        for (int i = frames * ch; i < data.Length; i++)
            data[i] = 0f;
    }

    private void InitializeAudioCoefficients()
    {
        float rate = Math.Max(1, _audioSampleRate);
        float resonance = Math.Clamp(ExhaustResonance, 35f, 95f);
        float step1 = 2f * MathF.PI * resonance / rate;
        float step2 = step1 * 2f;
        float step3 = step1 * 3f;

        _pulseDecay = MathF.Exp(-220f / rate);
        _pulseSin1 = MathF.Sin(step1);
        _pulseCos1 = MathF.Cos(step1);
        _pulseSin2 = MathF.Sin(step2);
        _pulseCos2 = MathF.Cos(step2);
        _pulseSin3 = MathF.Sin(step3);
        _pulseCos3 = MathF.Cos(step3);
        _lowPassCoefficient = 1f - MathF.Exp(-2f * MathF.PI * Math.Clamp(ExhaustFilterHz, 200f, 1600f) / rate);
        _mufflerCoefficient = 1f - MathF.Exp(-2f * MathF.PI * 185f / rate);
    }

    private static void AdvanceResonator(ref float sine, ref float cosine,
                                         float stepCosine, float stepSine, float decay)
    {
        float nextSine = (sine * stepCosine + cosine * stepSine) * decay;
        float nextCosine = (cosine * stepCosine - sine * stepSine) * decay;
        sine = nextSine;
        cosine = nextCosine;
    }

    private void TriggerLeftExhaustPulse()
    {
        MergeLeftAttackToTail();
        _leftAttackRes1Sin = 0f;
        _leftAttackRes1Cos = 0.68f;
        _leftAttackRes2Sin = 0.18f * SinPulse2;
        _leftAttackRes2Cos = 0.18f * CosPulse2;
        _leftAttackRes3Sin = 0.035f * SinPulse3;
        _leftAttackRes3Cos = 0.035f * CosPulse3;
        _leftAttackTime = 0f;
        _leftBurst = 1f;
    }

    private void TriggerRightExhaustPulse()
    {
        MergeRightAttackToTail();
        _rightAttackRes1Sin = 0f;
        _rightAttackRes1Cos = 0.68f;
        _rightAttackRes2Sin = 0.18f * SinPulse2;
        _rightAttackRes2Cos = 0.18f * CosPulse2;
        _rightAttackRes3Sin = 0.035f * SinPulse3;
        _rightAttackRes3Cos = 0.035f * CosPulse3;
        _rightAttackTime = 0f;
        _rightBurst = 1f;
    }

    private void MergeLeftAttackToTail()
    {
        _leftRes1Sin += _leftAttackRes1Sin;
        _leftRes1Cos += _leftAttackRes1Cos;
        _leftRes2Sin += _leftAttackRes2Sin;
        _leftRes2Cos += _leftAttackRes2Cos;
        _leftRes3Sin += _leftAttackRes3Sin;
        _leftRes3Cos += _leftAttackRes3Cos;
        _leftAttackRes1Sin = _leftAttackRes1Cos = 0f;
        _leftAttackRes2Sin = _leftAttackRes2Cos = 0f;
        _leftAttackRes3Sin = _leftAttackRes3Cos = 0f;
        _leftAttackTime = 0.0018f;
    }

    private void MergeRightAttackToTail()
    {
        _rightRes1Sin += _rightAttackRes1Sin;
        _rightRes1Cos += _rightAttackRes1Cos;
        _rightRes2Sin += _rightAttackRes2Sin;
        _rightRes2Cos += _rightAttackRes2Cos;
        _rightRes3Sin += _rightAttackRes3Sin;
        _rightRes3Cos += _rightAttackRes3Cos;
        _rightAttackRes1Sin = _rightAttackRes1Cos = 0f;
        _rightAttackRes2Sin = _rightAttackRes2Cos = 0f;
        _rightAttackRes3Sin = _rightAttackRes3Cos = 0f;
        _rightAttackTime = 0.0018f;
    }

    private void ResetExhaustResonators()
    {
        _exhaustNoise = _leftBurst = _rightBurst = 0f;
        _exhaustOutputLeft = _exhaustOutputRight = _exhaustDcLeft = _exhaustDcRight = 0f;
        _exhaustPipePosition = 0;
        Array.Clear(_exhaustPipeLeft);
        Array.Clear(_exhaustPipeRight);
        _leftRes1Sin = _leftRes1Cos = 0f;
        _leftRes2Sin = _leftRes2Cos = 0f;
        _leftRes3Sin = _leftRes3Cos = 0f;
        _rightRes1Sin = _rightRes1Cos = 0f;
        _rightRes2Sin = _rightRes2Cos = 0f;
        _rightRes3Sin = _rightRes3Cos = 0f;
        _leftAttackRes1Sin = _leftAttackRes1Cos = 0f;
        _leftAttackRes2Sin = _leftAttackRes2Cos = 0f;
        _leftAttackRes3Sin = _leftAttackRes3Cos = 0f;
        _rightAttackRes1Sin = _rightAttackRes1Cos = 0f;
        _rightAttackRes2Sin = _rightAttackRes2Cos = 0f;
        _rightAttackRes3Sin = _rightAttackRes3Cos = 0f;
        _leftAttackTime = 0.0018f;
        _rightAttackTime = 0.0018f;
    }

    private void UpdateSteeringWheel()
    {
        if (SteeringWheel is null || SteeringWheelAxis.LengthSquared < 0.000001f)
            return;
        SteeringWheel.LocalRotation = _steeringWheelRestRotation
            * Quaternion.FromAxisAngle(SteeringWheelAxis, _steer * SteeringWheelRatio * MathUtil.DegToRad);
    }

    private void UpdateAutomaticTransmission(float speedKmh, float throttle, float deltaTime)
    {
        _gearShiftTimer = MathF.Max(0f, _gearShiftTimer - deltaTime);
        if (_gearShiftTimer > 0f)
            return;

        float throttleAmount = Math.Clamp(MathF.Abs(throttle), 0f, 1f);
        float currentGearTopSpeed = GetGearTopSpeed(_currentGear);

        float upshiftFraction = MathUtil.Lerp(0.74f, 0.91f, throttleAmount);
        if (_currentGear < GearSpeedFractions.Length && speedKmh >= currentGearTopSpeed * upshiftFraction)
        {
            _currentGear++;
            _gearShiftTimer = 0.24f;
            return;
        }

        if (_currentGear > 1)
        {
            float previousGearTopSpeed = GetGearTopSpeed(_currentGear - 1);
            float downshiftFraction = throttleAmount > 0.72f ? 0.82f : 0.60f;
            if (speedKmh <= previousGearTopSpeed * downshiftFraction)
            {
                _currentGear--;
                _gearShiftTimer = 0.20f;
            }
        }
    }

    private float CalculateEngineRpmTarget(float speedKmh, float throttle, bool reversing, bool airborne)
    {
        float rpmRange = MathF.Max(0f, MaxRpm - IdleRpm);
        float throttleAmount = Math.Clamp(MathF.Abs(throttle), 0f, 1f);

        if (reversing)
        {
            float reverseLoad = 0.10f + throttleAmount * 0.22f +
                                MathUtil.Clamp(speedKmh / MathF.Max(GetGearTopSpeed(1), 1f), 0f, 1f) * 0.18f;
            return IdleRpm + rpmRange * MathUtil.Clamp(reverseLoad, 0f, 0.65f);
        }

        float gearSpeed = MathF.Max(GetGearTopSpeed(_currentGear), 1f);
        float speedFraction = MathUtil.Clamp(speedKmh / gearSpeed, 0f, 1f);
        float converterSlip = throttleAmount * (1f - speedFraction) * (airborne ? 0.72f : 0.22f);
        float airborneFreeRev = airborne ? throttleAmount * 0.28f : 0f;
        float burnoutRev = _burnoutSpin * 0.62f;
        float rpmFraction = MathUtil.Clamp(speedFraction + converterSlip + airborneFreeRev + burnoutRev, 0f, 1f);
        return IdleRpm + rpmRange * rpmFraction;
    }

    private float GetGearTopSpeed(int gear)
    {
        int index = Math.Clamp(gear - 1, 0, GearSpeedFractions.Length - 1);
        return MathF.Max(25f, MaxSpeedKmh * GearSpeedFractions[index]);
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

    private float GetRearAxleDistance()
    {
        float sum = 0f;
        int count = 0;
        foreach (WheelCollider wheel in _wheels)
        {
            if (wheel.LocalAnchor.Z > 0f)
            {
                sum += wheel.LocalAnchor.Z;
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
