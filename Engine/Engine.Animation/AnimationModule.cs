using Engine.Core;
using Engine.Scene;

namespace Engine.Animation;

public sealed class AnimationModule : IEngineModule, IDisposable
{
    public string Name => "Animation";

    public void Initialize(IEngineContext context)
    {
        ComponentRegistry.RegisterGlobal(() => new AnimationPlayer());
        ComponentRegistry.RegisterGlobal(() => new AnimationTree());
        ComponentRegistry.RegisterGlobal(() => new TwoBoneIK());
        ComponentRegistry.RegisterGlobal(() => new AimIK());
        ComponentRegistry.RegisterGlobal(() => new ChainIK());
        ComponentRegistry.RegisterGlobal(() => new FootIK());
    }

    public void Shutdown() => AnimationModelResolver.Reset();

    public void Dispose() => Shutdown();
}
