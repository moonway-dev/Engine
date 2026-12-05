using System.Reflection;
using Engine.Animation;
using Engine.Audio;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class InspectorCategoryTests
{
    private static string Category(Type type) =>
        type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true)?.Name ?? string.Empty;

    private static int Order(Type type) =>
        type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true)?.Order ?? 0;

    [Theory]
    [InlineData(typeof(AnimationPlayer), "Animations")]
    [InlineData(typeof(AnimationTree), "Animations")]
    [InlineData(typeof(TwoBoneIK), "IK")]
    [InlineData(typeof(AimIK), "IK")]
    [InlineData(typeof(ChainIK), "IK")]
    [InlineData(typeof(FootIK), "IK")]
    [InlineData(typeof(MeshRenderer), "Rendering")]
    [InlineData(typeof(SkinnedMeshRenderer), "Rendering")]
    [InlineData(typeof(ParticleSystem), "Rendering")]
    [InlineData(typeof(Engine.Scene.Camera), "Rendering")]
    [InlineData(typeof(Engine.Scene.Light), "Rendering")]
    [InlineData(typeof(Rigidbody), "Physics")]
    [InlineData(typeof(BoxCollider), "Physics")]
    [InlineData(typeof(SphereCollider), "Physics")]
    [InlineData(typeof(HingeJoint), "Physics")]
    [InlineData(typeof(AudioSource), "Audio")]
    [InlineData(typeof(AudioListener), "Audio")]
    [InlineData(typeof(UIDocument), "UI")]
    [InlineData(typeof(Script), "Scripts")]
    public void EngineComponentsDeclareTheirAddComponentCategory(Type type, string expected)
    {
        Assert.Equal(expected, Category(type));
        Assert.True(Order(type) > 0, $"{type.Name} has no category order.");
    }

    [Fact]
    public void CategoryOrderKeepsAnimationBeforeIkBeforeRendering()
    {
        Assert.True(Order(typeof(AnimationPlayer)) < Order(typeof(TwoBoneIK)));
        Assert.True(Order(typeof(TwoBoneIK)) < Order(typeof(MeshRenderer)));
        Assert.True(Order(typeof(MeshRenderer)) < Order(typeof(Rigidbody)));
        Assert.True(Order(typeof(Rigidbody)) < Order(typeof(AudioSource)));
        Assert.True(Order(typeof(AudioSource)) < Order(typeof(UIDocument)));
        Assert.True(Order(typeof(UIDocument)) < Order(typeof(Script)));
    }
}
