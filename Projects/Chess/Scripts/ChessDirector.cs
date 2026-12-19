using Engine.Platform;
using Engine.Mathematics;
using Engine.Scene;
using Engine.Rendering;
using Engine.Scripting;

public enum ChessShot
{
    Home,
    Intro,
    Follow,
    Capture,
    Check,
    Promotion,
    Finish
}

public sealed class ChessDirector : ScriptBehaviour
{
    public GameObject? Game;

    [InspectorRange(20f, 90f)]
    public float BaseFov = 50f;
    [InspectorRange(0f, 2f)]
    public float ShakeStrength = 0.5f;
    [InspectorRange(0f, 1f)]
    public float CinematicIntensity = 0.8f;

    private struct Pose
    {
        public Vector3 Position;
        public Vector3 Target;
        public float Roll;
        public float Fov;
    }

    private Engine.Scene.Camera? _camera;
    private PostProcessStack? _stack;
    private PostProcessStep? _radial;
    private PostProcessStep? _distortion;
    private PostProcessStep? _grade;
    private ChessGame? _game;
    private Pose _pose;
    private Pose _from;
    private ChessShot _shot;
    private float _shotTime;
    private float _shotDuration;
    private float _blend = 1f;
    private float _blendDuration = 1f;
    private float _trauma;
    private float _punch;
    private float _radialFx;
    private float _distortFx;
    private float _gradeFx;
    private float _gradeTarget;
    private float _hitStopUntil;
    private float _orbitYaw;
    private float _orbitPitch;
    private float _zoom = 1f;
    private Vector3 _focusA;
    private Vector3 _focusB;
    private Vector3 _checkFocus;
    private Func<Vector3>? _tracker;
    private int _variant;
    private float _impactAt;
    private bool _impactFired;
    private bool _introPlayed;
    private bool _active;

    public bool IsCinematic => _shot is ChessShot.Capture or ChessShot.Check or ChessShot.Promotion or ChessShot.Finish or ChessShot.Intro;
    public bool IsCapturing => _shot == ChessShot.Capture;
    public float TimeScale => Time.TotalTime < _hitStopUntil ? 0.12f : 1f;

    public override void OnStart()
    {
        _camera = Owner.GetComponent<Engine.Scene.Camera>();
        _stack = Owner.GetComponent<PostProcessStack>();
        _game = Game?.GetComponent<ChessGame>();
        if (_stack is not null)
        {
            _radial = new PostProcessStep { Shader = "Shaders/RadialBlur.slang", Stage = PostProcessStage.AfterPostProcess, Order = 910 };
            _distortion = new PostProcessStep { Shader = "Shaders/LensDistortion.slang", Stage = PostProcessStage.AfterPostProcess, Order = 911 };
            _grade = new PostProcessStep { Shader = "Shaders/ColorGrade.slang", Stage = PostProcessStage.AfterPostProcess, Order = 912 };
            _radial.Values.Set("Center", new float[] { 0.5f, 0.5f });
            _radial.Values.Set("Samples", new float[] { 4f });
            _radial.Values.Set("Strength", new float[] { 0f });
            _distortion.Values.Set("Distortion", new float[] { 0f });
            _distortion.Values.Set("Zoom", new float[] { 1f });
            _grade.Values.Set("Exposure", new float[] { 0f });
            _grade.Values.Set("Contrast", new float[] { 1f });
            _grade.Values.Set("Saturation", new float[] { 1f });
            _grade.Values.Set("Temperature", new float[] { 0f });
            _stack.Steps.Add(_radial);
            _stack.Steps.Add(_distortion);
            _stack.Steps.Add(_grade);
        }
        _pose = HomePose();
        Apply(_pose);
        _active = true;
    }

    public void PlayIntro()
    {
        if (_introPlayed)
            return;
        _introPlayed = true;
        _shotDuration = 4.4f;
        Begin(ChessShot.Intro, 0f);
    }

