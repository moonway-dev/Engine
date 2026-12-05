using Engine.Mathematics;

namespace Engine.Animation;

public sealed class AnimationNodeContext
{
    public AnimationNodeContext(AnimationMixer mixer, float delta, Dictionary<string, float>? parameters = null)
    {
        Mixer = mixer;
        Delta = delta;
        Parameters = parameters ?? new Dictionary<string, float>(StringComparer.Ordinal);
    }

    public AnimationMixer Mixer { get; }

    public float Delta { get; set; }

    public bool Seek { get; set; }

    public bool ExternalSeek { get; set; }

    public Dictionary<string, float> Parameters { get; }

    public float GetParameter(string path, float fallback = 0f) =>
        Parameters.TryGetValue(path, out float value) ? value : fallback;

    public void SetParameter(string path, float value) => Parameters[path] = value;

    public AnimationData? GetAnimation(string name) => Mixer.GetAnimation(name);
}

public abstract class AnimationNode
{
    public string Name { get; set; } = string.Empty;

    public bool Loop { get; set; } = true;

    public abstract float GetLength(AnimationNodeContext context);

    public abstract void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output);
}

public sealed class AnimationNodeAnimation : AnimationNode
{
    public string Animation { get; set; } = string.Empty;

    public bool UseCustomTimeline { get; set; }

    public float TimelineLength { get; set; }

    public float StartOffset { get; set; }

    public override float GetLength(AnimationNodeContext context)
    {
        if (UseCustomTimeline)
            return MathF.Max(0f, TimelineLength);
        return context.GetAnimation(Animation)?.ResolvedLength ?? 0f;
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        AnimationData? animation = context.GetAnimation(Animation);
        if (animation is null || weight <= 1e-5f)
            return;
        float length = animation.ResolvedLength;
        float local = time;
        if (UseCustomTimeline && TimelineLength > 0f)
            local = length > 0f ? time / TimelineLength * length : time;
        local += StartOffset;
        local = animation.WrapTime(local);
        output.Add(new AnimationStateEntry(animation, local, weight));
    }
}

public abstract class AnimationNodeSync : AnimationNode
{
    protected abstract IEnumerable<AnimationNode> Children { get; }

    public override float GetLength(AnimationNodeContext context)
    {
        float maximum = 0f;
        foreach (AnimationNode child in Children)
            maximum = MathF.Max(maximum, child.GetLength(context));
        return maximum;
    }

    protected void ProcessChild(AnimationNode child, AnimationNodeContext context, float fraction, float weight, List<AnimationStateEntry> output)
    {
        if (weight <= 1e-5f)
            return;
        float length = child.GetLength(context);
        child.Process(context, fraction * length, weight, output);
    }

    protected void ProcessAdditiveChild(AnimationNode child, AnimationNodeContext context, float fraction, float weight, List<AnimationStateEntry> output)
    {
        if (weight <= 1e-5f)
            return;
        int start = output.Count;
        float length = child.GetLength(context);
        child.Process(context, fraction * length, weight, output);
        for (int index = start; index < output.Count; index++)
            output[index] = output[index] with { Additive = true };
    }
}

public sealed class AnimationNodeOutput : AnimationNode
{
    public AnimationNode? Child { get; set; }

    public override float GetLength(AnimationNodeContext context) => Child?.GetLength(context) ?? 0f;

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        Child?.Process(context, time, weight, output);
    }
}

public sealed class AnimationNodeBlend2 : AnimationNodeSync
{
    public AnimationNode? In { get; set; }

    public AnimationNode? Blend { get; set; }

    public string BlendAmountParameter { get; set; } = "blend_amount";

    public float BlendAmount { get; set; }

    protected override IEnumerable<AnimationNode> Children
    {
        get
        {
            if (In is not null)
                yield return In;
            if (Blend is not null)
                yield return Blend;
        }
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        float length = GetLength(context);
        if (length <= 1e-5f)
            return;
        float fraction = time / length;
        float blend = Math.Clamp(context.GetParameter(BlendAmountParameter, BlendAmount), 0f, 1f);
        if (In is not null)
            ProcessChild(In, context, fraction, weight * (1f - blend), output);
        if (Blend is not null)
            ProcessChild(Blend, context, fraction, weight * blend, output);
    }
}

public sealed class AnimationNodeBlend3 : AnimationNodeSync
{
    public AnimationNode? InA { get; set; }

    public AnimationNode? InB { get; set; }

    public AnimationNode? InC { get; set; }

    public string BlendAmountParameter { get; set; } = "blend_amount";

    public float BlendAmount { get; set; }

    protected override IEnumerable<AnimationNode> Children
    {
        get
        {
            if (InA is not null)
                yield return InA;
            if (InB is not null)
                yield return InB;
            if (InC is not null)
                yield return InC;
        }
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        float length = GetLength(context);
        if (length <= 1e-5f)
            return;
        float fraction = time / length;
        float blend = Math.Clamp(context.GetParameter(BlendAmountParameter, BlendAmount), -1f, 1f);
        float low = MathF.Max(0f, -blend);
        float high = MathF.Max(0f, blend);
        float middle = 1f - low - high;
        if (InA is not null)
            ProcessChild(InA, context, fraction, weight * low, output);
        if (InB is not null)
            ProcessChild(InB, context, fraction, weight * middle, output);
        if (InC is not null)
            ProcessChild(InC, context, fraction, weight * high, output);
    }
}

