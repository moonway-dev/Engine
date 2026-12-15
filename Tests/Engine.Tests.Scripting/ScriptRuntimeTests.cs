namespace Engine.Tests.Scripting;

using Engine.Core;
using Engine.Core.Networking;
using Engine.Mathematics;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;
using Engine.Scripting;
using Xunit;

public sealed class ScriptRuntimeTests : IDisposable
{
    private readonly string _root;

    public ScriptRuntimeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-script-runtime-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ScriptingModule CreateModule()
    {
        ScriptingModule module = new(_root);
        module.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        return module;
    }

    private static readonly string LifecycleSource = """
        using Engine.Mathematics;
        using Engine.Scripting;

        public sealed class LifecycleScript : ScriptBehaviour
        {
            public int EnableCount { get; set; }
            public int StartCount { get; set; }
            public int UpdateCount { get; set; }
            public int FixedUpdateCount { get; set; }
            public int DisableCount { get; set; }
            public int DestroyCount { get; set; }
            public float LastDelta { get; set; }
            public float LastFixedDelta { get; set; }

            public override void OnEnable() => EnableCount++;
            public override void OnStart() => StartCount++;
            public override void OnUpdate() { UpdateCount++; LastDelta = Time.DeltaTime; }
            public override void OnFixedUpdate() { FixedUpdateCount++; LastFixedDelta = Time.DeltaTime; }
            public override void OnDisable() => DisableCount++;
            public override void OnDestroy() => DestroyCount++;
        }
        """;

