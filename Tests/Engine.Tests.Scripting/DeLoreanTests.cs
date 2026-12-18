using System.Reflection;
using System.Text.Json;
using Engine.Assets;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;
using Xunit;
using Xunit.Abstractions;
using ScriptPhysics = Engine.Scripting.Physics;

namespace Engine.Tests.Scripting;

public sealed class DeLoreanTests(ITestOutputHelper output)
{
    private static string Project
    {
        get
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "Projects", "SimpleVehicle")))
                directory = directory.Parent;
            return Path.Combine(directory!.FullName, "Projects", "SimpleVehicle");
        }
    }

    [Fact]
    public void ImportedModelMaterialsAndPrefabReferencesResolve()
    {
        AssetCatalog catalog = new(Project);
        foreach (string diagnostic in catalog.Diagnostics) output.WriteLine(diagnostic);
        Assert.DoesNotContain(catalog.Diagnostics, diagnostic => diagnostic.Contains("DeLorean", StringComparison.OrdinalIgnoreCase));
        ModelData model = ModelImporter.LoadModel(Path.Combine(Project, "Models", "DeLorean.fbx"));
        ModelData surfaces = ModelImporter.LoadModel(Path.Combine(Project, "Models", "DeLoreanSurfaces.glb"));
        Assert.Equal(3, surfaces.Parts.Length);
        Dictionary<string, ModelData> models = new()
        {
            ["Models/DeLorean.fbx"] = model,
            ["Models/DeLoreanSurfaces.glb"] = surfaces,
        };
        Assert.Equal(42, model.Parts.Length);
        Assert.Equal(30, model.Materials.Length);
        Assert.InRange(model.Vertices.Max(v => v.Position.Z) - model.Vertices.Min(v => v.Position.Z), 4.4f, 4.45f);
        Assert.InRange(model.Vertices.Max(v => v.Position.X) - model.Vertices.Min(v => v.Position.X), 1.97f, 1.98f);
        foreach (string path in Directory.EnumerateFiles(Path.Combine(Project, "Materials", "DeLorean"), "*.mat"))
        {
            MaterialAsset material = JsonSerializer.Deserialize<MaterialAsset>(File.ReadAllText(path), MaterialSchema.JsonOptions)!;
            MaterialSchema.Validate(material);
            foreach (var property in material.Overrides.Where(pair => pair.Key.EndsWith("Texture", StringComparison.Ordinal)))
                Assert.True(File.Exists(catalog.ResolvePath(new AssetReference(property.Value.GetString()!))), property.Value.ToString());
        }
        PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        try
        {
            SceneSerializer.RegisterSupportedType(typeof(MeshPart));
            SceneSerializer.RegisterSupportedType(typeof(MaterialProperties));
            Scene.Scene scene = new("DeLorean reference remapping");
            scene.ComponentRegistry.Register(static () => new MeshRenderer());
            PrefabAsset prefab = PrefabAsset.Load(Path.Combine(Project, "Prefabs", "DeLorean.prefab"));
            GameObject first = prefab.Instantiate(scene);
            GameObject second = prefab.Instantiate(scene);
            var firstIds = first.GetComponentsInChildren<WheelCollider>().Select(wheel => wheel.Owner.Id).ToHashSet();
            foreach (GameObject root in new[] { first, second })
            {
                WheelCollider[] wheels = root.GetComponentsInChildren<WheelCollider>().ToArray();
                Assert.Equal(4, wheels.Length);
                Assert.Equal(2, root.GetComponents<BoxCollider>().Count());
                Assert.NotNull(root.GetComponent<NetworkIdentity>());
                Assert.NotNull(root.GetComponent<NetworkTransform>());
                foreach (WheelCollider wheel in wheels)
                {
                    GameObject pivot = wheel.VisualWheelTransform.Resolve(scene)!;
                    GameObject brake = wheel.BrakeVisualTransform.Resolve(scene)!;
                    Assert.NotNull(pivot);
                    Assert.NotNull(brake);
                    Assert.Same(wheel.Owner, pivot.Parent);
                    Assert.Same(root, brake.Parent);
                    if (root == second) Assert.DoesNotContain(pivot.Parent!.Id, firstIds);
                    MeshRenderer renderer = wheel.Owner.GetComponent<MeshRenderer>()!;
                    MeshPart part = Assert.Single(renderer.Parts);
                    Assert.Same(pivot, part.MeshTransform.Resolve(scene));
                    var geometry = model.ExtractPart(part.PartId).Vertices;
                    Vector3[] points = geometry.Select(vertex => Vector3.TransformPoint(vertex.Position, pivot.Transform.WorldMatrix)).ToArray();
                    Vector3 center = new((points.Min(p => p.X) + points.Max(p => p.X)) * 0.5f,
                        (points.Min(p => p.Y) + points.Max(p => p.Y)) * 0.5f,
                        (points.Min(p => p.Z) + points.Max(p => p.Z)) * 0.5f);
                    Assert.InRange(Vector3.Distance(center, root.Transform.Position + wheel.LocalAnchor), 0f, 0.003f);
                    Assert.InRange(MathF.Abs((points.Max(p => p.Y) - points.Min(p => p.Y)) * 0.5f - wheel.Radius), 0f, 0.001f);
                }
                MeshPart[] renderedParts = root.GetComponentsInChildren<MeshRenderer>().SelectMany(renderer => renderer.Parts).ToArray();
                Assert.Equal(39, renderedParts.Length);
                Assert.Equal(39, renderedParts.Select(part => part.PartId).Distinct().Count());
                foreach (int index in new[] { 4, 15, 16 })
                    Assert.DoesNotContain(renderedParts, part => part.PartId == model.Parts[index].Id);
                foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>())
                {
                    Assert.True(models.TryGetValue(renderer.ResourceKey, out ModelData? renderedModel));
                    foreach (var part in renderer.Parts)
                    {
                        Assert.Contains(renderedModel!.Parts, value => value.Id == part.PartId);
                        Assert.NotNull(part.MeshTransform.Resolve(scene));
                        Assert.True(File.Exists(catalog.ResolvePath(part.MaterialAsset)));
                    }
                }
            }
        }
        finally
        {
            physics.Shutdown();
        }
    }

    [Fact]
    public void PrefabAcceleratesNearSixHundredAndBrakesWithoutLosingStability()
    {
        PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        Scene.Scene scene = new("DeLorean speed validation");
        GameObject ground = scene.CreateObject("Road");
        ground.Transform.Position = new(0f, -0.5f, -15000f);
        BoxCollider road = ground.AddComponent<BoxCollider>();
        road.Size = new(10000f, 1f, 40000f);
        GameObject car = PrefabAsset.Load(Path.Combine(Project, "Prefabs", "DeLorean.prefab")).Instantiate(scene);
        car.Transform.Position = new(0f, 0.25f, 0f);
        CarController controller = new() { Component = car.AddComponent<Script>() };
        var controllerData = PrefabAsset.Load(Path.Combine(Project, "Prefabs", "DeLorean.prefab")).Snapshot.Objects
            .SelectMany(obj => obj.Components).Single(component => component.Type == nameof(CarController)).Properties!;
        foreach (FieldInfo field in typeof(CarController).GetFields(BindingFlags.Instance | BindingFlags.Public))
        {
            if (controllerData.TryGetValue(field.Name, out JsonElement value) && (field.FieldType == typeof(float) || field.FieldType == typeof(bool)))
                field.SetValue(controller, value.Deserialize(field.FieldType));
        }
        using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(Project, "SimpleVehicle.project")));
        physics.SetLayerMasks(settings.RootElement.GetProperty("LayerCollisionMasks").EnumerateArray().Select(value => value.GetInt64()).ToArray());
        physics.AttachScene(scene);
        Assert.True(physics.TryGetBodyHandle(car, out var body));
        WheelCollider[] wheels = car.GetComponentsInChildren<WheelCollider>().ToArray();
        var previousBodyChecker = ScriptPhysics.BodyChecker;
        var previousVelocity = ScriptPhysics.LinearVelocityGetter;
        var previousAngularVelocity = ScriptPhysics.AngularVelocityGetter;
        var previousMass = ScriptPhysics.MassGetter;
        var previousWaker = ScriptPhysics.Waker;
        var previousImpulse = ScriptPhysics.ImpulseApplier;
        var previousAngularImpulse = ScriptPhysics.AngularImpulseApplier;
        float previousFixedDelta = Time.FixedDeltaTime;
        ScriptPhysics.BodyChecker = obj => physics.TryGetBodyHandle(obj, out _);
        ScriptPhysics.LinearVelocityGetter = obj => physics.World.GetBodyLinearVelocity(body);
        ScriptPhysics.AngularVelocityGetter = obj => physics.World.GetBodyAngularVelocity(body);
        ScriptPhysics.MassGetter = obj => physics.World.GetBodyMass(body);
        ScriptPhysics.Waker = obj => physics.World.SetBodyAwake(body, true);
        ScriptPhysics.ImpulseApplier = (obj, impulse) => physics.World.ApplyImpulse(body, impulse);
        ScriptPhysics.AngularImpulseApplier = (obj, impulse) => physics.World.ApplyAngularImpulse(body, impulse);
        const float dt = 1f / 60f;
        FrameTime frame = new(dt, dt, 0f, dt, 0);
        Time.FixedDeltaTime = dt;
        FieldInfo throttle = typeof(CarController).GetField("_throttle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            controller.OnStart();
            for (int tick = 0; tick < 180; tick++) Step();
            throttle.SetValue(controller, 1f);
            float maximumSpeed = 0f;
            int unsupportedTicks = 0;
            for (int tick = 0; tick < 60 * 100; tick++)
            {
                Step();
                Vector3 velocity = physics.World.GetBodyLinearVelocity(body);
                float speed = velocity.Length * 3.6f;
                maximumSpeed = MathF.Max(maximumSpeed, speed);
                if (wheels.Any(wheel => !wheel.IsGrounded)) unsupportedTicks++;
                Assert.True(float.IsFinite(speed) && Vector3.Dot(car.Transform.Up, Vector3.Up) > 0.97f,
                    $"Unstable at {tick * dt:F2}s: speed={speed:F2}, position={car.Transform.Position}, up={car.Transform.Up}");
                Assert.InRange(MathF.Abs(Vector3.Dot(velocity, car.Transform.Right)), 0f, 0.5f);
                if (tick % 600 == 599) output.WriteLine($"{(tick + 1) * dt:F0}s: {speed:F2} km/h, y={car.Transform.Position.Y:F3}, grounded={wheels.Count(w => w.IsGrounded)}");
            }
            float finalSpeed = physics.World.GetBodyLinearVelocity(body).Length * 3.6f;
            output.WriteLine($"Peak={maximumSpeed:F2} km/h; final={finalSpeed:F2} km/h; unsupported ticks={unsupportedTicks}");
            Assert.InRange(finalSpeed, 580f, 602f);
            Assert.InRange(maximumSpeed, 580f, 605f);
            Assert.InRange(unsupportedTicks, 0, 6);
            throttle.SetValue(controller, -1f);
            int brakingTicks = 0;
            while (brakingTicks < 60 * 20 && physics.World.GetBodyLinearVelocity(body).Length > 2f)
            {
                Step();
                Assert.True(Vector3.Dot(car.Transform.Up, Vector3.Up) > 0.95f);
                brakingTicks++;
            }
            output.WriteLine($"Braking to 7.2 km/h: {brakingTicks * dt:F2}s");
            Assert.InRange(brakingTicks, 1, 60 * 15);
        }
        finally
        {
            controller.OnDisable();
            physics.Shutdown();
            ScriptPhysics.BodyChecker = previousBodyChecker;
            ScriptPhysics.LinearVelocityGetter = previousVelocity;
            ScriptPhysics.AngularVelocityGetter = previousAngularVelocity;
            ScriptPhysics.MassGetter = previousMass;
            ScriptPhysics.Waker = previousWaker;
            ScriptPhysics.ImpulseApplier = previousImpulse;
            ScriptPhysics.AngularImpulseApplier = previousAngularImpulse;
            Time.FixedDeltaTime = previousFixedDelta;
        }

        void Step()
        {
            controller.OnFixedUpdate();
            physics.PrepareFixedStep(frame);
            physics.FixedUpdate(frame);
        }
    }
}
