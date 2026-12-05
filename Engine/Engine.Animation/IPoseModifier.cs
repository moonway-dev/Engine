namespace Engine.Animation;

public interface IPoseModifier
{
    bool Enabled { get; }

    int Order { get; }

    void Modify(AnimationPose pose);
}