    [Fact]
    public void ScriptAttachedDuringPlayRunsAndCleansUp()
    {
        File.WriteAllText(Path.Combine(_root, "LifecycleScript.cs"), LifecycleSource);
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("Dynamic lifecycle");
        module.AttachScene(scene);
        module.BeginPlay(scene);
        Script script = (Script)scene.CreateObject("Spawned").AddComponent("LifecycleScript");
        object behaviour = script.Instance!;
        Type type = behaviour.GetType();
        module.Update(new FrameTime(1f / 60f, 1f / 60f, 0, 1f / 60f, 0));
        Assert.Equal(1, (int)type.GetProperty("StartCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("UpdateCount")!.GetValue(behaviour)!);
        module.EndPlay(scene);
        Assert.Equal(1, (int)type.GetProperty("DisableCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("DestroyCount")!.GetValue(behaviour)!);
    }

    [Fact]
    public void PersistentScriptsKeepTheirInstanceAndLifecycleAcrossSceneChanges()
    {
        File.WriteAllText(Path.Combine(_root, "LifecycleScript.cs"), LifecycleSource);
        using ScriptingModule module = CreateModule();
        SceneModel previous = new("Previous");
        SceneModel next = new("Next");
        module.AttachScene(previous);
        GameObject persistent = previous.CreateObject("Persistent");
        persistent.DontDestroyOnLoad();
        Script script = (Script)persistent.AddComponent("LifecycleScript");
        Script transient = (Script)previous.CreateObject("Transient").AddComponent("LifecycleScript");
        module.BeginPlay(previous);
        FrameTime frame = new(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);
        module.Update(frame);
        object behaviour = script.Instance!;
        object transientBehaviour = transient.Instance!;
        Type type = behaviour.GetType();
        previous.MoveDontDestroyOnLoadTo(next);
        module.DetachScene(previous);
        module.AttachScene(next);
        module.BeginPlay(next);
        module.Update(frame);
        Assert.Same(behaviour, script.Instance);
        Assert.Equal(1, (int)type.GetProperty("EnableCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("StartCount")!.GetValue(behaviour)!);
        Assert.Equal(2, (int)type.GetProperty("UpdateCount")!.GetValue(behaviour)!);
        Assert.Equal(0, (int)type.GetProperty("DestroyCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("DestroyCount")!.GetValue(transientBehaviour)!);
        module.EndPlay(next);
        Assert.Equal(1, (int)type.GetProperty("DestroyCount")!.GetValue(behaviour)!);
    }

    [Fact]
    public void PublicScriptFacadesWorkFromCompiledGameplayCode()
    {
        File.WriteAllText(Path.Combine(_root, "Facades.cs"), """
            using Engine.Scripting;

            public sealed class Facades : ScriptBehaviour
            {
                public override void OnEnable()
                {
                    if (Application.IsPlaying && Application.IsEditor && Scene.Name == "Play")
                    {
                        Time.TimeScale = Mathf.Lerp(0f, 1f, 0.5f);
                        Engine.Scripting.Scene.CreateObject("Created by script");
                        Quality.ApplyVirtualizedGeometryPreset(QualityPreset.Ultra);
                        Quality.VirtualizedGeometry = Quality.VirtualizedGeometry with { ForcedClusterLevel = 2 };
                        _ = Screen.Width;
                        _ = Cursor.Position;
                        _ = GameRandom.InsideUnitCircle();
                        Application.Quit(7);
                    }
                }
            }
            """);
        var context = ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context;
        File.WriteAllText(Path.Combine(_root, "PBR.slang"), "");
        var renderer = new Engine.Rendering.RendererModule(new Engine.RHI.RhiModule(new UnusedRhiFactory()), _root);
        using ScriptingModule module = new(_root) { Renderer = renderer, AssetsRoot = _root };
        int exitCode = -1;
        int geometryChanges = 0;
        module.ScriptQuitRequested = value => exitCode = value;
        module.Initialize(context);
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        module.GeometrySettingsChanged = _ => geometryChanges++;

        SceneModel scene = new("Play");
        module.AttachScene(scene);
        scene.CreateObject("Actor").AddComponent("Facades");
        module.BeginPlay(scene);

        Assert.Equal(0.5f, context.Clock.TimeScale);
        Assert.NotNull(scene.FindByName("Created by script"));
        Assert.Equal(2, renderer.VirtualizedGeometry.ForcedClusterLevel);
        Assert.Equal(4f, renderer.VirtualizedGeometry.DicingRate);
        Assert.Equal(2, geometryChanges);
        Assert.Equal(-1, exitCode);
        context.Dispatcher.Process();
        Assert.Equal(7, exitCode);
        Assert.False(context.IsExitRequested);
    }

    private sealed class UnusedRhiFactory : Engine.RHI.IRhiFactory
    {
        public string Name => "Unused";
        public Engine.RHI.GraphicsBackend Backend => Engine.RHI.GraphicsBackend.Null;
        public bool IsSupported() => true;
        public Engine.RHI.IRHI Create(ILogger logger) => throw new NotSupportedException();
    }

    [Fact]
    public void FixedTickStartsBehaviourBeforeSimulationAndUsesFixedDelta()
    {
        File.WriteAllText(Path.Combine(_root, "LifecycleScript.cs"), LifecycleSource);
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("Fixed lifecycle");
        module.AttachScene(scene);
        Script script = (Script)scene.CreateObject("Actor").AddComponent("LifecycleScript");
        module.BeginPlay(scene);
        module.FixedUpdate(new FrameTime(1f / 144f, 1f / 144f, 0.5f, 0.02f, 0));
        object behaviour = script.Instance!;
        Type type = behaviour.GetType();
        Assert.Equal(1, (int)type.GetProperty("StartCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("FixedUpdateCount")!.GetValue(behaviour)!);
        Assert.Equal(0, (int)type.GetProperty("UpdateCount")!.GetValue(behaviour)!);
        Assert.Equal(0.02f, (float)type.GetProperty("LastFixedDelta")!.GetValue(behaviour)!);
    }

    [Fact]
    public void PlayLifecycle_StartUpdatePauseStepDestroy()
    {
        File.WriteAllText(Path.Combine(_root, "LifecycleScript.cs"), LifecycleSource);
        using ScriptingModule module = CreateModule();
        SceneModel editScene = new("Lifecycle");
        module.AttachScene(editScene);
        GameObject gameObject = editScene.CreateObject("Actor");
        Script script = (Script)gameObject.AddComponent("LifecycleScript");

        SceneModel playScene = editScene.Clone(CloneIdPolicy.PreserveIds);
        module.BeginPlay(playScene);
        Script playScript = Assert.IsAssignableFrom<Script>(playScene.FindComponentById(script.Id));

        FrameTime time = new(1f / 60f, 1f / 60f, 0.5f, 1f / 30f, 0);
        module.Update(time);
        module.FixedUpdate(time);
        module.Update(time);

        ScriptBehaviour behaviour = (ScriptBehaviour)playScript.Instance!;
        Type type = behaviour.GetType();
        Assert.Equal(1, (int)type.GetProperty("EnableCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("StartCount")!.GetValue(behaviour)!);
        Assert.Equal(2, (int)type.GetProperty("UpdateCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("FixedUpdateCount")!.GetValue(behaviour)!);
        Assert.Equal(1f / 60f, (float)type.GetProperty("LastDelta")!.GetValue(behaviour)!);

        module.Pause();
        module.Update(time);
        module.FixedUpdate(time);
        Assert.Equal(2, (int)type.GetProperty("UpdateCount")!.GetValue(behaviour)!);

        module.Step();
        module.Update(time);
        module.FixedUpdate(time);
        Assert.Equal(3, (int)type.GetProperty("UpdateCount")!.GetValue(behaviour)!);

        module.EndPlay(playScene);
        Assert.Equal(1, (int)type.GetProperty("DisableCount")!.GetValue(behaviour)!);
        Assert.Equal(1, (int)type.GetProperty("DestroyCount")!.GetValue(behaviour)!);
        Assert.False(playScript.HasInstance);
    }

    [Fact]
    public void DisabledComponent_IsNotTicked()
    {
        File.WriteAllText(Path.Combine(_root, "LifecycleScript.cs"), LifecycleSource);
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("Disabled");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Actor");
        Script script = (Script)gameObject.AddComponent("LifecycleScript");
        module.BeginPlay(scene);

        gameObject.Active = false;
        FrameTime time = new(1f / 60f, 1f / 60f, 1f, 1f / 30f, 0);
        module.Update(time);
        ScriptBehaviour behaviour = (ScriptBehaviour)script.Instance!;
        Assert.Equal(0, (int)behaviour.GetType().GetProperty("UpdateCount")!.GetValue(behaviour)!);

        gameObject.Active = true;
        module.Update(time);
        Assert.Equal(1, (int)behaviour.GetType().GetProperty("UpdateCount")!.GetValue(behaviour)!);
    }

    [Fact]
    public void PhysicsFacade_WithWiredModule_DrivesBodies()
    {
        File.WriteAllText(Path.Combine(_root, "FacadeScript.cs"), """
            public sealed class FacadeScript : ScriptBehaviour
            {
                public bool GroundedOnStart;

                public override void OnStart()
                {
                    GroundedOnStart = IsGrounded(1.2f);
                }
            }
            """);
        using ScriptingModule scripting = CreateModule();
        Engine.Physics.PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        scripting.Physics = physics;
        scripting.Recompile();

        SceneModel scene = new("Facade");
        GameObject ground = scene.CreateObject("Ground");
        ground.AddComponent<Engine.Physics.Rigidbody>().Kind = Engine.Physics.RigidBodyKind.Static;
        ground.AddComponent<Engine.Physics.BoxCollider>().Size = new Vector3(24f, 0.5f, 24f);
        ground.Transform.Position = new Vector3(0f, -0.25f, 0f);
        GameObject player = scene.CreateObject("Player");
        player.Transform.Position = new Vector3(0f, 1f, 0f);
        Engine.Physics.Rigidbody rigidBody = player.AddComponent<Engine.Physics.Rigidbody>();
        rigidBody.Kind = Engine.Physics.RigidBodyKind.Dynamic;
        rigidBody.Mass = 2f;
        player.AddComponent<Engine.Physics.BoxCollider>().Size = new Vector3(1.4f, 1.4f, 1.4f);
        Script script = Assert.IsAssignableFrom<Script>(player.AddComponent("FacadeScript"));

        physics.AttachScene(scene);
        scripting.AttachScene(scene);
        FrameTime time = new(1f / 60f, 1f / 60f, 0f, 1f / 60f, 0);
        physics.Update(time);
        scripting.AlwaysPlay = true;
        scripting.Update(time);

        Assert.True(Physics.HasBody(player));
        Assert.Equal(2f, Physics.GetMass(player), 2f);
        Engine.Scripting.Physics.AddImpulse(player, Vector3.Up * 10f);
        Assert.InRange(Physics.GetLinearVelocity(player).Y, 4.9f, 5.1f);
        Assert.True(Physics.IsGrounded(player, 1.2f));
        Assert.True(script.HasInstance);
        ScriptBehaviour behaviour = Assert.IsAssignableFrom<ScriptBehaviour>(script.Instance)!;
        Assert.True((bool)behaviour.GetType().GetField("GroundedOnStart")!.GetValue(behaviour)!);

        Engine.Scripting.Physics.Sleep(player);
        Assert.True(Physics.IsSleeping(player));
        Engine.Scripting.Physics.Wake(player);
        Assert.False(Physics.IsSleeping(player));

        rigidBody.Enabled = false;
        Assert.False(Physics.HasBody(player));
        Assert.Equal(0f, Physics.GetMass(player));
        Assert.Equal(Vector3.Zero, Physics.GetLinearVelocity(player));
        Engine.Scripting.Physics.SetLinearVelocity(player, Vector3.Up);
        Engine.Scripting.Physics.AddImpulse(player, Vector3.Up * 10f);
        Assert.Equal(Vector3.Zero, Physics.GetLinearVelocity(player));

        rigidBody.Enabled = true;
        physics.Update(time);
        Assert.True(Physics.HasBody(player));
        Assert.Equal(Vector3.Zero, Physics.GetLinearVelocity(player));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PhysicsQueriesSynchronizeOnceAndRespectTheIgnoredBody(int ignoreKind)
    {
        using ScriptingModule scripting = CreateModule();
        var physics = new Engine.Physics.PhysicsModule();
        physics.Initialize(ApplicationBuilder.Create().Build().Context);
        scripting.Physics = physics;
        try
        {
            var scene = new SceneModel("Queries");
            var front = scene.CreateObject("Front");
            front.Transform.Position = new Vector3(0f, 3f, 0f);
            front.AddComponent<Engine.Physics.Rigidbody>().Kind = Engine.Physics.RigidBodyKind.Dynamic;
            front.AddComponent<Engine.Physics.BoxCollider>().Size = Vector3.One;
            var back = scene.CreateObject("Back");
            back.AddComponent<Engine.Physics.BoxCollider>().Size = Vector3.One;
            var mesh = scene.CreateObject("Mesh probe");
            mesh.Transform.Position = new Vector3(20f, 0f, 0f);
            mesh.AddComponent<Engine.Physics.MeshCollider>();
            var meshData = new PhysicsMeshData([Vector3.Zero, Vector3.Right, Vector3.Forward], [0, 1, 2]);
            int synchronizations = 0;
            physics.MeshDataResolver = _ => { synchronizations++; return meshData; };
            GameObject? ignored = ignoreKind == 0 ? null : ignoreKind == 1 ? front : scene.CreateObject("No body");
            physics.AttachScene(scene);

            var origin = new Vector3(0f, 5f, 0f);
            var ray = Assert.IsType<ScriptRayHit>(Physics.RayCast(origin, Vector3.Down, 10f, ignored));
            Assert.Equal(1, synchronizations);
            Assert.Equal(ignoreKind == 1 ? 4.5f : 1.5f, ray.Distance, 3);

            back.Transform.Position = new Vector3(0f, -1f, 0f);
            var sphere = Assert.IsType<ScriptRayHit>(Physics.SphereCast(origin, Vector3.Down, 10f, 0.25f, ignored));
            Assert.Equal(2, synchronizations);
            Assert.Equal(ignoreKind == 1 ? 5.25f : 1.25f, sphere.Distance, 2);
        }
        finally
        {
            physics.Shutdown();
        }
    }

    [Fact]
    public void PhysicsFacade_WithoutModule_ReturnsDefaults()
    {
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("Facade");
        GameObject gameObject = scene.CreateObject("Actor");
        Assert.Equal(Vector3.Zero, Physics.GetLinearVelocity(gameObject));
        Assert.Equal(0f, Physics.GetMass(gameObject));
        Assert.False(Physics.HasBody(gameObject));
        Assert.False(Physics.IsGrounded(gameObject, 1f));
        Assert.Null(Physics.RayCast(Vector3.Up, Vector3.Down, 5f));
        Engine.Scripting.Physics.SetLinearVelocity(gameObject, Vector3.Up);
        Engine.Scripting.Physics.AddImpulse(gameObject, Vector3.Up);
        Engine.Scripting.Physics.Wake(gameObject);
    }

    [Fact]
    public void AlwaysPlay_TicksAttachedScenes()
    {
        File.WriteAllText(Path.Combine(_root, "LifecycleScript.cs"), LifecycleSource);
        using ScriptingModule module = CreateModule();
        module.AlwaysPlay = true;
        SceneModel scene = new("Always");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Actor");
        gameObject.AddComponent("LifecycleScript");
        Script script = gameObject.GetComponent<Script>()!;

        FrameTime time = new(1f / 60f, 1f / 60f, 1f, 1f / 30f, 0);
        module.Update(time);
        Assert.NotNull(script);
        ScriptBehaviour behaviour = Assert.IsAssignableFrom<ScriptBehaviour>(script.Instance);
        Assert.Equal(1, (int)behaviour.GetType().GetProperty("UpdateCount")!.GetValue(behaviour)!);
    }

    [Fact]
    public void PhysicsReplayRunsHistoricalInputsScriptsThenPhysicsAndRestoresTime()
    {
        float previousDelta = Time.DeltaTime;
        float previousUnscaledDelta = Time.UnscaledDeltaTime;
        float previousTotal = Time.TotalTime;
        float previousFixedDelta = Time.FixedDeltaTime;
        ulong previousTick = Time.FixedTick;
        bool previousReplaying = Time.IsReplaying;
        File.WriteAllText(Path.Combine(_root, "ReplaySafeScript.cs"), """
            using Engine.Mathematics;
            using Engine.Scene;
            using Engine.Scripting;

            public sealed class ReplaySafeScript : ScriptBehaviour, IReplayableFixedScript
            {
                public int NormalFixedCalls;
                public int InputValue;
                public bool SawReplay;
                public ulong SeenTick;
                public float SeenDelta;
                public float SeenTotal;
                public float SeenFixedDelta;
                public bool SendAccepted;
                public bool ThrowOnReplay;
                private NetworkManager _manager;
                private NetworkIdentity _identity;

                public override void OnStart()
                {
                    _manager = Scene.EnumerateHierarchy().SelectMany(item => item.Components).OfType<NetworkManager>().Single();
                    _identity = Owner.GetComponent<NetworkIdentity>();
                    _manager.InputReceived += ReceiveInput;
                }

                public override void OnFixedUpdate() => NormalFixedCalls++;

                public void OnReplayFixedUpdate()
                {
                    SawReplay = Time.IsReplaying;
                    SeenTick = Time.FixedTick;
                    SeenDelta = Time.DeltaTime;
                    SeenTotal = Time.TotalTime;
                    SeenFixedDelta = Time.FixedDeltaTime;
                    _manager.Status += "-script";
                    SendAccepted = _manager.SendInput(_identity, new byte[] { 9 });
                    Physics.AddImpulse(Owner, Vector3.Right);
                    if (ThrowOnReplay)
                        throw new InvalidOperationException();
                }

                private void ReceiveInput(NetworkIdentity identity, ReadOnlyMemory<byte> input)
                {
                    if (ReferenceEquals(identity, _identity))
                        InputValue += input.Span[0];
                }
            }
            """);

        Engine.Physics.PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        using ScriptingModule scripting = new(_root) { Physics = physics };
        scripting.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        Assert.True(scripting.LastCompileSuccessful, string.Join(" | ", scripting.LastErrors));
        var scene = new SceneModel("Replay");
        NetworkManager manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.LocalPlayerId = 1;
        NetworkIdentity identity;
        GameObject body = scene.CreateObject("Body");
        body.AddComponent<Engine.Physics.Rigidbody>().Mass = 1f;
        body.AddComponent<Engine.Physics.BoxCollider>();
        identity = body.AddComponent<NetworkIdentity>();
        identity.NetworkId = 123;
        identity.OwnerId = 1;
        Script script = Assert.IsAssignableFrom<Script>(body.AddComponent("ReplaySafeScript"));
        int sendCalls = 0;
        manager.BindInputSender((_, _) => { sendCalls++; return true; });
        physics.AttachScene(scene);
        scripting.AttachScene(scene);
        scripting.BeginPlay(scene);
        FrameTime normalTime = new(0.01f, 0.02f, 2f, 0.03f, 4, FixedTick: 5);
        scripting.FixedUpdate(normalTime);
        ScriptBehaviour behaviour = Assert.IsAssignableFrom<ScriptBehaviour>(script.Instance);
        typeof(Engine.Scripting.Time).GetProperty(nameof(Engine.Scripting.Time.DeltaTime))!.SetValue(null, 0.7f);
        typeof(Engine.Scripting.Time).GetProperty(nameof(Engine.Scripting.Time.UnscaledDeltaTime))!.SetValue(null, 0.8f);
        typeof(Engine.Scripting.Time).GetProperty(nameof(Engine.Scripting.Time.TotalTime))!.SetValue(null, 9f);
        typeof(Engine.Scripting.Time).GetProperty(nameof(Engine.Scripting.Time.FixedDeltaTime))!.SetValue(null, 0.9f);
        typeof(Engine.Scripting.Time).GetProperty(nameof(Engine.Scripting.Time.FixedTick))!.SetValue(null, 17UL);
        var replayTime = new FrameTime(0.1f, 0.2f, 12f, 0.025f, 8, FixedTick: 42);
        var replayInputs = new NetworkInputFrame(42, [new NetworkInputCommand(1, 123, new byte[] { 3 })]);
        manager.Status = "";

        physics.ReplayFixedUpdate(replayTime, replayInputs);

        Assert.Equal(3, (int)behaviour.GetType().GetField("InputValue")!.GetValue(behaviour)!);
        Assert.True((bool)behaviour.GetType().GetField("SawReplay")!.GetValue(behaviour)!);
        Assert.Equal(42UL, (ulong)behaviour.GetType().GetField("SeenTick")!.GetValue(behaviour)!);
        Assert.Equal(0.025f, (float)behaviour.GetType().GetField("SeenDelta")!.GetValue(behaviour)!);
        Assert.Equal(12f, (float)behaviour.GetType().GetField("SeenTotal")!.GetValue(behaviour)!);
        Assert.Equal(0.025f, (float)behaviour.GetType().GetField("SeenFixedDelta")!.GetValue(behaviour)!);
        Assert.Equal("-script", manager.Status);
        Assert.False((bool)behaviour.GetType().GetField("SendAccepted")!.GetValue(behaviour)!);
        Assert.Equal(0, sendCalls);
        Assert.InRange(Physics.GetLinearVelocity(body).X, 0.99f, 1.01f);
        Assert.False(Engine.Scripting.Time.IsReplaying);
        Assert.Equal(17UL, Engine.Scripting.Time.FixedTick);
        Assert.Equal(0.7f, Engine.Scripting.Time.DeltaTime);
        Assert.Equal(0.8f, Engine.Scripting.Time.UnscaledDeltaTime);
        Assert.Equal(9f, Engine.Scripting.Time.TotalTime);
        Assert.Equal(0.9f, Engine.Scripting.Time.FixedDeltaTime);
        Assert.Throws<InvalidOperationException>(() => physics.ReplayFixedUpdate(replayTime, replayInputs));
        Assert.Throws<InvalidOperationException>(() => physics.ReplayFixedUpdate(replayTime with { FixedTick = 41 },
            replayInputs));
        behaviour.GetType().GetField("ThrowOnReplay")!.SetValue(behaviour, true);
        Assert.Throws<InvalidOperationException>(() => physics.ReplayFixedUpdate(replayTime with { FixedTick = 43 },
            new NetworkInputFrame(43, [])));
        Assert.False(manager.IsReplaying);
        Assert.False(Engine.Scripting.Time.IsReplaying);
        Assert.Equal(17UL, Engine.Scripting.Time.FixedTick);
        Assert.Equal(0.7f, Engine.Scripting.Time.DeltaTime);
        Assert.Equal(0.8f, Engine.Scripting.Time.UnscaledDeltaTime);
        Assert.Equal(9f, Engine.Scripting.Time.TotalTime);
        Assert.Equal(0.9f, Engine.Scripting.Time.FixedDeltaTime);
        physics.Shutdown();
        Time.DeltaTime = previousDelta;
        Time.UnscaledDeltaTime = previousUnscaledDelta;
        Time.TotalTime = previousTotal;
        Time.FixedDeltaTime = previousFixedDelta;
        Time.FixedTick = previousTick;
        Time.IsReplaying = previousReplaying;
    }

    [Fact]
    public void PhysicsReplayRejectsScriptsAddedByInputCallbackBeforeRunningReplayScripts()
    {
        File.WriteAllText(Path.Combine(_root, "ReplayRosterScript.cs"), """
            using Engine.Scripting;

            public sealed class ReplayRosterScript : ScriptBehaviour, IReplayableFixedScript
            {
                public int ReplayCalls;
                public void OnReplayFixedUpdate() => ReplayCalls++;
            }

            public sealed class AddedUnsafeScript : ScriptBehaviour
            {
                public int FixedCalls;
                public override void OnFixedUpdate() => FixedCalls++;
            }
            """);
        Engine.Physics.PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        using ScriptingModule scripting = new(_root) { Physics = physics };
        scripting.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        Assert.True(scripting.LastCompileSuccessful, string.Join(" | ", scripting.LastErrors));
        var scene = new SceneModel("Replay roster mutation");
        NetworkManager manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.LocalPlayerId = 1;
        GameObject owner = scene.CreateObject("Replay owner");
        NetworkIdentity identity = owner.AddComponent<NetworkIdentity>();
        identity.NetworkId = 123;
        identity.OwnerId = 1;
        Script replayScript = Assert.IsAssignableFrom<Script>(owner.AddComponent("ReplayRosterScript"));
        physics.AttachScene(scene);
        scripting.AttachScene(scene);
        scripting.BeginPlay(scene);
        scripting.FixedUpdate(new FrameTime(0.01f, 0.01f, 1f, 0.02f, 0, FixedTick: 1));
        ScriptBehaviour replayBehaviour = Assert.IsAssignableFrom<ScriptBehaviour>(replayScript.Instance);
        int replayInputCalls = 0;
        manager.InputReceived += (_, _) =>
        {
            replayInputCalls++;
            scene.CreateObject("Late script owner").AddComponent("AddedUnsafeScript");
        };

        Assert.Throws<InvalidOperationException>(() => physics.ReplayFixedUpdate(
            new FrameTime(0.01f, 0.01f, 2f, 0.02f, 1, FixedTick: 2),
            new NetworkInputFrame(2, [new NetworkInputCommand(1, 123, new byte[] { 3 })])));

        Assert.Equal(1, replayInputCalls);
        Assert.Equal(0, (int)replayBehaviour.GetType().GetField("ReplayCalls")!.GetValue(replayBehaviour)!);
        Assert.False(Engine.Scripting.Time.IsReplaying);
        physics.Shutdown();
    }

    [Fact]
    public void PhysicsReplayRejectsScriptsWithoutReplayContractBeforeWorldChanges()
    {
        float previousDelta = Time.DeltaTime;
        float previousUnscaledDelta = Time.UnscaledDeltaTime;
        float previousTotal = Time.TotalTime;
        float previousFixedDelta = Time.FixedDeltaTime;
        ulong previousTick = Time.FixedTick;
        bool previousReplaying = Time.IsReplaying;
        File.WriteAllText(Path.Combine(_root, "UnsafeFixedScript.cs"), """
            using Engine.Scripting;

            public sealed class UnsafeFixedScript : ScriptBehaviour
            {
                public int FixedCalls;
                public override void OnFixedUpdate() => FixedCalls++;
            }
            """);
        Engine.Physics.PhysicsModule physics = new();
        physics.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        using ScriptingModule scripting = new(_root) { Physics = physics };
        scripting.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        Assert.True(scripting.LastCompileSuccessful, string.Join(" | ", scripting.LastErrors));
        var scene = new SceneModel("Unsafe replay");
        NetworkManager manager = scene.CreateObject("Manager").AddComponent<NetworkManager>();
        manager.Mode = NetworkMode.Host;
        manager.LocalPlayerId = 1;
        GameObject body = scene.CreateObject("Body");
        body.AddComponent<Engine.Physics.Rigidbody>().Mass = 1f;
        body.AddComponent<Engine.Physics.BoxCollider>();
        NetworkIdentity identity = body.AddComponent<NetworkIdentity>();
        identity.NetworkId = 123;
        identity.OwnerId = 1;
        Script script = Assert.IsAssignableFrom<Script>(body.AddComponent("UnsafeFixedScript"));
        physics.AttachScene(scene);
        scripting.AttachScene(scene);
        scripting.BeginPlay(scene);
        scripting.FixedUpdate(new FrameTime(0.01f, 0.01f, 1f, 0.02f, 0, FixedTick: 1));
        Vector3 position = body.Transform.Position;
        Vector3 velocity = Physics.GetLinearVelocity(body);
        int applyCalls = 0;
        manager.InputReceived += (_, _) => applyCalls++;

        Assert.Throws<InvalidOperationException>(() => physics.ReplayFixedUpdate(
            new FrameTime(0.01f, 0.01f, 2f, 0.02f, 1, FixedTick: 2),
            new NetworkInputFrame(2, [new NetworkInputCommand(1, 123, new byte[] { 3 })])));

        Assert.Equal(0, applyCalls);
        Assert.Equal(position, body.Transform.Position);
        Assert.Equal(velocity, Physics.GetLinearVelocity(body));
        Assert.False(Engine.Scripting.Time.IsReplaying);
        physics.Shutdown();
        Time.DeltaTime = previousDelta;
        Time.UnscaledDeltaTime = previousUnscaledDelta;
        Time.TotalTime = previousTotal;
        Time.FixedDeltaTime = previousFixedDelta;
        Time.FixedTick = previousTick;
        Time.IsReplaying = previousReplaying;
    }
}