    public void PlayFollow(Func<Vector3> tracker, float duration)
    {
        if (!_active || IsCinematic)
            return;
        _tracker = tracker;
        _shotDuration = duration + 0.6f;
        Begin(ChessShot.Follow, 0f);
    }

    public void PlayCapture(Vector3 from, Vector3 to, ChessPieceType piece, float impactDelay, float total, float strength, Func<Vector3>? tracker = null)
    {
        if (!_active)
            return;
        _tracker = tracker;
        _focusA = from;
        _focusB = to;
        _variant = (int)MathF.Abs(to.X * 7f + from.X * 3f + (int)piece) % 3;
        _impactAt = impactDelay;
        _shotDuration = total;
        _impactFired = false;
        _pendingStrength = strength;
        Begin(ChessShot.Capture, 0.28f);
    }

    public void PlayCheck(Vector3 king)
    {
        if (!_active)
            return;
        _checkFocus = king;
        _shotDuration = 2.2f;
        Begin(ChessShot.Check, 0.32f);
    }

    public void PlayPromotion(Vector3 square)
    {
        if (!_active)
            return;
        _checkFocus = square;
        _shotDuration = 2.8f;
        Begin(ChessShot.Promotion, 0.4f);
    }

    public void PlayFinish(Vector3 fallenKing)
    {
        if (!_active)
            return;
        _checkFocus = fallenKing;
        _shotDuration = 8f;
        _gradeTarget = 1f;
        Begin(ChessShot.Finish, 0.45f);
    }

    public void ResetMood()
    {
        _gradeTarget = 0f;
        if (_shot == ChessShot.Finish)
            ReturnHome(1.2f);
    }

    public void Impact(float strength)
    {
        _trauma = Math.Clamp(_trauma + 0.55f * strength, 0f, 1f);
        _punch = Math.Clamp(_punch + strength, 0f, 1.5f);
        _hitStopUntil = Time.TotalTime + 0.07f * strength;
    }

    private float _pendingStrength;

    private void Begin(ChessShot shot, float blend)
    {
        _from = _pose;
        _shot = shot;
        _shotTime = 0f;
        _blend = blend <= 0f ? 1f : 0f;
        _blendDuration = MathF.Max(blend, 0.01f);
    }

    private void ReturnHome(float blend)
    {
        _tracker = null;
        Begin(ChessShot.Home, blend);
    }

    public override void OnUpdate()
    {
        if (!_active)
            return;
        float dt = Math.Clamp(Time.DeltaTime, 0f, 0.1f);
        UpdateOrbit();
        _shotTime += dt;
        if (_blend < 1f)
            _blend = MathF.Min(1f, _blend + dt / _blendDuration);
        if (_shot == ChessShot.Capture && !_impactFired && _shotTime >= _impactAt)
        {
            _impactFired = true;
            float strength = _pendingStrength * CinematicIntensity;
            Impact(0.55f + 0.65f * strength);
            _radialFx = 0.34f * strength;
            _distortFx = 0.13f * strength;
        }
        bool done = _shot switch
        {
            ChessShot.Intro or ChessShot.Capture or ChessShot.Follow or ChessShot.Check or ChessShot.Promotion or ChessShot.Finish => _shotTime >= _shotDuration,
            _ => false
        };
        if (done)
            ReturnHome(_shot == ChessShot.Finish ? 1.6f : _shot == ChessShot.Intro ? 0.6f : 0.85f);
        Pose desired = Evaluate();
        float t = Smooth(_blend);
        float lift = Vector3.Distance(_from.Position, desired.Position) * 0.12f;
        _pose.Position = Vector3.Lerp(_from.Position, desired.Position, t) + Vector3.Up * (MathF.Sin(MathF.PI * t) * lift);
        _pose.Target = Vector3.Lerp(_from.Target, desired.Target, t);
        _pose.Roll = MathUtil.Lerp(_from.Roll, desired.Roll, t);
        _pose.Fov = MathUtil.Lerp(_from.Fov, desired.Fov, t);
        ApplyEffects(dt);
        Apply(_pose);
    }

