using Engine.Scene;

namespace Engine.Animation;

public enum AnimationLayerBlendMode
{
    Override,
    Additive,
}

[InspectorTooltip("A layer of animation blended on top of the layers below it. Layers are applied in order.")]
public class AnimationLayer
{
    [InspectorGroup("Layer")]
    [InspectorTooltip("Name of the layer, used by the inspector and the animation graph editor.")]
    public string Name { get; set; } = string.Empty;

    [InspectorGroup("Layer")]
    [InspectorTooltip("Whether the layer contributes to the pose.")]
    public bool Enabled { get; set; } = true;

    [InspectorGroup("Layer")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Blend weight of the whole layer.")]
    public float Weight { get; set; } = 1f;

    [InspectorGroup("Layer")]
    [InspectorTooltip("Override replaces the layers below, additive adds the layer pose as a delta on top of them.")]
    public AnimationLayerBlendMode BlendMode { get; set; } = AnimationLayerBlendMode.Override;

    [SceneIgnore]
    [InspectorTooltip("Bones the layer is allowed to affect. Empty affects the whole skeleton.")]
    public AvatarMask? Mask { get; set; }

    public virtual AnimationLayer Clone() => new()
    {
        Name = Name,
        Enabled = Enabled,
        Weight = Weight,
        BlendMode = BlendMode,
        Mask = Mask?.Clone(),
    };
}

[InspectorTooltip("A layer that plays a single animation with its own clock, blend and speed.")]
public sealed class AnimationClipLayer : AnimationLayer
{
    internal string FromAnimation = string.Empty;

    internal float Time;
    internal float FromTime;
    internal float BlendDuration;
    internal float BlendRemaining;

    [InspectorGroup("Playback")]
    [InspectorTooltip("Multiplies the playback speed of this layer.")]
    [InspectorRange(0.01f, 10f)]
    public float SpeedScale { get; set; } = 1f;

    [InspectorGroup("Playback")]
    [InspectorTooltip("Restart the current animation when it reaches the end.")]
    public bool Loop { get; set; } = true;

    [SceneIgnore]
    public string CurrentAnimation { get; internal set; } = string.Empty;

    [SceneIgnore]
    public string QueuedAnimation { get; internal set; } = string.Empty;

    [SceneIgnore]
    public bool IsPlaying { get; internal set; }

    [SceneIgnore]
    public float Position => Time;

    [SceneIgnore]
    public float BlendRemainingTime => BlendRemaining;

    internal bool Queued { get; set; }

    public override AnimationClipLayer Clone() => new()
    {
        Name = Name,
        Enabled = Enabled,
        Weight = Weight,
        BlendMode = BlendMode,
        Mask = Mask?.Clone(),
        SpeedScale = SpeedScale,
        Loop = Loop,
        CurrentAnimation = CurrentAnimation,
        QueuedAnimation = QueuedAnimation,
        IsPlaying = IsPlaying,
        Time = Time,
        FromAnimation = FromAnimation,
        FromTime = FromTime,
        BlendDuration = BlendDuration,
        BlendRemaining = BlendRemaining,
    };
}

[InspectorTooltip("A layer that evaluates an animation graph of blend, blend space, one shot, time and state machine nodes.")]
public sealed class AnimationGraphLayer : AnimationLayer
{
    [InspectorGroup("Graph")]
    [InspectorTooltip("Root node of the graph. The library asset fills this in when it carries a graph.")]
    [SceneIgnore]
    public AnimationNode? Root { get; set; }

    internal float RootTime;

    [SceneIgnore]
    public float Time => RootTime;

    [SceneIgnore]
    public AnimationNodeStateMachinePlayback? Playback => Machine?.Playback;

    [SceneIgnore]
    public AnimationNodeStateMachine? Machine => AnimationGraphBuilder.FindStateMachine(Root);

    public override AnimationGraphLayer Clone() => new()
    {
        Name = Name,
        Enabled = Enabled,
        Weight = Weight,
        BlendMode = BlendMode,
        Mask = Mask?.Clone(),
        Root = Root,
    };
}
