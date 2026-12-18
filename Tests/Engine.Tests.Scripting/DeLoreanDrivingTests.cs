using System.Reflection;
using System.Text.Json;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Engine.Scripting;
using Xunit;
using Xunit.Abstractions;
using ScriptPhysics = Engine.Scripting.Physics;

namespace Engine.Tests.Scripting;

public sealed class DeLoreanDrivingTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(80f, 0.5f)]
    [InlineData(160f, 0.5f)]
    [InlineData(300f, 0.5f)]
    [InlineData(590f, 0.5f)]
    [InlineData(80f, 1f)]
    [InlineData(160f, 1f)]
    [InlineData(300f, 1f)]
    [InlineData(590f, 1f)]
    public void PoweredTurnRetainsGripAndRecoversWhenSteeringIsReleased(float initialSpeed, float steering)
    {
        using DrivingRig rig = new();
        for (int i = 0; i < 180; i++) rig.Step(0f, 0f);
        rig.SetSpeed(initialSpeed);
        float peakSlip = 0f;
        float averageSlip = 0f;
        float minimumUp = 1f;
        int unsupportedTicks = 0;
        for (int i = 0; i < 120; i++)
        {
            rig.Step(1f, steering);
            float slip = MathF.Abs(Vector3.Dot(rig.Velocity, rig.Car.Transform.Right));
            peakSlip = MathF.Max(peakSlip, slip);
            averageSlip += slip / 120f;
            minimumUp = MathF.Min(minimumUp, rig.Car.Transform.Up.Y);
            if (rig.Wheels.Any(w => !w.IsGrounded)) unsupportedTicks++;
        }
        float turnYaw = MathF.Atan2(rig.Car.Transform.Forward.X, -rig.Car.Transform.Forward.Z) * MathUtil.RadToDeg;
        float turnYawRate = MathF.Abs(rig.AngularVelocity.Y);
        float turnSpeed = rig.Velocity.Length * 3.6f;
        for (int i = 0; i < 240; i++)
        {
            rig.Step(1f, 0f);
            minimumUp = MathF.Min(minimumUp, rig.Car.Transform.Up.Y);
            if (rig.Wheels.Any(w => !w.IsGrounded)) unsupportedTicks++;
        }
        float recoveredSlip = MathF.Abs(Vector3.Dot(rig.Velocity, rig.Car.Transform.Right));
        output.WriteLine($"Start={initialSpeed:F0} km/h, turn speed={turnSpeed:F1}, yaw={turnYaw:F2} deg, yaw rate={turnYawRate:F3} rad/s, average slip={averageSlip:F3}, peak slip={peakSlip:F3} m/s, recovered slip={recoveredSlip:F3}, recovered yaw rate={rig.AngularVelocity.Y:F4}, minimum up={minimumUp:F4}, unsupported={unsupportedTicks}");
        Assert.True(minimumUp > 0.98f);
        Assert.InRange(peakSlip, 0f, 1f);
        Assert.InRange(MathF.Abs(turnYaw), 5f, 150f);
        Assert.InRange(recoveredSlip, 0f, 0.1f);
        Assert.InRange(MathF.Abs(rig.AngularVelocity.Y), 0f, 0.01f);
        Assert.Equal(0, unsupportedTicks);
    }

    [Theory]
    [InlineData(160f)]
    [InlineData(590f)]
    public void BrakingInATurnRetainsContactAndStops(float initialSpeed)
    {
        using DrivingRig rig = new();
        for (int i = 0; i < 180; i++) rig.Step(0f, 0f);
        rig.SetSpeed(initialSpeed);
        int ticks = 0;
        float peakSlip = 0f;
        while (rig.Velocity.Length > 2f && ticks < 60 * 18)
        {
            rig.Step(-1f, 0.5f);
            Assert.True(rig.Car.Transform.Up.Y > 0.98f);
            Assert.All(rig.Wheels, wheel => Assert.True(wheel.IsGrounded));
            peakSlip = MathF.Max(peakSlip, MathF.Abs(Vector3.Dot(rig.Velocity, rig.Car.Transform.Right)));
            ticks++;
        }
        output.WriteLine($"Braking from {initialSpeed:F0} km/h in a turn: {ticks / 60f:F2}s, peak slip={peakSlip:F3} m/s");
        Assert.InRange(ticks, 1, 60 * 17);
        Assert.InRange(peakSlip, 0f, 2f);
    }

    private sealed class DrivingRig : IDisposable
    {
        private readonly PhysicsModule _physics = new();
        private readonly Scene.Scene _scene;
        private readonly CarController _controller;
        private readonly Action<float> _throttle;
        private readonly Action<float> _steering;
        private readonly Func<Vector3> _velocity;
        private readonly Func<Vector3> _angularVelocity;
        private readonly Action<float> _setSpeed;
        private readonly Dictionary<PropertyInfo, object?> _previousBridge;
        private readonly float _previousFixedDelta = Time.FixedDeltaTime;
        private const float Delta = 1f / 60f;
        private readonly FrameTime _frame = new(Delta, Delta, 0f, Delta, 0);

        public GameObject Car { get; }
        public WheelCollider[] Wheels { get; }
        public Vector3 Velocity => _velocity();
        public Vector3 AngularVelocity => _angularVelocity();

        public DrivingRig()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle"))) directory = directory.Parent;
            string project = Path.Combine(directory!.FullName, "Projects", "SimpleVehicle");
            _physics.Initialize(ApplicationBuilder.Create().Build().Context);
            _scene = new("DeLorean handling");
            GameObject road = _scene.CreateObject("Road");
            road.Transform.Position = new(0f, -0.5f, 0f);
            road.AddComponent<BoxCollider>().Size = new(10000f, 1f, 10000f);
            PrefabAsset prefab = PrefabAsset.Load(Path.Combine(project, "Prefabs", "DeLorean.prefab"));
            Car = prefab.Instantiate(_scene);
            Car.Transform.Position = new(0f, 0.25f, 0f);
            Wheels = Car.GetComponentsInChildren<WheelCollider>().ToArray();
            _controller = new() { Component = Car.AddComponent<Script>() };
            var data = prefab.Snapshot.Objects.SelectMany(obj => obj.Components).Single(component => component.Type == nameof(CarController)).Properties!;
            foreach (FieldInfo field in typeof(CarController).GetFields(BindingFlags.Instance | BindingFlags.Public))
                if (data.TryGetValue(field.Name, out JsonElement value) && (field.FieldType == typeof(float) || field.FieldType == typeof(bool)))
                    field.SetValue(_controller, value.Deserialize(field.FieldType));
            using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(project, "SimpleVehicle.project")));
            _physics.SetLayerMasks(settings.RootElement.GetProperty("LayerCollisionMasks").EnumerateArray().Select(v => v.GetInt64()).ToArray());
            _physics.AttachScene(_scene);
            Assert.True(_physics.TryGetBodyHandle(Car, out var body));
            _previousBridge = typeof(ScriptPhysics).GetProperties(BindingFlags.Static | BindingFlags.Public)
                .Where(property => property.CanRead && property.CanWrite).ToDictionary(property => property, property => property.GetValue(null));
            ScriptPhysics.BodyChecker = obj => _physics.TryGetBodyHandle(obj, out _);
            ScriptPhysics.LinearVelocityGetter = obj => _physics.World.GetBodyLinearVelocity(body);
            ScriptPhysics.AngularVelocityGetter = obj => _physics.World.GetBodyAngularVelocity(body);
            ScriptPhysics.MassGetter = obj => _physics.World.GetBodyMass(body);
            ScriptPhysics.Waker = obj => _physics.World.SetBodyAwake(body, true);
            ScriptPhysics.ImpulseApplier = (obj, impulse) => _physics.World.ApplyImpulse(body, impulse);
            ScriptPhysics.AngularImpulseApplier = (obj, impulse) => _physics.World.ApplyAngularImpulse(body, impulse);
            _velocity = () => _physics.World.GetBodyLinearVelocity(body);
            _angularVelocity = () => _physics.World.GetBodyAngularVelocity(body);
            _setSpeed = speed => _physics.World.SetBodyVelocity(body, Car.Transform.Forward * (speed / 3.6f));
            FieldInfo throttle = typeof(CarController).GetField("_throttle", BindingFlags.Instance | BindingFlags.NonPublic)!;
            FieldInfo steering = typeof(CarController).GetField("_steeringInput", BindingFlags.Instance | BindingFlags.NonPublic)!;
            _throttle = value => throttle.SetValue(_controller, value);
            _steering = value => steering.SetValue(_controller, value);
            Time.FixedDeltaTime = Delta;
            _controller.OnStart();
        }

        public void SetSpeed(float speed) => _setSpeed(speed);

        public void Step(float throttle, float steering)
        {
            _throttle(throttle);
            _steering(steering);
            _controller.OnFixedUpdate();
            _physics.PrepareFixedStep(_frame);
            _physics.FixedUpdate(_frame);
        }

        public void Dispose()
        {
            _controller.OnDisable();
            _physics.Shutdown();
            foreach (var property in _previousBridge) property.Key.SetValue(null, property.Value);
            Time.FixedDeltaTime = _previousFixedDelta;
        }
    }
}
