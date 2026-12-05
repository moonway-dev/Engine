namespace Engine.Animation;

public interface IIKModifier : IPoseModifier
{
    void Solve(AnimationPose pose);
}
