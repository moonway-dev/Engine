using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class CharacterControllerTests : IDisposable
{
    private readonly PhysicsModule _physics = new();
    private readonly Scene.Scene _scene = new("Character controller tests");
    private readonly FrameTime _time = new(1f / 60f, 1f / 60f, 0, 1f / 60f, 0);

    public CharacterControllerTests()
    {
        _physics.Initialize(ApplicationBuilder.Create().Build().Context);
        _physics.AttachScene(_scene);
    }

    public void Dispose() => _physics.Shutdown();

    private void Ground()
    {
        GameObject ground = _scene.CreateObject("Ground");
        ground.Transform.Position = new Vector3(0f, -0.5f, 0f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        ground.AddComponent<BoxCollider>().Size = new Vector3(24f, 1f, 24f);
    }

    private GameObject Block(string name, Vector3 position, Vector3 size)
    {
        GameObject block = _scene.CreateObject(name);
        block.Transform.Position = position;
        block.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        block.AddComponent<BoxCollider>().Size = size;
        return block;
    }

    private static GameObject Character(Scene.Scene scene, Vector3 position)
    {
        GameObject gameObject = scene.CreateObject("Character");
        gameObject.Transform.Position = position;
        CharacterController controller = gameObject.AddComponent<CharacterController>();
        controller.Radius = 0.35f;
        controller.Height = 1.8f;
        controller.Center = new Vector3(0f, 0.9f, 0f);
        controller.SkinWidth = 0.02f;
        controller.StepOffset = 0.35f;
        controller.SlopeLimit = 45f;
        return gameObject;
    }

    private Vector3 Fall(GameObject character, int steps)
    {
        CharacterController controller = character.GetComponent<CharacterController>()!;
        Vector3 velocity = Vector3.Zero;
        for (int index = 0; index < steps; index++)
        {
            velocity.Y = MathF.Max(velocity.Y - 9.81f * _time.DeltaTime, -40f);
            controller.Move(velocity * _time.DeltaTime);
            _physics.Update(_time);
        }
        return character.Transform.Position;
    }

    [Fact]
    public void LandsOnTheGroundAndReportsGrounded()
    {
        Ground();
        GameObject character = Character(_scene, new Vector3(0f, 2f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;

        Vector3 position = Fall(character, 180);

        Assert.InRange(position.Y, -0.06f, 0.06f);
        Assert.True(controller.IsGrounded);
        Assert.True(controller.GroundNormal.Y > 0.99f);
    }

    [Fact]
    public void WalksForwardAtTheRequestedSpeed()
    {
        Ground();
        GameObject character = Character(_scene, new Vector3(0f, 0.05f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);

        const int steps = 120;
        for (int index = 0; index < steps; index++)
            controller.Move(new Vector3(0f, 0f, -2f * _time.DeltaTime));

        float travelled = -character.Transform.Position.Z;
        Assert.InRange(travelled, 3.4f, 4.0f);
        Assert.True(controller.IsGrounded);
    }

    [Fact]
    public void ClimbsAStepWithinTheStepOffset()
    {
        Ground();
        Block("Step", new Vector3(0f, 0.1f, -2f), new Vector3(6f, 0.2f, 2f));
        GameObject character = Character(_scene, new Vector3(0f, 0.05f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);

        float stepHeight = 0f;
        for (int index = 0; index < 180; index++)
        {
            controller.Move(new Vector3(0f, -1.5f, -2f) * _time.DeltaTime);
            Vector3 position = character.Transform.Position;
            if (position.Z is < -1.5f and > -2.5f)
                stepHeight = MathF.Max(stepHeight, position.Y);
        }

        Assert.InRange(stepHeight, 0.2f, 0.28f);
        Assert.InRange(character.Transform.Position.Y, 0f, 0.06f);
        Assert.InRange(-character.Transform.Position.Z, 4.5f, 6.2f);
    }

    [Fact]
    public void KeepsSupportWhileCrossingATallStepEdgeOnShortFrames()
    {
        Ground();
        Block("Step", new Vector3(0f, 0.16f, -2f), new Vector3(5f, 0.32f, 2f));
        GameObject character = Character(_scene, new Vector3(0f, 0.02f, -0.5f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);
        bool climbed = false;
        for (int frame = 0; frame < 460; frame++)
        {
            const float dt = 1f / 600f;
            controller.Move(new Vector3(0f, -1.5f, -1.9f) * dt);
            Vector3 position = character.Transform.Position;
            climbed |= position.Y > 0.26f;
            if (climbed)
            {
                Assert.True(controller.IsGrounded, $"Lost support on the leading edge at frame {frame}, position {position}.");
                Assert.InRange(position.Y, 0.30f, 0.36f);
            }
        }
        Assert.True(climbed);
        Assert.True(character.Transform.Position.Z < -1.5f);
    }

    [Fact]
    public void IsBlockedByAWall()
    {
        Ground();
        Block("Wall", new Vector3(0f, 1.5f, -3f), new Vector3(8f, 3f, 0.5f));
        GameObject character = Character(_scene, new Vector3(0f, 0.05f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);

        CharacterCollisionFlags flags = CharacterCollisionFlags.None;
        for (int index = 0; index < 180; index++)
            flags = controller.Move(new Vector3(0f, 0f, -4f * _time.DeltaTime));

        Assert.InRange(character.Transform.Position.Z, -2.4f, -2.1f);
        Assert.True((flags & CharacterCollisionFlags.Sides) != 0);
    }

    [Fact]
    public void RemainsGroundedAcrossSmallMovesOnAScaledFloor()
    {
        GameObject ground = _scene.CreateObject("Scaled floor");
        ground.Transform.LocalScale = new Vector3(24f, 1f, 24f);
        ground.AddComponent<Rigidbody>().Kind = RigidBodyKind.Static;
        BoxCollider box = ground.AddComponent<BoxCollider>();
        box.Size = new Vector3(1f, 0.5f, 1f);
        box.Center = new Vector3(0f, -0.25f, 0f);
        box.PhysicsLayer = 2;
        GameObject character = Character(_scene, new Vector3(0f, 0.05f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);
        for (int frame = 0; frame < 850; frame++)
        {
            float dt = frame % 10 == 0 ? 0.016f : 0.0017f + frame % 23 * 0.00004f;
            controller.Move(new Vector3(0f, -1.5f * dt, 0f));
            Assert.True(controller.IsGrounded, $"Frame {frame}, position {character.Transform.Position}");
            Assert.InRange(character.Transform.Position.Y, 0f, 0.055f);
        }
    }

    [Fact]
    public void RecoversGroundPenetrationAndWalksUnderGravity()
    {
        Ground();
        GameObject character = Character(_scene, new Vector3(0f, -0.035f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);

        for (int index = 0; index < 120; index++)
            controller.Move(new Vector3(0f, -2f, -2f) * _time.DeltaTime);

        Assert.InRange(character.Transform.Position.Y, 0.005f, 0.04f);
        Assert.InRange(-character.Transform.Position.Z, 3.8f, 4.01f);
        Assert.True(controller.IsGrounded);
    }

    [Fact]
    public void JumpsFromRestAndLandsOnlyAfterDescending()
    {
        Ground();
        GameObject character = Character(_scene, new Vector3(0f, 0.02f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);
        controller.Move(Vector3.Zero);
        Assert.True(controller.IsGrounded);

        float peak = 0f;
        int landed = -1;
        float velocity = MathF.Sqrt(2f * 22f * 1.15f);
        for (int frame = 0; frame < 90; frame++)
        {
            controller.Move(new Vector3(0f, (velocity - 11f * _time.DeltaTime) * _time.DeltaTime, -2f * _time.DeltaTime));
            peak = MathF.Max(peak, character.Transform.Position.Y);
            if (controller.IsGrounded)
            {
                landed = frame;
                break;
            }
            velocity -= 22f * _time.DeltaTime;
        }

        Assert.InRange(peak, 1.12f, 1.2f);
        Assert.InRange(landed, 36, 42);
        Assert.InRange(-character.Transform.Position.Z, 1.18f, 1.45f);
    }

    [Fact]
    public void CrouchesWithoutMovingTheFeetAndCannotStandUnderACeiling()
    {
        Ground();
        GameObject ceiling = Block("Ceiling", new Vector3(0f, 1.55f, 0f), new Vector3(2f, 0.2f, 2f));
        GameObject character = Character(_scene, new Vector3(0f, 0.02f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        _physics.Update(_time);

        Assert.True(controller.TrySetHeight(1.25f));
        Assert.Equal(0.625f, controller.Center.Y, 4);
        Assert.False(controller.TrySetHeight(1.8f));
        Assert.Equal(1.25f, controller.Height);

        ceiling.Transform.Position += Vector3.UnitY;
        _physics.Update(_time);
        Assert.True(controller.TrySetHeight(1.8f));
        Assert.Equal(0.9f, controller.Center.Y, 4);
        Assert.Equal(0.02f, character.Transform.Position.Y, 4);
    }

    [Fact]
    public void DoesNotMoveWhenDisabled()
    {
        Ground();
        GameObject character = Character(_scene, new Vector3(0f, 0.05f, 0f));
        CharacterController controller = character.GetComponent<CharacterController>()!;
        controller.Enabled = false;

        controller.Move(new Vector3(0f, 0f, -5f));

        Assert.Equal(0f, character.Transform.Position.Z, 4);
    }
}