    private Pose Evaluate()
    {
        Pose home = HomePose();
        switch (_shot)
        {
            case ChessShot.Intro:
            {
                float t = Smooth(Math.Clamp(_shotTime / _shotDuration, 0f, 1f));
                ChessSide side = _game?.LocalSide ?? ChessSide.White;
                float sign = side == ChessSide.Black ? -1f : 1f;
                Vector3 a = new(7.2f, 7.4f, 9.8f * sign);
                Vector3 b = new(-5.2f, 1.5f, 7.2f * sign);
                float u = 1f - t;
                Pose pose = new()
                {
                    Position = a * (u * u * u) + b * (3f * u * u * t) + home.Position * (3f * u * t * t + t * t * t),
                    Target = Vector3.Lerp(new Vector3(0f, 0.4f, 0f), home.Target, t),
                    Roll = MathF.Sin(t * MathF.PI) * -0.12f * sign,
                    Fov = MathUtil.Lerp(60f, home.Fov, t)
                };
                return pose;
            }
            case ChessShot.Follow:
            {
                Vector3 piece = _tracker?.Invoke() ?? home.Target;
                float inFactor = Smooth(Math.Clamp(_shotTime / 0.35f, 0f, 1f));
                float outFactor = Smooth(Math.Clamp((_shotDuration - _shotTime) / 0.6f, 0f, 1f));
                float weight = inFactor * outFactor * CinematicIntensity;
                Vector3 toward = (home.Target - home.Position).Normalized;
                Vector3 position = home.Position + (piece - home.Target) * 0.28f + toward * 1.1f + Vector3.Up * 0.25f;
                Vector3 target = Vector3.Lerp(home.Target, piece + Vector3.Up * 0.18f, 0.7f);
                Pose pose = new()
                {
                    Position = Vector3.Lerp(home.Position, position, weight),
                    Target = Vector3.Lerp(home.Target, target, weight),
                    Roll = home.Roll,
                    Fov = MathUtil.Lerp(home.Fov, home.Fov - 6f, weight)
                };
                return pose;
            }
            case ChessShot.Capture:
                return CapturePose(home, Math.Clamp(_shotTime / MathF.Max(_impactAt, 0.05f), 0f, 1.4f));
            case ChessShot.Check:
            {
                float inFactor = Smooth(Math.Clamp(_shotTime / 0.4f, 0f, 1f));
                float outFactor = Smooth(Math.Clamp((_shotDuration - _shotTime) / 0.8f, 0f, 1f));
                float weight = inFactor * outFactor;
                Vector3 king = _checkFocus;
                Vector3 direction = (home.Position - king).WithY(0f).Normalized;
                Vector3 position = king + direction * 1.7f + Vector3.Up * 1.0f;
                Vector3 target = king + Vector3.Up * 0.32f;
                Pose pose = new()
                {
                    Position = Vector3.Lerp(home.Position, position, weight),
                    Target = Vector3.Lerp(home.Target, target, weight),
                    Roll = 0.11f * weight,
                    Fov = MathUtil.Lerp(home.Fov, 29f, weight)
                };
                return pose;
            }
            case ChessShot.Promotion:
            {
                float t = Smooth(Math.Clamp(_shotTime / _shotDuration, 0f, 1f));
                float blend = Smooth(Math.Clamp(_shotTime / 0.5f, 0f, 1f)) * Smooth(Math.Clamp((_shotDuration - _shotTime) / 0.8f, 0f, 1f));
                Vector3 square = _checkFocus;
                float baseAngle = MathF.Atan2(home.Position.X - square.X, home.Position.Z - square.Z);
                float angle = baseAngle + t * 2.3f;
                float radius = MathUtil.Lerp(2.3f, 1.35f, t);
                float height = MathUtil.Lerp(2.5f, 0.8f, t);
                Vector3 position = square + new Vector3(MathF.Sin(angle) * radius, height, MathF.Cos(angle) * radius);
                Pose pose = new()
                {
                    Position = Vector3.Lerp(home.Position, position, blend),
                    Target = Vector3.Lerp(home.Target, square + Vector3.Up * 0.35f, blend),
                    Roll = home.Roll - 0.06f * blend,
                    Fov = MathUtil.Lerp(home.Fov, 34f, blend)
                };
                return pose;
            }
            case ChessShot.Finish:
            {
                float t = Math.Clamp(_shotTime / _shotDuration, 0f, 1f);
                Vector3 king = _checkFocus;
                Vector3 direction = (home.Position - king).WithY(0f).Normalized;
                float baseAngle = MathF.Atan2(direction.X, direction.Z);
                float angle = baseAngle + Smooth(t) * 3.6f;
                float radius = MathUtil.Lerp(1.7f, 4.6f, t * t);
                float height = MathUtil.Lerp(0.55f, 3.4f, t * t);
                Vector3 position = king + new Vector3(MathF.Sin(angle) * radius, height, MathF.Cos(angle) * radius);
                Pose pose = new()
                {
                    Position = position,
                    Target = king + Vector3.Up * MathUtil.Lerp(0.25f, 0.1f, t),
                    Roll = MathF.Sin(t * MathF.PI) * 0.08f,
                    Fov = MathUtil.Lerp(28f, 42f, t)
                };
                return pose;
            }
            default:
                return home;
        }
    }

