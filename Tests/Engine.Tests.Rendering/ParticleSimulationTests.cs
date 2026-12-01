using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public class ParticleSimulationTests
{
    private static (SceneModel Scene, GameObject Object, ParticleSystem System) CreateSystem()
    {
        SceneModel scene = new("Particles");
        GameObject gameObject = scene.CreateObject("Emitter");
        ParticleSystem system = gameObject.AddComponent<ParticleSystem>();
        return (scene, gameObject, system);
    }

    private static ParticleUpdateContext Context(bool visible = true) => new(
        1f / 60f,
        1f / 60f,
        1f,
        new Vector3(0f, 5f, 0f),
        visible,
        null,
        null);

    private static void Step(ParticleSystem system, int frames = 1, bool visible = true)
    {
        for (int index = 0; index < frames; index++)
            ParticleSimulation.Update(system, Context(visible));
    }

    [Fact]
    public void DefaultSystem_EmitsRateOverTime()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Main.RandomSeed = 123u;
        system.Main.AutoRandomSeed = false;
        Step(system, 60);
        Assert.InRange(system.ParticleCount, 9, 11);
        Assert.True(system.Runtime.TotalEmitted >= 9);
    }

    [Fact]
    public void Burst_EmitsConfiguredCount()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        system.Emission.Bursts = [new ParticleBurst { Time = 0.25f, Count = ParticleCurve.ConstantValue(5f), Cycles = 1 }];
        Step(system, 30);
        Assert.Equal(5, system.ParticleCount);
    }

    [Fact]
    public void MaxParticles_ClampsEmission()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Main.MaxParticles = 12;
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(400f);
        Step(system, 60);
        Assert.Equal(12, system.ParticleCount);
    }

    [Fact]
    public void Lifetime_KillsParticles()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Main.StartLifetime = ParticleCurve.ConstantValue(0.1f);
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        system.Emission.Bursts = [new ParticleBurst { Time = 0f, Count = ParticleCurve.ConstantValue(3f), Cycles = 1 }];
        Step(system, 1);
        Assert.Equal(3, system.ParticleCount);
        Step(system, 12);
        Assert.Equal(0, system.ParticleCount);
    }

    [Fact]
    public void SimulationSpaceWorld_KeepsWorldVelocityAfterEmitterRotation()
    {
        (_, GameObject gameObject, ParticleSystem system) = CreateSystem();
        system.Main.SimulationSpace = ParticleSimulationSpace.World;
        system.Main.StartSpeed = ParticleCurve.ConstantValue(0f);
        system.Main.StartLifetime = ParticleCurve.ConstantValue(5f);
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        system.Emission.Bursts = [new ParticleBurst { Time = 0f, Count = ParticleCurve.ConstantValue(1f), Cycles = 1 }];
        Step(system, 1);
        Vector3 before = system.Runtime.WorldPosition[0];
        gameObject.Transform.LocalRotation = Quaternion.FromAxisAngle(Vector3.Up, 1f);
        Step(system, 1);
        Vector3 after = system.Runtime.WorldPosition[0];
        Assert.Equal(before.X, after.X, 2);
        Assert.Equal(before.Z, after.Z, 2);
    }

    [Fact]
    public void SortByDistance_DrawsFarthestFirst()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Main.MaxParticles = 8;
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(200f);
        system.Renderer.SortMode = ParticleSortMode.ByDistance;
        Step(system, 30);
        int[] order = new int[system.ParticleCount];
        int count = ParticleSimulation.BuildSortedOrder(system, order, Vector3.Zero, Vector3.Forward);
        Assert.True(count > 1);
        float previous = float.MaxValue;
        for (int index = 0; index < count; index++)
        {
            float distance = system.Runtime.WorldPosition[order[index]].LengthSquared;
            Assert.True(distance <= previous + 1e-4f);
            previous = distance;
        }
    }

    [Fact]
    public void CullingPause_SkipsSimulationWhenInvisible()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Main.CullingMode = ParticleCullingMode.Pause;
        Step(system, 10, visible: false);
        Assert.Equal(0, system.ParticleCount);
        Step(system, 10, visible: true);
        Assert.True(system.ParticleCount > 0);
    }

    [Fact]
    public void Stop_ClearsParticlesAndStopsEmission()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        Step(system, 20);
        Assert.True(system.ParticleCount > 0);
        system.Stop();
        Assert.Equal(0, system.ParticleCount);
        Assert.False(system.IsPlaying);
    }

    [Fact]
    public void StartSizeAndColor_AreAppliedPerParticle()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.Main.StartSize = ParticleCurve.ConstantValue(2.5f);
        system.Main.StartColor = new ParticleGradient { Mode = ParticleGradientMode.Color, Color = new Color(1f, 0f, 0f, 1f) };
        system.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        system.Emission.Bursts = [new ParticleBurst { Time = 0f, Count = ParticleCurve.ConstantValue(1f), Cycles = 1 }];
        Step(system, 1);
        Assert.Equal(2.5f, system.Runtime.WorldSize[0].X, 2);
        Assert.Equal(1f, system.Runtime.WorldColor[0].R, 2);
        Assert.Equal(0f, system.Runtime.WorldColor[0].G, 2);
    }

    [Fact]
    public void TextureSheet_BuildsUvRect()
    {
        (_, _, ParticleSystem system) = CreateSystem();
        system.TextureSheetAnimation.Enabled = true;
        system.TextureSheetAnimation.Tiles = new Vector2(2f, 2f);
        system.TextureSheetAnimation.FrameOverTime = ParticleCurve.ConstantValue(1f);
        Step(system, 10);
        Assert.True(system.ParticleCount > 0);
        Assert.Equal(0.5f, system.Runtime.UvRect[0].Z, 2);
        Assert.Equal(0.5f, system.Runtime.UvRect[0].W, 2);
    }

    [Fact]
    public void SubEmitter_SpawnsIntoOtherSystem()
    {
        SceneModel scene = new("Particles");
        GameObject first = scene.CreateObject("First");
        ParticleSystem primary = first.AddComponent<ParticleSystem>();
        GameObject second = scene.CreateObject("Second");
        ParticleSystem child = second.AddComponent<ParticleSystem>();
        primary.Main.StartLifetime = ParticleCurve.ConstantValue(0.05f);
        primary.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        primary.Emission.Bursts = [new ParticleBurst { Time = 0f, Count = ParticleCurve.ConstantValue(2f), Cycles = 1 }];
        primary.SubEmitters.Enabled = true;
        primary.SubEmitters.Emitters =
        [
            new ParticleSubEmitter
            {
                Condition = ParticleSubEmitterCondition.Death,
                Emitter = new ComponentReference(child.Id),
                Probability = 1f,
            },
        ];
        child.Emission.RateOverTime = ParticleCurve.ConstantValue(0f);
        Step(primary, 1);
        Step(primary, 8);
        Step(child, 1);
        Assert.True(child.ParticleCount > 0);
    }
}

