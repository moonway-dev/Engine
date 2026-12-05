using Xunit;

namespace Engine.Tests.Animation;

[CollectionDefinition(AnimationResolvers.Name, DisableParallelization = true)]
public sealed class AnimationResolvers
{
    public const string Name = "AnimationResolvers";
}