    private Pose CapturePose(Pose home, float progress)
    {
        Vector3 from = _focusA;
        Vector3 to = _focusB;
        Vector3 direction = (to - from).WithY(0f);
        direction = direction.LengthSquared > 0.0001f ? direction.Normalized : Vector3.UnitZ;
        Vector3 side = Vector3.Cross(Vector3.Up, direction);
        if (Vector3.Dot(side, to) < 0f)
            side = side * -1f;
        Vector3 mover = _tracker?.Invoke() ?? to;
        Vector3 position;
        Vector3 target;
        float fov;
        switch (_variant)
        {
            case 0:
                position = to + side * 1.65f + direction * (0.4f - 0.22f * progress) + Vector3.Up * (0.86f - 0.18f * progress);
                target = to + Vector3.Up * 0.18f;
                fov = 34f;
                break;
            case 1:
                position = to + direction * (1.55f - 0.3f * progress) + Vector3.Up * 1.3f + side * 0.4f;
                target = progress < 1f ? mover + Vector3.Up * 0.2f : to + Vector3.Up * 0.14f;
                fov = 32f;
                break;
            default:
                position = to + direction * 0.7f + Vector3.Up * (2.7f - 0.7f * progress) + side * 0.6f;
                target = progress < 1f ? Vector3.Lerp(to, mover, 0.5f) + Vector3.Up * 0.1f : to + Vector3.Up * 0.1f;
                fov = 36f;
                break;
        }
        float settle = Smooth(Math.Clamp((progress - 1f) / 0.4f, 0f, 1f));
        float strength = _pendingStrength * CinematicIntensity;
        return new Pose
        {
            Position = position + Vector3.Up * (settle * 0.25f),
            Target = Vector3.Lerp(target, home.Target, settle * 0.25f),
            Roll = (1f - settle) * 0.05f * (_variant == 1 ? -1f : 1f),
            Fov = MathUtil.Lerp(fov, home.Fov, settle * 0.3f) - (1f - strength) * 6f
        };
    }