public class ParticleSerializationTests
{
    [Fact]
    public void SceneWithParticleSystem_RoundTrips()
    {
        SceneModel scene = new("Particles");
        GameObject gameObject = scene.CreateObject("Emitter");
        ParticleSystem system = gameObject.AddComponent<ParticleSystem>();
        system.Main.Duration = 7.5f;
        system.Main.Looping = false;
        system.Main.MaxParticles = 321;
        system.Shape.Shape = ParticleShapeType.Sphere;
        system.Shape.Radius = 3.25f;
        system.Emission.Bursts =
        [
            new ParticleBurst { Time = 0.5f, Count = ParticleCurve.ConstantValue(12f), Cycles = 2 },
            new ParticleBurst { Time = 1.5f, Count = ParticleCurve.ConstantValue(4f), Cycles = 1 },
        ];
        system.ColorOverLifetime.Enabled = true;
        system.ColorOverLifetime.Color = ParticleGradient.FromKeys(Color.White, Color.Black, 1f, 0f);
        system.Renderer.BlendMode = ParticleBlendMode.Additive;
        system.Renderer.RenderMode = ParticleRenderMode.StretchedBillboard;

        string json = SceneSerializer.ToJson(scene);
        ComponentRegistry registry = new();
        registry.Register(() => new ParticleSystem());
        SceneModel restored = SceneSerializer.FromJson(json, registry);
        GameObject restoredObject = Assert.Single(restored.RootObjects);
        ParticleSystem restoredSystem = Assert.IsType<ParticleSystem>(Assert.Single(restoredObject.Components));

        Assert.Equal(7.5f, restoredSystem.Main.Duration, 3);
        Assert.False(restoredSystem.Main.Looping);
        Assert.Equal(321, restoredSystem.Main.MaxParticles);
        Assert.Equal(ParticleShapeType.Sphere, restoredSystem.Shape.Shape);
        Assert.Equal(3.25f, restoredSystem.Shape.Radius, 3);
        Assert.Equal(2, restoredSystem.Emission.Bursts.Count);
        Assert.Equal(0.5f, restoredSystem.Emission.Bursts[0].Time, 3);
        Assert.Equal(12f, restoredSystem.Emission.Bursts[0].Count.Evaluate(0f, 0f), 3);
        Assert.Equal(2, restoredSystem.Emission.Bursts[0].Cycles);
        Assert.True(restoredSystem.ColorOverLifetime.Enabled);
        Assert.Equal(ParticleBlendMode.Additive, restoredSystem.Renderer.BlendMode);
        Assert.Equal(ParticleRenderMode.StretchedBillboard, restoredSystem.Renderer.RenderMode);
        Assert.Equal(0f, restoredSystem.ColorOverLifetime.Color.Evaluate(1f, 0f).A, 3);
    }

    [Fact]
    public void ComponentRegistry_CreatesParticleSystem()
    {
        ComponentRegistry registry = new();
        registry.Register(() => new ParticleSystem());
        Component? component = registry.Create("ParticleSystem");
        Assert.IsType<ParticleSystem>(component);
    }
}