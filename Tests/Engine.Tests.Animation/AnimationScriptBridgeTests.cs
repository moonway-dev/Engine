using Engine.Animation;
using Engine.Scene;
using Engine.Scripting;
using ScriptAnimation = Engine.Scripting.Animation;
using Xunit;

namespace Engine.Tests.Animation;

[Collection(AnimationResolvers.Name)]
public sealed class AnimationScriptBridgeTests
{
    private static (Scene.Scene Scene, GameObject Owner, AnimationPlayer Player) Create()
    {
        Scene.Scene scene = new("Script");
        GameObject owner = scene.CreateObject("Character");
        AnimationPlayer player = owner.AddComponent<AnimationPlayer>();
        return (scene, owner, player);
    }

    [Fact]
    public void DrivesParametersPlaybackAndSpeed()
    {
        (Scene.Scene _, GameObject owner, AnimationPlayer player) = Create();
        ScriptAnimation.Bridge = new AnimationScriptBridge();

        ScriptAnimation.SetFloat(owner, "Speed", 2.5f);
        ScriptAnimation.SetBool(owner, "Grounded", true);
        ScriptAnimation.SetInt(owner, "Weapon", 3);
        ScriptAnimation.SetTrigger(owner, "Jump");

        Assert.Equal(2.5f, player.GetParameter("Speed"));
        Assert.True(player.GetParameter("Grounded") >= 0.5f);
        Assert.Equal(3f, player.GetParameter("Weapon"));
        Assert.True(player.GetParameter("Jump") >= 0.5f);

        ScriptAnimation.ResetTrigger(owner, "Jump");
        Assert.True(player.GetParameter("Jump") < 0.5f);

        ScriptAnimation.SetSpeed(owner, 1.75f);
        Assert.Equal(1.75f, player.SpeedScale, 4);
        Assert.Equal(1.75f, ScriptAnimation.GetSpeed(owner), 4);

        ScriptAnimation.Play(owner, "Walk", 0.5f);
        Assert.Equal("Walk", player.CurrentAnimation);
        Assert.Equal(0.5f, player.CurrentBlendDuration, 4);
        Assert.Equal(2.5f, ScriptAnimation.GetFloat(owner, "Speed"));
    }

    [Fact]
    public void ReturnsDefaultsWithoutBridgeOrMixer()
    {
        (Scene.Scene _, GameObject owner, AnimationPlayer player) = Create();
        ScriptAnimation.Bridge = null;

        ScriptAnimation.SetFloat(owner, "Speed", 1f);
        ScriptAnimation.Play(owner, "Run");

        Assert.Equal(0f, ScriptAnimation.GetFloat(owner, "Speed"));
        Assert.False(ScriptAnimation.IsPlaying(owner));
        Assert.Equal(string.Empty, player.CurrentAnimation);

        ScriptAnimation.Bridge = new AnimationScriptBridge();
        Scene.Scene other = new("Other");
        GameObject plain = other.CreateObject("Plain");

        Assert.Equal(0f, ScriptAnimation.GetFloat(plain, "Speed"));
        Assert.Equal(0f, ScriptAnimation.GetNormalizedTime(plain));
        Assert.False(ScriptAnimation.IsPlaying(plain));
        ScriptAnimation.SetSpeed(plain, 3f);
        ScriptAnimation.SetNormalizedTime(plain, 0.5f);
        Assert.Equal(0f, ScriptAnimation.GetSpeed(plain));
        ScriptAnimation.Bridge = null;
    }
}
