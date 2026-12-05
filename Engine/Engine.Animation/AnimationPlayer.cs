using Engine.Scene;

namespace Engine.Animation;

[InspectorTooltip("Plays single animations from the attached libraries, per layer, with blending, queueing, seeking and playback speed.")]
[InspectorCategory("Animations", Order = 10)]
public sealed class AnimationPlayer : AnimationMixer
{
    [InspectorGroup("Playback")]
    [InspectorTooltip("Animation played when the game starts. Leave empty to play the first animation of the library.")]
    public string Autoplay { get; set; } = string.Empty;

    [InspectorGroup("Playback")]
    [InspectorRange(0f, 5f)]
    [InspectorTooltip("Blend duration used when Play is called without an explicit blend time.")]
    public float PlaybackDefaultBlendTime { get; set; } = 0.1f;

    [InspectorGroup("Playback")]
    [InspectorTooltip("Play the assigned animation when the component starts.")]
    public bool PlayOnStart { get; set; } = true;

    [SceneIgnore]
    public string AssignedAnimation { get; private set; } = string.Empty;

    public AnimationPlayer()
    {
        ReplaceBaseLayer(new AnimationClipLayer { Name = "Base" });
    }

    private AnimationClipLayer Base => (AnimationClipLayer)Layers[0];

    public AnimationClipLayer AddClipLayer(string name, float weight = 1f, AnimationLayerBlendMode blendMode = AnimationLayerBlendMode.Override, AvatarMask? mask = null)
    {
        AnimationClipLayer layer = new()
        {
            Name = name,
            Weight = weight,
            BlendMode = blendMode,
            Mask = mask,
        };
        AddLayer(layer);
        return layer;
    }

    private AnimationClipLayer LayerAt(int index) => (AnimationClipLayer)Layers[Math.Clamp(index, 0, Layers.Count - 1)];

    [SceneIgnore]
    public string CurrentAnimation => Base.CurrentAnimation;

    [SceneIgnore]
    public string QueuedAnimation => Base.QueuedAnimation;

    [SceneIgnore]
    public bool IsPlaying => Base.IsPlaying;

    [SceneIgnore]
    public float CurrentAnimationPosition => Base.Position;

    [SceneIgnore]
    public float CurrentAnimationLength => GetAnimation(Base.CurrentAnimation)?.ResolvedLength ?? 0f;

    [SceneIgnore]
    public float CurrentBlendDuration => Base.BlendDuration;

    [SceneIgnore]
    public AnimationData? CurrentAnimationData => GetAnimation(Base.CurrentAnimation);

    [InspectorGroup("Playback")]
    [InspectorRange(0.01f, 10f)]
    [InspectorTooltip("Multiplies every playback speed of the base layer.")]
    public float SpeedScale
    {
        get => Base.SpeedScale;
        set => Base.SpeedScale = value;
    }

    [InspectorGroup("Playback")]
    [InspectorTooltip("Restart the base layer animation when it reaches the end.")]
    public bool Loop
    {
        get => Base.Loop;
        set => Base.Loop = value;
    }

    protected override float DefaultBlendTime() => PlaybackDefaultBlendTime;

    protected override string GetCurrentAnimationName() => Base.CurrentAnimation;

    protected override void OnAttach()
    {
        base.OnAttach();
        if (PlayOnStart && string.IsNullOrEmpty(LibraryAsset))
            PlayDefault();
    }

    protected override void OnLibraryLoaded(AnimationLibraryData data)
    {
        base.OnLibraryLoaded(data);
        if (PlayOnStart && !Base.IsPlaying)
            PlayDefault();
    }

    public void Play(string name = "", float customBlend = -1f, float customSpeed = 1f, bool fromEnd = false, int layer = 0)
    {
        string target = string.IsNullOrEmpty(name) ? AssignedAnimation : name;
        if (string.IsNullOrEmpty(target))
            return;
        AnimationClipLayer clip = LayerAt(layer);
        if (string.Equals(target, clip.CurrentAnimation, StringComparison.Ordinal) && clip.IsPlaying)
        {
            clip.Time = fromEnd ? GetAnimation(target)?.ResolvedLength ?? 0f : 0f;
            return;
        }
        if (layer == 0)
            AssignedAnimation = target;
        StartClip(clip, target, customBlend >= 0f ? customBlend : PlaybackDefaultBlendTime, customSpeed);
        if (fromEnd && GetAnimation(target) is { } data)
            clip.Time = data.ResolvedLength;
    }

