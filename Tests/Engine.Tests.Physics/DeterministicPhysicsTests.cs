using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Engine.Core.Networking;
using Engine.Scripting;
using System.Reflection;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class DeterministicPhysicsTests
{
    private const float Step = 1f / 60f;
    private static readonly FrameTime Frame = new(Step, Step, 0, Step, 0);

    [Fact]
    public void IdenticalWorldsProduceIdenticalSnapshotsForTheSameFixedInputs()
    {
        using var first = CreateScenario();
        using var second = CreateScenario();

        Simulate(first, 180);
        Simulate(second, 180);

        Assert.Equal(first.Module.World.Simulation.Snapshot(), second.Module.World.Simulation.Snapshot());
        Assert.Equal(first.Body.Transform.Position, second.Body.Transform.Position);
    }

    [Fact]
    public void RestoringSnapshotAndReplayingInputsReproducesWorldState()
    {
        using var scenario = CreateScenario();
        Simulate(scenario, 45);
        PhysicsRollbackSnapshot checkpoint = scenario.Module.CaptureRollbackState();

        Simulate(scenario, 120, 45);
        byte[] expected = scenario.Module.World.Simulation.Snapshot();
        Vector3 expectedPosition = scenario.Body.Transform.Position;
        Vector3 expectedVelocity = scenario.Module.World.GetBodyLinearVelocity(scenario.Module.TryGetBodyHandle(scenario.Body, out var firstHandle) ? firstHandle : throw new InvalidOperationException());

        scenario.Module.RestoreRollbackState(checkpoint);
        Simulate(scenario, 120, 45);

        Assert.Equal(expected, scenario.Module.World.Simulation.Snapshot());
        Assert.Equal(expectedPosition, scenario.Body.Transform.Position);
        Assert.Equal(expectedVelocity, scenario.Module.World.GetBodyLinearVelocity(scenario.Module.TryGetBodyHandle(scenario.Body, out var replayHandle) ? replayHandle : throw new InvalidOperationException()));
    }

    [Fact]
    public void NetworkTimelineLateAuthorityReplaysPhysicsToCleanAuthoritativeWorld()
    {
        using var replayed = CreatePhysicsTimelineScenario();
        using var authoritative = CreatePhysicsTimelineScenario();
        replayed.Timeline.AdvanceFixed(PhysicsInputFrame(1, 1));
        replayed.Timeline.AdvanceFixed(PhysicsInputFrame(2, 2));
        replayed.Timeline.AdvanceFixed(PhysicsInputFrame(3, 3));
        authoritative.Timeline.AdvanceFixed(PhysicsInputFrame(1, 1));
        authoritative.Timeline.AdvanceFixed(PhysicsInputFrame(2, 7));
        authoritative.Timeline.AdvanceFixed(PhysicsInputFrame(3, 3));

        Assert.True(replayed.Timeline.ApplyAuthoritativeFrame(PhysicsInputFrame(2, 7)));

        Assert.Equal(authoritative.Module.World.Simulation.Snapshot(), replayed.Module.World.Simulation.Snapshot());
        Assert.Equal(authoritative.Body.Transform.Position, replayed.Body.Transform.Position);
        Assert.Equal(authoritative.Module.World.GetBodyLinearVelocity(authoritative.Handle),
            replayed.Module.World.GetBodyLinearVelocity(replayed.Handle));
    }

    [Fact]
    public void PhysicsReplayRejectsNestedSimulateAndReplayFromScriptRunner()
    {
        using var scenario = CreateScenario();
        Exception? simulateException = null;
        Exception? replayException = null;
        int replayCallbacks = 0;
        Vector3 positionBeforeReplay = scenario.Body.Transform.Position;
        byte[] worldBeforeReplay = scenario.Module.World.Simulation.Snapshot();
        scenario.Module.ReplayScripts = (_, _, _) =>
        {
            replayCallbacks++;
            try
            {
                scenario.Module.SimulateOnce(Frame);
            }
            catch (Exception exception)
            {
                simulateException = exception;
            }
            try
            {
                scenario.Module.ReplayFixedUpdate(Frame);
            }
            catch (Exception exception)
            {
                replayException = exception;
            }
        };

        scenario.Module.ReplayFixedUpdate(Frame);

        Assert.Equal(1, replayCallbacks);
        Assert.IsType<InvalidOperationException>(simulateException);
        Assert.IsType<InvalidOperationException>(replayException);
        Assert.NotEqual(worldBeforeReplay, scenario.Module.World.Simulation.Snapshot());
        Assert.NotEqual(positionBeforeReplay, scenario.Body.Transform.Position);
    }

    [Fact]
    public void RollbackRestoresStaticTransformsAndReplaysWithoutChangingUnregisteredObjects()
    {
        using var scenario = CreateScenario();
        GameObject ground = scenario.Scene.FindByName("Ground")!;
        GameObject decoration = scenario.Scene.CreateObject("Decoration");
        decoration.Transform.Position = new Vector3(3f, 4f, 5f);
        for (int i = 0; i < 20; i++)
            scenario.Module.FixedUpdate(Frame);
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();
        Vector3 capturedGroundPosition = ground.Transform.Position;
        Quaternion capturedGroundRotation = ground.Transform.Rotation;

        Simulate(scenario, 45, 200);
        byte[] expected = scenario.Module.World.Simulation.Snapshot();
        Vector3 expectedPosition = scenario.Body.Transform.Position;
        ground.Transform.Position = new Vector3(12f, 7f, -3f);
        ground.Transform.Rotation = Quaternion.FromAxisAngle(Vector3.UnitY, 0.6f);
        decoration.Transform.Position = new Vector3(20f, 30f, 40f);

        scenario.Module.RestoreRollbackState(snapshot);

        Assert.Equal(capturedGroundPosition, ground.Transform.Position);
        Assert.Equal(capturedGroundRotation, ground.Transform.Rotation);
        Assert.Equal(new Vector3(20f, 30f, 40f), decoration.Transform.Position);
        Simulate(scenario, 45, 200);

        Assert.Equal(expected, scenario.Module.World.Simulation.Snapshot());
        Assert.Equal(expectedPosition, scenario.Body.Transform.Position);
    }

    [Fact]
    public void RollbackSnapshotRestoresComponentAndScriptState()
    {
        Func<Script, object?>? previousFactory = ScriptHost.InstanceFactory;
        var scene = new Scene.Scene("Rollback participants");
        var ground = scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<BoxCollider>().Size = new Vector3(20f, 1f, 20f);
        var body = scene.CreateObject("Body");
        body.Transform.Position = new Vector3(0f, 3f, 0f);
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>().Size = Vector3.One;
        var participant = body.AddComponent(new RollbackParticipantComponent { Value = 17 });
        var scriptState = new DerivedRollbackScriptState { Counter = 23, Name = "captured", Direction = new Vector3(1f, 2f, 3f) };
        ScriptHost.InstanceFactory = _ => scriptState;
        var script = body.AddComponent(new Script { Script = "RollbackStateTest" });
        var wheel = body.AddComponent<WheelCollider>();
        wheel.Radius = 0.45f;
        wheel.MotorTorque = 31f;

        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            module.FixedUpdate(Frame);
            for (int i = 0; i < 120; i++)
                module.FixedUpdate(Frame);
            PhysicsRollbackSnapshot snapshot = module.CaptureRollbackState();
            bool grounded = wheel.IsGrounded;
            float compression = wheel.Compression;
            Vector3 contactPoint = wheel.ContactPoint;
            float linearDamping = body.GetComponent<Rigidbody>()!.LinearDamping;
            Vector3 gravity = module.Gravity;

            participant.Value = 91;
            participant.CorruptCapturedBuffer();
            scriptState.Counter = 73;
            scriptState.ChangeInheritedCounter(55);
            scriptState.Name = "changed";
            scriptState.Direction = new Vector3(7f, 8f, 9f);
            wheel.MotorTorque = 99f;
            body.GetComponent<Rigidbody>()!.LinearDamping = 8f;
            module.Gravity = new Vector3(0f, -2f, 0f);
            module.FixedUpdate(Frame);

            module.RestoreRollbackState(snapshot);

            Assert.Equal(17, participant.Value);
            Assert.Equal(23, scriptState.Counter);
            Assert.Equal("captured", scriptState.Name);
            Assert.Equal(new Vector3(1f, 2f, 3f), scriptState.Direction);
            Assert.Equal(0.45f, wheel.Radius);
            Assert.Equal(31f, wheel.MotorTorque);
            Assert.Equal(linearDamping, body.GetComponent<Rigidbody>()!.LinearDamping);
            Assert.Equal(linearDamping, module.World.GetBodySettings(module.TryGetBodyHandle(body, out var restoredHandle) ? restoredHandle : throw new InvalidOperationException()).LinearDamping);
            Assert.Equal(gravity, module.Gravity);
            Assert.Equal(gravity, module.World.Gravity);
            Assert.Equal(grounded, wheel.IsGrounded);
            Assert.Equal(compression, wheel.Compression);
            Assert.Equal(contactPoint, wheel.ContactPoint);
            Assert.Equal(23, ((BaseRollbackScriptState)scriptState).InheritedCounter);
        }
        finally
        {
            module.Shutdown();
            ScriptHost.InstanceFactory = previousFactory;
        }
    }

    [Fact]
    public void RollbackSnapshotCapturesScriptInstanceParticipantAndRejectsChangedInstanceOrScript()
    {
        var scene = new Scene.Scene("Script instance rollback");
        GameObject owner = scene.CreateObject("Script owner");
        Script script = owner.AddComponent<Script>();
        var instance = new RollbackScriptParticipant();
        typeof(ScriptBehaviour).GetProperty(nameof(ScriptBehaviour.Component))!.SetValue(instance, script);
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, instance);
        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            PhysicsRollbackSnapshot snapshot = module.CaptureRollbackState();
            instance.Value = 91;
            instance.Buffer[0] = 0xff;

            module.RestoreRollbackState(snapshot);

            Assert.Equal(37, instance.Value);
            Assert.Equal(37, BitConverter.ToInt32(instance.Buffer));

            var replacement = new RollbackScriptParticipant();
            typeof(ScriptBehaviour).GetProperty(nameof(ScriptBehaviour.Component))!.SetValue(replacement, script);
            typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, replacement);
            Assert.Throws<InvalidOperationException>(() => module.RestoreRollbackState(snapshot));

            typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, instance);
            Assert.True(owner.RemoveComponent(script));
            Assert.Throws<InvalidOperationException>(() => module.RestoreRollbackState(snapshot));
        }
        finally
        {
            module.Shutdown();
        }
    }

    [Fact]
    public void RollbackSnapshotRestoresRigidBodySettingsMassGravityAndLayerMasks()
    {
        using var scenario = CreateScenario();
        Rigidbody rigidbody = scenario.Body.GetComponent<Rigidbody>()!;
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();
        float expectedLinearDamping = rigidbody.LinearDamping;
        float expectedAngularDamping = rigidbody.AngularDamping;
        float expectedMass = rigidbody.Mass;
        Vector3 expectedGravity = scenario.Module.Gravity;
        var blockedMasks = Enumerable.Repeat(-1L, PhysicsLayers.MaxLayers).ToArray();
        blockedMasks[0] = 0;

        rigidbody.LinearDamping = 8f;
        rigidbody.AngularDamping = 6f;
        rigidbody.Mass = 5f;
        scenario.Module.Gravity = new Vector3(0f, -2f, 0f);
        scenario.Module.SetLayerMasks(blockedMasks);
        scenario.Module.FixedUpdate(Frame);

        scenario.Module.RestoreRollbackState(snapshot);

        Assert.Equal(expectedLinearDamping, rigidbody.LinearDamping);
        Assert.Equal(expectedAngularDamping, rigidbody.AngularDamping);
        Assert.Equal(expectedMass, rigidbody.Mass);
        Assert.Equal(expectedGravity, scenario.Module.Gravity);
        Assert.Equal(expectedGravity, scenario.Module.World.Gravity);
        Assert.Equal(expectedLinearDamping, scenario.Module.World.GetBodySettings(scenario.Handle).LinearDamping);
        Assert.Equal(expectedAngularDamping, scenario.Module.World.GetBodySettings(scenario.Handle).AngularDamping);
        Assert.Equal(expectedMass, scenario.Module.World.GetBodyMass(scenario.Handle));

        scenario.Module.World.SetBodyPose(scenario.Handle, new Vector3(0f, 2f, 0f), Quaternion.Identity);
        for (int i = 0; i < 120; i++)
            scenario.Module.FixedUpdate(Frame);
        Assert.InRange(scenario.Body.Transform.Position.Y, 0.35f, 0.7f);
    }

    [Fact]
    public void RollbackRestoresConstantForceAndReplaysSimulation()
    {
        using var scenario = CreateScenario();
        ConstantForce constantForce = scenario.Body.AddComponent<ConstantForce>();
        constantForce.Force = new Vector3(3f, 1f, -2f);
        constantForce.Torque = new Vector3(0.5f, 1.5f, -0.25f);
        constantForce.Space = BehaviourSpace.Self;
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();

        Simulate(scenario, 90, 12);
        byte[] expectedWorld = scenario.Module.World.Simulation.Snapshot();
        Vector3 expectedPosition = scenario.Body.Transform.Position;
        Quaternion expectedRotation = scenario.Body.Transform.Rotation;
        Vector3 expectedVelocity = scenario.Module.World.GetBodyLinearVelocity(scenario.Handle);
        Vector3 expectedAngularVelocity = scenario.Module.World.GetBodyAngularVelocity(scenario.Handle);

        constantForce.Force = new Vector3(-8f, 4f, 6f);
        constantForce.Torque = new Vector3(7f, -3f, 5f);
        constantForce.Space = BehaviourSpace.World;
        Simulate(scenario, 20, 200);
        scenario.Module.RestoreRollbackState(snapshot);

        Assert.Equal(new Vector3(3f, 1f, -2f), constantForce.Force);
        Assert.Equal(new Vector3(0.5f, 1.5f, -0.25f), constantForce.Torque);
        Assert.Equal(BehaviourSpace.Self, constantForce.Space);
        Simulate(scenario, 90, 12);

        Assert.Equal(expectedWorld, scenario.Module.World.Simulation.Snapshot());
        Assert.Equal(expectedPosition, scenario.Body.Transform.Position);
        Assert.Equal(expectedRotation, scenario.Body.Transform.Rotation);
        Assert.Equal(expectedVelocity, scenario.Module.World.GetBodyLinearVelocity(scenario.Handle));
        Assert.Equal(expectedAngularVelocity, scenario.Module.World.GetBodyAngularVelocity(scenario.Handle));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackRejectsChangedConstantForceComponentSet(bool removeCapturedComponent)
    {
        using var scenario = CreateScenario();
        if (removeCapturedComponent)
            scenario.Body.AddComponent<ConstantForce>();
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();

        if (removeCapturedComponent)
            Assert.True(scenario.Body.RemoveComponent<ConstantForce>());
        else
            scenario.Body.AddComponent<ConstantForce>();
        byte[] worldBeforeRejectedRestore = scenario.Module.World.Simulation.Snapshot();

        Assert.Throws<InvalidOperationException>(() => scenario.Module.RestoreRollbackState(snapshot));

        Assert.Equal(worldBeforeRejectedRestore, scenario.Module.World.Simulation.Snapshot());
    }

    [Fact]
    public void CharacterControllerRollbackRestoresParametersContactStateAndReplaysMove()
    {
        var scene = new Scene.Scene("Character controller rollback");
        GameObject ground = scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<BoxCollider>().Size = new Vector3(12f, 1f, 12f);
        GameObject wall = scene.CreateObject("Wall");
        wall.Transform.Position = new Vector3(0f, 1.5f, -2f);
        wall.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        wall.AddComponent<BoxCollider>().Size = new Vector3(8f, 3f, 0.5f);
        GameObject character = scene.CreateObject("Character");
        character.Transform.Position = new Vector3(0f, 0.05f, 0f);
        CharacterController controller = character.AddComponent<CharacterController>();
        controller.Radius = 0.4f;
        controller.Height = 1.9f;
        controller.Center = new Vector3(0f, 0.95f, 0f);
        controller.SlopeLimit = 51f;
        controller.StepOffset = 0.28f;
        controller.SkinWidth = 0.025f;
        controller.MinMoveDistance = 0.0001f;
        controller.CollisionMask = -1;

        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            module.FixedUpdate(Frame);
            controller.Move(Vector3.Zero);
            for (int i = 0; i < 30; i++)
                controller.Move(new Vector3(0f, -0.02f, -0.1f));
            Assert.True(controller.IsGrounded);
            Assert.True((controller.CollisionFlags & CharacterCollisionFlags.Sides) != 0);
            PhysicsRollbackSnapshot snapshot = module.CaptureRollbackState();
            Vector3 checkpointPosition = character.Transform.Position;
            Quaternion checkpointRotation = character.Transform.Rotation;
            bool checkpointGrounded = controller.IsGrounded;
            Vector3 checkpointGroundNormal = controller.GroundNormal;
            CharacterCollisionFlags checkpointFlags = controller.CollisionFlags;

            CharacterCollisionFlags[] RunMoves()
            {
                CharacterCollisionFlags[] results = new CharacterCollisionFlags[12];
                for (int i = 0; i < results.Length; i++)
                    results[i] = controller.Move(new Vector3(0f, i % 2 == 0 ? -0.015f : 0f, -0.07f));
                return results;
            }

            CharacterCollisionFlags[] expectedFlags = RunMoves();
            Vector3 expectedPosition = character.Transform.Position;
            Quaternion expectedRotation = character.Transform.Rotation;
            bool expectedGrounded = controller.IsGrounded;
            Vector3 expectedGroundNormal = controller.GroundNormal;
            byte[] expectedWorld = module.World.Simulation.Snapshot();

            controller.Radius = 0.2f;
            controller.Height = 0.8f;
            controller.Center = Vector3.Zero;
            controller.SlopeLimit = 10f;
            controller.StepOffset = 0f;
            controller.SkinWidth = 0.1f;
            controller.MinMoveDistance = 0.1f;
            controller.CollisionMask = 0;
            controller.DetectCollisions = false;
            controller.Move(new Vector3(3f, 2f, 1f));
            module.RestoreRollbackState(snapshot);

            Assert.Equal(0.4f, controller.Radius);
            Assert.Equal(1.9f, controller.Height);
            Assert.Equal(new Vector3(0f, 0.95f, 0f), controller.Center);
            Assert.Equal(51f, controller.SlopeLimit);
            Assert.Equal(0.28f, controller.StepOffset);
            Assert.Equal(0.025f, controller.SkinWidth);
            Assert.Equal(0.0001f, controller.MinMoveDistance);
            Assert.Equal(-1, controller.CollisionMask);
            Assert.True(controller.DetectCollisions);
            Assert.Equal(checkpointPosition, character.Transform.Position);
            Assert.Equal(checkpointRotation, character.Transform.Rotation);
            Assert.Equal(checkpointGrounded, controller.IsGrounded);
            Assert.Equal(checkpointGroundNormal, controller.GroundNormal);
            Assert.Equal(checkpointFlags, controller.CollisionFlags);

            Assert.Equal(expectedFlags, RunMoves());
            Assert.Equal(expectedWorld, module.World.Simulation.Snapshot());
            Assert.Equal(expectedPosition, character.Transform.Position);
            Assert.Equal(expectedRotation, character.Transform.Rotation);
            Assert.Equal(expectedGrounded, controller.IsGrounded);
            Assert.Equal(expectedGroundNormal, controller.GroundNormal);
        }
        finally
        {
            module.Shutdown();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RollbackRejectsChangedCharacterControllerSet(bool removeCapturedController)
    {
        using var scenario = CreateScenario();
        if (removeCapturedController)
            scenario.Body.AddComponent<CharacterController>();
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();

        if (removeCapturedController)
            Assert.True(scenario.Body.RemoveComponent<CharacterController>());
        else
            scenario.Body.AddComponent<CharacterController>();
        byte[] worldBeforeRejectedRestore = scenario.Module.World.Simulation.Snapshot();

        Assert.Throws<InvalidOperationException>(() => scenario.Module.RestoreRollbackState(snapshot));

        Assert.Equal(worldBeforeRejectedRestore, scenario.Module.World.Simulation.Snapshot());
    }

    [Fact]
    public void RollbackSnapshotRejectsAnotherModuleAndAnotherScene()
    {
        using var source = CreateScenario();
        using var other = CreateScenario();
        PhysicsRollbackSnapshot snapshot = source.Module.CaptureRollbackState();

        Assert.Throws<InvalidOperationException>(() => other.Module.RestoreRollbackState(snapshot));

        source.Module.AttachScene(new Scene.Scene("Replacement"));
        Assert.Throws<InvalidOperationException>(() => source.Module.RestoreRollbackState(snapshot));
    }

    [Fact]
    public void RollbackSnapshotRejectsChangedBodyGenerationAndParticipantSet()
    {
        using var scenario = CreateScenario();
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();
        scenario.Body.GetComponent<BoxCollider>()!.Size = new Vector3(2f);
        scenario.Module.Synchronize();
        Assert.Throws<InvalidOperationException>(() => scenario.Module.RestoreRollbackState(snapshot));

        using var second = CreateScenario();
        PhysicsRollbackSnapshot secondSnapshot = second.Module.CaptureRollbackState();
        var participant = second.Body.AddComponent(new RollbackParticipantComponent { Value = 8 });
        participant.Value = 12;
        Assert.Throws<InvalidOperationException>(() => second.Module.RestoreRollbackState(secondSnapshot));
        Assert.Equal(12, participant.Value);

        using var third = CreateScenario();
        PhysicsRollbackSnapshot thirdSnapshot = third.Module.CaptureRollbackState();
        third.Body.AddComponent<WheelCollider>();
        Vector3 positionBeforeRejectedRestore = third.Module.World.GetBodyPosition(third.Handle);
        Assert.Throws<InvalidOperationException>(() => third.Module.RestoreRollbackState(thirdSnapshot));
        Assert.Equal(positionBeforeRejectedRestore, third.Module.World.GetBodyPosition(third.Handle));
    }

    [Fact]
    public void RollbackSnapshotRejectsAnAdditionalBodyWithoutChangingHandlesOrWorld()
    {
        using var scenario = CreateScenario();
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();
        GameObject addedBody = scenario.Scene.CreateObject("Added body");
        addedBody.Transform.Position = new Vector3(8f, 4f, 2f);
        addedBody.AddComponent<Rigidbody>();
        addedBody.AddComponent<BoxCollider>();
        scenario.Module.Synchronize();
        Assert.True(scenario.Module.TryGetBodyHandle(addedBody, out var addedHandle));
        Vector3 originalPosition = scenario.Module.World.GetBodyPosition(scenario.Handle);
        Vector3 addedPosition = scenario.Module.World.GetBodyPosition(addedHandle);
        byte[] worldBeforeRejectedRestore = scenario.Module.World.Simulation.Snapshot();

        Assert.Throws<InvalidOperationException>(() => scenario.Module.RestoreRollbackState(snapshot));

        Assert.Equal(worldBeforeRejectedRestore, scenario.Module.World.Simulation.Snapshot());
        Assert.True(scenario.Module.TryGetBodyHandle(scenario.Body, out var originalHandle));
        Assert.Equal(scenario.Handle, originalHandle);
        Assert.True(scenario.Module.TryGetBodyHandle(addedBody, out var currentAddedHandle));
        Assert.Equal(addedHandle, currentAddedHandle);
        Assert.Equal(originalPosition, scenario.Module.World.GetBodyPosition(originalHandle));
        Assert.Equal(addedPosition, scenario.Module.World.GetBodyPosition(currentAddedHandle));
    }

    [Fact]
    public void RollbackSnapshotRejectsUnSynchronizedColliderChangesWithoutMutatingWorld()
    {
        using var scenario = CreateScenario();
        PhysicsRollbackSnapshot snapshot = scenario.Module.CaptureRollbackState();
        scenario.Body.GetComponent<BoxCollider>()!.Size = new Vector3(2f);
        scenario.Module.World.SetBodyPose(scenario.Handle, new Vector3(0f, 4f, 0f), Quaternion.Identity);
        Vector3 positionBeforeRejectedRestore = scenario.Module.World.GetBodyPosition(scenario.Handle);

        Assert.Throws<InvalidOperationException>(() => scenario.Module.RestoreRollbackState(snapshot));

        Assert.Equal(positionBeforeRejectedRestore, scenario.Module.World.GetBodyPosition(scenario.Handle));
    }

    [Fact]
    public void ColliderConfigKeyIncludesWeightScaleLengthAndConvex()
    {
        PhysicsColliderSpec initial = new(PhysicsColliderKind.Mesh, Vector3.Zero, Quaternion.Identity,
            Vector3.One, 0f, "mesh", new PhysicsMeshData([], []));
        string key = GetColliderConfigKey(initial);

        Assert.NotEqual(key, GetColliderConfigKey(initial with { WeightScale = 1.5f }));
        Assert.NotEqual(key, GetColliderConfigKey(initial with { Length = 0.75f }));
        Assert.NotEqual(key, GetColliderConfigKey(initial with { Convex = true }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WheelWidthChangeInvalidatesRollbackAndRecreatesBodyWhenSynchronized(bool synchronizeFirst)
    {
        var scene = new Scene.Scene("Wheel config rollback");
        GameObject body = scene.CreateObject("Body");
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>();
        GameObject wheelObject = scene.CreateObject("Wheel");
        wheelObject.SetParent(body);
        WheelCollider wheel = wheelObject.AddComponent<WheelCollider>();
        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            PhysicsRollbackSnapshot snapshot = module.CaptureRollbackState();
            Assert.True(module.TryGetBodyHandle(body, out var originalHandle, synchronize: false));
            wheel.Width = 0.62f;
            if (synchronizeFirst)
                module.Synchronize();
            byte[] worldBeforeRejectedRestore = module.World.Simulation.Snapshot();

            Assert.Throws<InvalidOperationException>(() => module.RestoreRollbackState(snapshot));

            Assert.Equal(worldBeforeRejectedRestore, module.World.Simulation.Snapshot());
            if (synchronizeFirst)
            {
                Assert.True(module.TryGetBodyHandle(body, out var rebuiltHandle, synchronize: false));
                Assert.NotEqual(originalHandle, rebuiltHandle);
            }
        }
        finally
        {
            module.Shutdown();
        }
    }

    [Fact]
    public void MeshConvexChangeInvalidatesRollbackAndRecreatesBody()
    {
        var scene = new Scene.Scene("Convex config rollback");
        GameObject body = scene.CreateObject("Body");
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>();
        MeshCollider meshCollider = body.AddComponent<MeshCollider>();
        PhysicsMeshData mesh = new(
            [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ],
            [0, 1, 2, 0, 3, 1, 0, 2, 3, 1, 3, 2]);
        var module = new PhysicsModule { MeshDataResolver = _ => mesh };
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            PhysicsRollbackSnapshot snapshot = module.CaptureRollbackState();
            Assert.True(module.TryGetBodyHandle(body, out var originalHandle, synchronize: false));
            meshCollider.Convex = true;
            module.Synchronize();
            Assert.True(module.TryGetBodyHandle(body, out var rebuiltHandle, synchronize: false));
            Assert.NotEqual(originalHandle, rebuiltHandle);
            byte[] worldBeforeRejectedRestore = module.World.Simulation.Snapshot();

            Assert.Throws<InvalidOperationException>(() => module.RestoreRollbackState(snapshot));

            Assert.Equal(worldBeforeRejectedRestore, module.World.Simulation.Snapshot());
        }
        finally
        {
            module.Shutdown();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpringJointTopologyChangeRejectsRollbackWithoutMutatingWorld(bool synchronizeFirst)
    {
        var scene = new Scene.Scene("Joint topology rollback");
        GameObject first = CreateJointBody(scene, "First", new Vector3(-1f, 4f, 0f));
        GameObject second = CreateJointBody(scene, "Second", new Vector3(1f, 4f, 0f));
        SpringJoint joint = first.AddComponent<SpringJoint>();
        joint.ConnectedBody = new EntityReference(second.Id);
        joint.TargetDistance = 1.5f;
        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            PhysicsRollbackSnapshot snapshot = module.CaptureRollbackState();
            joint.TargetDistance = 2.5f;
            if (synchronizeFirst)
                module.Synchronize();
            byte[] worldBeforeRejectedRestore = module.World.Simulation.Snapshot();

            Assert.Throws<InvalidOperationException>(() => module.RestoreRollbackState(snapshot));

            Assert.Equal(worldBeforeRejectedRestore, module.World.Simulation.Snapshot());
        }
        finally
        {
            module.Shutdown();
        }
    }

    private static GameObject CreateJointBody(Scene.Scene scene, string name, Vector3 position)
    {
        GameObject body = scene.CreateObject(name);
        body.Transform.Position = position;
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>();
        return body;
    }

    private static string GetColliderConfigKey(PhysicsColliderSpec spec) =>
        (string)typeof(PhysicsModule).GetMethod("BuildConfigKey", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [RigidBodyKind.Dynamic, (IReadOnlyList<PhysicsColliderSpec>)[spec]])!;

    [Fact]
    public void ScriptRollbackRejectsReferenceFieldsAndReadonlyFields()
    {
        Assert.Throws<InvalidOperationException>(() => CaptureScriptState(new InvalidReferenceRollbackScriptState()));
        Assert.Throws<InvalidOperationException>(() => CaptureScriptState(new InvalidReadonlyRollbackScriptState()));
        Assert.Throws<InvalidOperationException>(() => CaptureScriptState(new InvalidStaticRollbackScriptState()));
        Assert.Throws<InvalidOperationException>(() => CaptureScriptState(new InvalidStructReferenceRollbackScriptState()));
    }

    private static void CaptureScriptState(object instance)
    {
        Func<Script, object?>? previousFactory = ScriptHost.InstanceFactory;
        var scene = new Scene.Scene("Invalid rollback field");
        var script = new Script { Script = "RollbackStateTest" };
        ScriptHost.InstanceFactory = _ => instance;
        scene.CreateObject("Script").AddComponent(script);
        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        try
        {
            module.CaptureRollbackState();
        }
        finally
        {
            module.Shutdown();
            ScriptHost.InstanceFactory = previousFactory;
        }
    }

    private static void Simulate(Scenario scenario, int count, int startTick = 0)
    {
        for (int tick = 0; tick < count; tick++)
        {
            int absoluteTick = startTick + tick;
            if (absoluteTick is 3 or 28 or 67 or 132)
                scenario.Module.World.ApplyImpulse(scenario.Handle, new Vector3(absoluteTick % 2 == 0 ? -0.75f : 1f, 0.4f, 0.2f));
            scenario.Module.FixedUpdate(Frame);
        }
    }

    private static NetworkFrame PhysicsInputFrame(long tick, byte input) =>
        new(tick, new Dictionary<int, ReadOnlyMemory<byte>> { [1] = new[] { input } });

    private static PhysicsTimelineScenario CreatePhysicsTimelineScenario()
    {
        var scene = new Scene.Scene("Timeline physics rollback");
        GameObject body = scene.CreateObject("Body");
        body.Transform.Position = new Vector3(0f, 4f, 0f);
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>();
        var module = new PhysicsModule { Gravity = Vector3.Zero };
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        if (!module.TryGetBodyHandle(body, out var handle))
        {
            module.Shutdown();
            throw new InvalidOperationException("Timeline test body was not registered.");
        }
        var adapter = new PhysicsTimelineSimulation(module, handle);
        var timeline = new NetworkTimeline(adapter, new NetworkSettings { TickRate = 60 }, module);
        return new PhysicsTimelineScenario(module, body, handle, timeline);
    }

    private sealed class PhysicsTimelineSimulation(PhysicsModule module, RecursiveAI.OnePhysics.Physics3D.Body handle) : INetworkSimulation
    {
        private readonly FrameTime _frame = new(DeterministicPhysicsTests.Step, DeterministicPhysicsTests.Step, 0f, DeterministicPhysicsTests.Step, 0);
        public byte[] SaveState() => [];
        public void LoadState(ReadOnlySpan<byte> state) { }
        public void Step(long tick, IReadOnlyDictionary<int, ReadOnlyMemory<byte>> inputs)
        {
            if (inputs.TryGetValue(1, out ReadOnlyMemory<byte> input))
                module.World.ApplyImpulse(handle, new Vector3(input.Span[0], 0f, 0f));
            var frame = _frame with { FixedTick = checked((ulong)tick) };
            module.PrepareFixedStep(frame);
            module.FixedUpdate(frame);
        }
    }

    private sealed class PhysicsTimelineScenario(PhysicsModule module, GameObject body, RecursiveAI.OnePhysics.Physics3D.Body handle, NetworkTimeline timeline) : IDisposable
    {
        public PhysicsModule Module { get; } = module;
        public GameObject Body { get; } = body;
        public RecursiveAI.OnePhysics.Physics3D.Body Handle { get; } = handle;
        public NetworkTimeline Timeline { get; } = timeline;
        public void Dispose() => Module.Shutdown();
    }

    private static Scenario CreateScenario()
    {
        var scene = new Scene.Scene("Determinism");
        GameObject ground = scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<BoxCollider>().Size = new Vector3(20f, 1f, 20f);
        GameObject body = scene.CreateObject("Body");
        body.Transform.Position = new Vector3(0f, 3f, 0f);
        body.AddComponent<Rigidbody>();
        body.AddComponent<BoxCollider>().Size = new Vector3(1f, 1f, 1f);
        var module = new PhysicsModule();
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(scene);
        module.FixedUpdate(Frame);
        if (!module.TryGetBodyHandle(body, out var handle))
            throw new InvalidOperationException("Dynamic body was not registered.");
        return new Scenario(module, scene, body, handle);
    }

    private sealed class Scenario(PhysicsModule module, Scene.Scene scene, GameObject body, RecursiveAI.OnePhysics.Physics3D.Body handle) : IDisposable
    {
        public PhysicsModule Module { get; } = module;
        public Scene.Scene Scene { get; } = scene;
        public GameObject Body { get; } = body;
        public RecursiveAI.OnePhysics.Physics3D.Body Handle { get; } = handle;

        public void Dispose() => Module.Shutdown();
    }

    private sealed class RollbackParticipantComponent : Component, IRollbackParticipant
    {
        private readonly byte[] _buffer = new byte[sizeof(int)];
        public int Value { get; set; }
        public byte[] CaptureRollbackState()
        {
            BitConverter.TryWriteBytes(_buffer, Value);
            return _buffer;
        }
        public void RestoreRollbackState(ReadOnlySpan<byte> state) => Value = BitConverter.ToInt32(state);
        public void CorruptCapturedBuffer() => _buffer[0] = 0xff;
    }

    private sealed class RollbackScriptParticipant : ScriptBehaviour, IRollbackParticipant
    {
        public readonly byte[] Buffer = BitConverter.GetBytes(37);
        public int Value
        {
            get => BitConverter.ToInt32(Buffer);
            set => BitConverter.TryWriteBytes(Buffer, value);
        }

        public byte[] CaptureRollbackState() => Buffer;

        public void RestoreRollbackState(ReadOnlySpan<byte> state) => state.CopyTo(Buffer);
    }

    private class BaseRollbackScriptState
    {
        [RollbackState]
        private int _inheritedCounter = 23;
        public int InheritedCounter => _inheritedCounter;
        public void ChangeInheritedCounter(int value) => _inheritedCounter = value;
    }

    private sealed class DerivedRollbackScriptState : BaseRollbackScriptState
    {
        [RollbackState]
        public int Counter;
        [RollbackState]
        public string Name = string.Empty;
        [RollbackState]
        public Vector3 Direction;
    }

    private sealed class InvalidReferenceRollbackScriptState
    {
        [RollbackState]
        public List<int> Values = [];
    }

    private sealed class InvalidReadonlyRollbackScriptState
    {
        [RollbackState]
        public readonly int Value = 1;
    }

    private sealed class InvalidStaticRollbackScriptState
    {
        [RollbackState]
        public static int Value = 1;
    }

    private struct RollbackStructWithReference
    {
        public RollbackStructWithReference() { }
        public string? Value = "mutable";
    }

    private sealed class InvalidStructReferenceRollbackScriptState
    {
        [RollbackState]
        public RollbackStructWithReference Value = new();
    }
}