    private Pose HomePose()
    {
        ChessSide side = _game?.LocalSide ?? ChessSide.White;
        float sign = side == ChessSide.Black ? 1f : -1f;
        if (side == ChessSide.None)
            sign = -1f;
        Vector3 target = new(0f, 0.05f, 0.42f * sign);
        float elevation = 0.62f + _orbitPitch;
        float distance = 6.4f * _zoom;
        float yaw = _orbitYaw;
        Vector3 offset = new(
            MathF.Sin(yaw) * MathF.Cos(elevation) * distance,
            MathF.Sin(elevation) * distance,
            MathF.Cos(yaw) * MathF.Cos(elevation) * distance * sign);
        float time = Time.TotalTime;
        Vector3 position = target + offset + new Vector3(MathF.Sin(time * 0.47f) * 0.06f, MathF.Sin(time * 0.31f) * 0.035f, 0f);
        return new Pose { Position = position, Target = target, Roll = 0f, Fov = BaseFov };
    }

    private void UpdateOrbit()
    {
        if (Input.HasWindow && Input.IsMouseDown(MouseButton.Right))
        {
            Vector2 delta = Input.MouseDelta;
            _orbitYaw += delta.X * 0.0045f;
            _orbitPitch = MathUtil.Clamp(_orbitPitch + delta.Y * 0.003f, -0.3f, 0.55f);
        }
        if (Input.HasWindow && !IsCinematic)
            _zoom = MathUtil.Clamp(_zoom - Input.ScrollDelta.Y * 0.08f, 0.55f, 1.75f);
    }

    private void ApplyEffects(float dt)
    {
        _trauma = MathF.Max(0f, _trauma - dt * 1.7f);
        _punch = MathF.Max(0f, _punch - dt * 6f);
        _radialFx = MathF.Max(0f, _radialFx - dt * 1.1f);
        _distortFx = MathF.Max(0f, _distortFx - dt * 0.8f);
        _gradeFx += (_gradeTarget - _gradeFx) * (1f - MathF.Exp(-dt * 3f));
        if (_radial is not null)
        {
            _radial.Values.Set("Samples", new float[] { _radialFx > 0.004f ? 14f : 4f });
            _radial.Values.Set("Strength", new float[] { MathF.Min(_radialFx, 0.6f) });
        }
        if (_distortion is not null)
        {
            _distortion.Values.Set("Distortion", new float[] { _distortFx });
            _distortion.Values.Set("Zoom", new float[] { 1f + _distortFx * 2.1f });
        }
        if (_grade is not null)
        {
            _grade.Values.Set("Saturation", new float[] { 1f - _gradeFx * 0.5f });
            _grade.Values.Set("Contrast", new float[] { 1f + _gradeFx * 0.12f });
        }
    }

    private void Apply(Pose pose)
    {
        if (_camera is null)
            return;
        float shake = _trauma * _trauma * ShakeStrength;
        float time = Time.TotalTime * 26f;
        Vector3 forward = (pose.Target - pose.Position).Normalized;
        Vector3 right = Vector3.Cross(Vector3.Up, forward).Normalized;
        Vector3 up = Vector3.Cross(forward, right);
        Vector3 offset = right * (Noise(time, 1.1f) * 0.1f * shake) + up * (Noise(time, 1.37f) * 0.08f * shake) + forward * (Noise(time, 0.9f) * 0.05f * shake);
        float roll = pose.Roll + Noise(time * 0.8f, 2.3f) * 0.05f * shake;
        Vector3 rolledUp = up * MathF.Cos(roll) - right * MathF.Sin(roll);
        Transform.Position = (pose.Position + offset) * (ChessBoardView.Instance?.Unit ?? 1f);
        Transform.Rotation = Quaternion.LookRotation(forward, rolledUp);
        _camera.FieldOfViewY = MathUtil.Clamp((pose.Fov - _punch * 9f) * MathUtil.DegToRad, 0.2f, 2.4f);
    }

    private static float Noise(float time, float frequency) =>
        MathF.Sin(time * frequency) * 0.62f + MathF.Sin(time * frequency * 2.31f + 1.7f) * 0.38f;

    private static float Smooth(float value)
    {
        float t = MathUtil.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}

public static class ChessVectorExtensions
{
    public static Vector3 WithY(this Vector3 value, float y) => new(value.X, y, value.Z);
}