    public void Queue(string name, int layer = 0)
    {
        if (string.IsNullOrEmpty(name) || !HasAnimation(name))
            return;
        AnimationClipLayer clip = LayerAt(layer);
        clip.QueuedAnimation = name;
        clip.Queued = true;
    }

    public void Stop(bool keepState = false, int layer = 0)
    {
        AnimationClipLayer clip = LayerAt(layer);
        clip.IsPlaying = false;
        clip.Queued = false;
        clip.QueuedAnimation = string.Empty;
        if (!keepState)
        {
            clip.Time = 0f;
            clip.FromAnimation = string.Empty;
            clip.BlendRemaining = 0f;
        }
        RaiseAnimationFinished(clip.CurrentAnimation);
    }

    public void Pause(int layer = 0) => LayerAt(layer).IsPlaying = false;

    public void Seek(float seconds, bool update = false, int layer = 0)
    {
        AnimationClipLayer clip = LayerAt(layer);
        clip.Time = MathF.Max(0f, seconds);
        if (update)
            Advance(0f);
    }

    public void AdvanceBy(float seconds) => Seek(Base.Position + seconds, true);

    private void PlayDefault()
    {
        string name = Autoplay;
        if (string.IsNullOrEmpty(name))
        {
            IReadOnlyList<string> names = AnimationNames;
            name = names.Count > 0 ? names[0] : string.Empty;
        }
        if (!string.IsNullOrEmpty(name))
            Play(name, 0f);
    }
}

[InspectorTooltip("Evaluates an animation graph of blend, blend space, one shot, time and state machine nodes, per layer.")]
[InspectorCategory("Animations", Order = 10)]
public sealed class AnimationTree : AnimationMixer
{
    public AnimationTree()
    {
        ReplaceBaseLayer(new AnimationGraphLayer { Name = "Base" });
    }

    private AnimationGraphLayer Base => (AnimationGraphLayer)Layers[0];

    public AnimationGraphLayer AddGraphLayer(string name, float weight = 1f, AnimationLayerBlendMode blendMode = AnimationLayerBlendMode.Override, AvatarMask? mask = null)
    {
        AnimationGraphLayer layer = new()
        {
            Name = name,
            Weight = weight,
            BlendMode = blendMode,
            Mask = mask,
        };
        AddLayer(layer);
        return layer;
    }

    [SceneIgnore]
    public AnimationNode? TreeRoot
    {
        get => Base.Root;
        set => Base.Root = value;
    }

    [SceneIgnore]
    public float RootTime => Base.RootTime;

    [SceneIgnore]
    public AnimationNodeStateMachinePlayback? Playback => Base.Playback;

    [SceneIgnore]
    public AnimationNodeStateMachine? StateMachine => Base.Machine;

    protected override string GetCurrentAnimationName() => Playback?.CurrentNode ?? string.Empty;

    protected override void OnLibraryLoaded(AnimationLibraryData data)
    {
        base.OnLibraryLoaded(data);
        BuildLayers(data);
    }

    protected override void ResetLayers()
    {
        Base.Root = null;
        Base.RootTime = 0f;
        for (int index = Layers.Count - 1; index >= 1; index--)
            Layers.RemoveAt(index);
    }

    public AnimationNodeStateMachinePlayback? GetStateMachinePlayback() => Playback;

    public void Travel(string state) => Playback?.Travel(state);

    private void BuildLayers(AnimationLibraryData data)
    {
        Base.Root = AnimationGraphBuilder.Build(data.Graph);
        Base.Name = "Base";
        for (int index = Layers.Count - 1; index >= 1; index--)
            Layers.RemoveAt(index);
        if (data.Layers is not { Count: > 0 })
            return;
        foreach (AnimationLibraryLayerData layer in data.Layers)
        {
            AnimationGraphLayer graph = AddGraphLayer(layer.Name, layer.Weight, layer.BlendMode, BuildMask(layer.MaskJoints));
            graph.Enabled = layer.Enabled;
            graph.Root = AnimationGraphBuilder.Build(layer.Graph);
        }
    }

    private AvatarMask? BuildMask(IReadOnlyList<string> jointNames)
    {
        if (Skeleton is not { } skeleton || jointNames.Count == 0)
            return null;
        AvatarMask mask = AvatarMask.None(skeleton);
        foreach (string name in jointNames)
        {
            int joint = skeleton.IndexOf(name);
            if (joint >= 0)
                mask[joint] = true;
        }
        return mask;
    }
}