public sealed class AnimationNodeAdd2 : AnimationNodeSync
{
    public AnimationNode? In { get; set; }

    public AnimationNode? Add { get; set; }

    public string AmountParameter { get; set; } = "add_amount";

    public float Amount { get; set; } = 1f;

    protected override IEnumerable<AnimationNode> Children
    {
        get
        {
            if (In is not null)
                yield return In;
            if (Add is not null)
                yield return Add;
        }
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        float length = GetLength(context);
        if (length <= 1e-5f)
            return;
        float fraction = time / length;
        float amount = Math.Clamp(context.GetParameter(AmountParameter, Amount), 0f, 1f);
        if (In is not null)
            ProcessChild(In, context, fraction, weight, output);
        if (Add is not null)
            ProcessAdditiveChild(Add, context, fraction, weight * amount, output);
    }
}

public sealed class AnimationNodeTimeScale : AnimationNodeSync
{
    private float _time;

    public AnimationNode? Child { get; set; }

    public string ScaleParameter { get; set; } = "scale";

    public float Scale { get; set; } = 1f;

    protected override IEnumerable<AnimationNode> Children
    {
        get
        {
            if (Child is not null)
                yield return Child;
        }
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        if (Child is null)
            return;
        float scale = context.GetParameter(ScaleParameter, Scale);
        _time += context.Delta * scale;
        if (_time < 0f)
            _time = 0f;
        Child.Process(context, _time, weight, output);
    }
}

public sealed class AnimationNodeTimeSeek : AnimationNodeSync
{
    public AnimationNode? Child { get; set; }

    public string SeekRequestParameter { get; set; } = "seek_request";

    public float SeekRequest { get; set; }

    protected override IEnumerable<AnimationNode> Children
    {
        get
        {
            if (Child is not null)
                yield return Child;
        }
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        if (Child is null)
            return;
        float position = context.GetParameter(SeekRequestParameter, SeekRequest);
        if (position >= 0f || context.Seek)
        {
            float seekTime = position >= 0f ? position : time;
            Child.Process(context, seekTime, weight, output);
            context.Seek = false;
            return;
        }
        Child.Process(context, time, weight, output);
    }
}

public enum AnimationNodeOneShotFadeMode
{
    None,
    In,
    Out,
    InOut,
}

public sealed class AnimationNodeOneShot : AnimationNodeSync
{
    private float _time;
    private bool _active;
    private float _length;

    public AnimationNode? Child { get; set; }

    public float FadeInTime { get; set; } = 0.1f;

    public float FadeOutTime { get; set; } = 0.1f;

    public AnimationNodeOneShotFadeMode FadeMode { get; set; } = AnimationNodeOneShotFadeMode.InOut;

    public bool AutoRestart { get; set; } = true;

    public bool Mix { get; set; } = true;

    public string FireParameter { get; set; } = "fire";

    public string ActiveParameter { get; set; } = "active";

    public bool IsActive => _active;

    protected override IEnumerable<AnimationNode> Children
    {
        get
        {
            if (Child is not null)
                yield return Child;
        }
    }

    public void Fire(float length)
    {
        _length = MathF.Max(0.001f, length);
        _time = 0f;
        _active = true;
    }

    public void Stop()
    {
        _active = false;
        _time = 0f;
    }

    public override void Process(AnimationNodeContext context, float time, float weight, List<AnimationStateEntry> output)
    {
        float length = Child?.GetLength(context) ?? 0f;
        if (length <= 1e-5f)
        {
            SetActive(context, 0f);
            return;
        }

        if (context.GetParameter(FireParameter, 0f) >= 0.5f && (!_active || AutoRestart))
            Fire(length);

        if (!_active)
        {
            SetActive(context, 0f);
            return;
        }

        _time += context.Delta;
        if (_time >= _length)
        {
            _active = false;
            SetActive(context, 0f);
            return;
        }

        float envelope = Envelope();
        SetActive(context, envelope);
        Child!.Process(context, MathF.Min(_time, length), weight * envelope, output);
    }

    private float Envelope()
    {
        float fadeIn = FadeInTime <= 0f ? 1f : Math.Clamp(_time / FadeInTime, 0f, 1f);
        float fadeOut = FadeOutTime <= 0f ? 1f : Math.Clamp((_length - _time) / FadeOutTime, 0f, 1f);
        return FadeMode switch
        {
            AnimationNodeOneShotFadeMode.None => 1f,
            AnimationNodeOneShotFadeMode.In => fadeIn,
            AnimationNodeOneShotFadeMode.Out => fadeOut,
            _ => MathF.Min(fadeIn, fadeOut),
        };
    }

    private void SetActive(AnimationNodeContext context, float value)
    {
        if (!string.IsNullOrEmpty(ActiveParameter))
            context.SetParameter(ActiveParameter, value);
    }
}