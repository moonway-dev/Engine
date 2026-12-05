using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Animation;

public enum AnimationCallbackModeProcess
{
    Physics,
    Idle,
    Manual,
}

public readonly record struct AnimationStateEntry(AnimationData Animation, float Time, float Weight, bool Additive = false);

public class AnimationMixer : Component, ISceneBehaviour
{
    private Skeleton? _skeleton;
    private AnimationPose? _pose;
    private readonly List<ISkinPoseTarget> _targets = [];
    private readonly List<AnimationStateEntry> _states = [];
    private readonly List<(AnimationLayer Layer, int Start, int Count)> _layerRanges = [];
    private readonly Dictionary<AnimationLayer, AnimationPose> _layerPoses = new();
    private PoseBlender? _poseBlender;
    private float[] _touched = [];
    private readonly Dictionary<string, AnimationLibrary> _libraries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _curves = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _methodKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _jointCache = new(StringComparer.Ordinal);
    private string _resolvedModel = string.Empty;
    private float _advanceTime;
    private Vector3 _rootMotionPosition;
    private Quaternion _rootMotionRotation = Quaternion.Identity;
    private Vector3 _rootMotionScale = Vector3.One;
    private bool _started;

    [InspectorGroup("Animation")]
    [InspectorAssetDrop("Mesh")]
    [InspectorTooltip("Skinned model that provides the skeleton. Leave empty to use the model of the skinned renderers below this object.")]
    public string Model { get; set; } = string.Empty;

    [InspectorGroup("Animation")]
    [InspectorAssetDrop("AnimationLibrary")]
    [InspectorTooltip("Animation library asset that provides the clips, and for a tree the animation graph. Leave empty to add libraries from code.")]
    public string LibraryAsset { get; set; } = string.Empty;

    [InspectorGroup("Animation")]
    [InspectorTooltip("Whether the mixer advances and applies animation.")]
    public bool Active { get; set; } = true;

    [InspectorGroup("Animation")]
    [InspectorTooltip("When the mixer is evaluated: during idle updates, fixed physics steps, or only when Advance is called manually.")]
    public AnimationCallbackModeProcess CallbackModeProcess { get; set; } = AnimationCallbackModeProcess.Idle;

    [InspectorGroup("Animation")]
    [InspectorRange(0f, 1f)]
    [InspectorTooltip("Overall influence of the evaluated animation. Zero keeps the rest pose.")]
    public float Weight { get; set; } = 1f;

    [InspectorGroup("Root Motion")]
    [InspectorTooltip("Bone that carries root motion, for example bones/root. Its motion is removed from the pose and exposed as frame deltas. Leave empty for in-place animation.")]
    public string RootMotionTrack { get; set; } = string.Empty;

    [SceneIgnore]
    public Skeleton? Skeleton => _skeleton;

    [SceneIgnore]
    public AnimationPose? Pose => _pose;

    [SceneIgnore]
    public Vector3 RootMotionPosition => _rootMotionPosition;

    [SceneIgnore]
    public Quaternion RootMotionRotation => _rootMotionRotation;

    [SceneIgnore]
    public Vector3 RootMotionScale => _rootMotionScale;

    [SceneIgnore]
    public Vector3 RootMotionPositionDelta { get; private set; }

    [SceneIgnore]
    public Quaternion RootMotionRotationDelta { get; private set; } = Quaternion.Identity;

    [SceneIgnore]
    public float AdvanceTime => _advanceTime;


    [SceneIgnore]
    public Dictionary<string, float> Parameters { get; } = new(StringComparer.Ordinal);

    public void SetParameter(string path, float value)
    {
        if (!string.IsNullOrEmpty(path))
            Parameters[path] = value;
    }

    public float GetParameter(string path) => Parameters.TryGetValue(path, out float value) ? value : 0f;

    [SceneIgnore]
    public IReadOnlyDictionary<string, float> Curves => _curves;

    public bool TryGetCurveValue(string path, out float value) => _curves.TryGetValue(path, out value);

    public float GetCurveValue(string path, float fallback = 0f) => _curves.TryGetValue(path, out float value) ? value : fallback;

    public event Action<string>? AnimationStarted;

    public event Action<string>? AnimationFinished;

    public event Action<string>? AnimationChanged;

    protected void RaiseAnimationStarted(string name) => AnimationStarted?.Invoke(name);

    protected void RaiseAnimationFinished(string name) => AnimationFinished?.Invoke(name);

    protected void RaiseAnimationChanged(string name) => AnimationChanged?.Invoke(name);

    public List<AnimationLayer> Layers { get; } = [new AnimationLayer { Name = "Base" }];

    protected void ReplaceBaseLayer(AnimationLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        Layers[0] = layer;
    }

    public int AddLayer(AnimationLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        Layers.Add(layer);
        return Layers.Count - 1;
    }

    public AnimationLayer? FindLayer(string name)
    {
        foreach (AnimationLayer layer in Layers)
        {
            if (string.Equals(layer.Name, name, StringComparison.Ordinal))
                return layer;
        }
        return null;
    }

    public void RemoveLayer(AnimationLayer layer)
    {
        if (layer is null || Layers.Count <= 1)
            return;
        Layers.Remove(layer);
    }

    public void AddLibrary(string name, AnimationLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (string.IsNullOrEmpty(name))
            name = string.Empty;
        library.Name = name;
        _libraries[name] = library;
        RaiseAnimationChanged(string.Empty);
    }

    public bool RemoveLibrary(string name) => _libraries.Remove(name);

    public bool HasLibrary(string name) => _libraries.ContainsKey(name);

    public AnimationLibrary? GetLibrary(string name) => _libraries.TryGetValue(name ?? string.Empty, out AnimationLibrary? library) ? library : null;

    public IReadOnlyList<string> LibraryNames => [.. _libraries.Keys];

    public IReadOnlyList<string> AnimationNames
    {
        get
        {
            List<string> names = [];
            foreach (AnimationLibrary library in _libraries.Values)
                names.AddRange(library.AnimationNames);
            return names;
        }
    }

    public AnimationData? GetAnimation(string name)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        int separator = name.IndexOf("::", StringComparison.Ordinal);
        if (separator > 0)
        {
            string libraryName = name[..separator];
            string animationName = name[(separator + 2)..];
            return _libraries.TryGetValue(libraryName, out AnimationLibrary? library) ? library.GetAnimation(animationName) : null;
        }
        foreach (AnimationLibrary library in _libraries.Values)
        {
            if (library.GetAnimation(name) is { } animation)
                return animation;
        }
        return null;
    }

    public bool HasAnimation(string name) => GetAnimation(name) is not null;

    public void ClearCaches()
    {
        _jointCache.Clear();
        _skeleton = null;
        _pose = null;
        _resolvedModel = string.Empty;
        _targets.Clear();
        _started = false;
        _rootSource = null;
        _rootSampled = false;
        _loadedLibraryAsset = string.Empty;
    }

    public virtual void Advance(float delta)
    {
        RootMotionPositionDelta = Vector3.Zero;
        RootMotionRotationDelta = Quaternion.Identity;
        if (!Active)
            return;
        Resolve();
        if (_skeleton is null || _pose is null)
            return;
        _advanceTime += delta;
        _states.Clear();
        _rootMotionPosition = Vector3.Zero;
        _rootMotionRotation = Quaternion.Identity;
        _rootMotionScale = Vector3.One;
        CollectLayerStates(delta);
        BlendAndApply(delta);
        if (!_started)
        {
            _started = true;
            RaiseAnimationStarted(CurrentAnimationName);
        }
    }

    public string CurrentAnimationName => GetCurrentAnimationName();

    protected virtual string GetCurrentAnimationName() => string.Empty;

    protected virtual void ProcessLayerStates(AnimationLayer layer, float delta, List<AnimationStateEntry> states)
    {
        switch (layer)
        {
            case AnimationClipLayer clip:
                ProcessClipLayer(clip, delta, states);
                break;
            case AnimationGraphLayer graph:
                ProcessGraphLayer(graph, delta, states);
                break;
        }
    }

    private void CollectLayerStates(float delta)
    {
        _states.Clear();
        _layerRanges.Clear();
        foreach (AnimationLayer layer in Layers)
        {
            if (!layer.Enabled || layer.Weight <= 1e-5f)
                continue;
            int start = _states.Count;
            ProcessLayerStates(layer, delta, _states);
            int count = _states.Count - start;
            if (count > 0)
                _layerRanges.Add((layer, start, count));
        }
    }

    protected void AddState(AnimationStateEntry state) => _states.Add(state);

    private void ProcessClipLayer(AnimationClipLayer layer, float delta, List<AnimationStateEntry> states)
    {
        if (!layer.IsPlaying || string.IsNullOrEmpty(layer.CurrentAnimation))
            return;
        float scaled = delta * layer.SpeedScale;
        layer.Time += scaled;
        if (layer.BlendRemaining > 0f)
        {
            layer.BlendRemaining = MathF.Max(0f, layer.BlendRemaining - MathF.Abs(delta));
            layer.FromTime += scaled;
        }

        float length = GetAnimation(layer.CurrentAnimation)?.ResolvedLength ?? 0f;
        if (length > 0f && layer.Time > length)
        {
            if (layer.Queued && !string.IsNullOrEmpty(layer.QueuedAnimation))
            {
                string queued = layer.QueuedAnimation;
                layer.QueuedAnimation = string.Empty;
                layer.Queued = false;
                StartClip(layer, queued, DefaultBlendTime(), layer.SpeedScale);
            }
            else if (layer.Loop)
            {
                layer.Time %= length;
            }
            else
            {
                layer.Time = length;
                layer.IsPlaying = false;
                RaiseAnimationFinished(layer.CurrentAnimation);
            }
        }

        float progress = layer.BlendDuration <= 0f ? 1f : Math.Clamp(1f - layer.BlendRemaining / layer.BlendDuration, 0f, 1f);
        if (progress < 1f && !string.IsNullOrEmpty(layer.FromAnimation))
        {
            AnimationData? previous = GetAnimation(layer.FromAnimation);
            if (previous is not null)
                states.Add(new AnimationStateEntry(previous, previous.WrapTime(layer.FromTime), 1f - progress));
        }
        if (GetAnimation(layer.CurrentAnimation) is { } current)
            states.Add(new AnimationStateEntry(current, current.WrapTime(layer.Time), progress));
    }

    private void ProcessGraphLayer(AnimationGraphLayer layer, float delta, List<AnimationStateEntry> states)
    {
        if (layer.Root is null)
            return;
        AnimationNodeContext context = new(this, delta, Parameters);
        layer.Root.Process(context, layer.RootTime, 1f, states);
        layer.RootTime += delta;
    }

    protected virtual float DefaultBlendTime() => 0.1f;

    protected void StartClip(AnimationClipLayer layer, string animation, float blend, float speedScale)
    {
        if (string.IsNullOrEmpty(animation))
            return;
        if (string.Equals(animation, layer.CurrentAnimation, StringComparison.Ordinal) && layer.IsPlaying)
            return;
        layer.FromAnimation = layer.IsPlaying ? layer.CurrentAnimation : string.Empty;
        layer.FromTime = layer.Time;
        layer.BlendDuration = MathF.Max(0f, blend);
        layer.BlendRemaining = layer.BlendDuration;
        if (string.Equals(layer.FromAnimation, animation, StringComparison.Ordinal))
            layer.FromAnimation = string.Empty;
        layer.CurrentAnimation = animation;
        layer.Time = 0f;
        layer.IsPlaying = true;
        layer.Queued = false;
        if (speedScale > 0f)
            layer.SpeedScale = speedScale;
        RaiseAnimationChanged(animation);
    }

    void ISceneBehaviour.BehaviourUpdate(in Engine.Core.FrameTime frameTime)
    {
        if (CallbackModeProcess != AnimationCallbackModeProcess.Idle)
            return;
        Advance(frameTime.DeltaTime);
    }

    void ISceneBehaviour.BehaviourFixedUpdate(in Engine.Core.FrameTime frameTime)
    {
        if (CallbackModeProcess != AnimationCallbackModeProcess.Physics)
            return;
        Advance(frameTime.FixedDeltaTime);
    }

    private void Resolve()
    {
        if (_pose is null)
            CollectTargets();
        if (_targets.Count > 0)
        {
            string model = ResolveModelKey();
            if (!string.Equals(model, _resolvedModel, StringComparison.OrdinalIgnoreCase) || _pose is null)
            {
                _resolvedModel = model;
                _skeleton = string.IsNullOrEmpty(model) ? null : AnimationModelResolver.SkeletonResolver?.Invoke(model);
                foreach (ISkinPoseTarget target in _targets)
                    target.Skeleton = _skeleton;
                _jointCache.Clear();
                _pose = _skeleton is { JointCount: > 0 } ? new AnimationPose(_skeleton) : null;
                _pose?.SetToRestPose();
                AnimationChanged?.Invoke(string.Empty);
            }
        }
        LoadLibraryAsset();
    }

    private string _loadedLibraryAsset = string.Empty;

    private void LoadLibraryAsset()
    {
        if (string.IsNullOrEmpty(LibraryAsset) || string.Equals(LibraryAsset, _loadedLibraryAsset, StringComparison.OrdinalIgnoreCase))
            return;
        _loadedLibraryAsset = LibraryAsset;
        AnimationLibraryData? data = AnimationModelResolver.LibraryResolver?.Invoke(LibraryAsset, _resolvedModel);
        if (data is null)
            return;
        AddLibrary(string.Empty, data.Library);
        OnLibraryLoaded(data);
    }

    protected virtual void OnLibraryLoaded(AnimationLibraryData data)
    {
    }

    public void ReloadLibraryAsset()
    {
        _loadedLibraryAsset = string.Empty;
        FlushLibraries();
    }

    private void FlushLibraries()
    {
        _libraries.Clear();
        ResetLayers();
    }

    protected virtual void ResetLayers()
    {
    }

    private string ResolveModelKey()
    {
        if (!string.IsNullOrWhiteSpace(Model))
            return Model;
        foreach (ISkinPoseTarget target in _targets)
        {
            if (!string.IsNullOrEmpty(target.ModelKey))
                return target.ModelKey;
        }
        return string.Empty;
    }

    private void CollectTargets()
    {
        _targets.Clear();
        _poseModifiers.RemoveAll(modifier => modifier is IKModifier);
        if (Owner.GetComponent<ISkinPoseTarget>() is { } self)
            _targets.Add(self);
        foreach (ISkinPoseTarget child in Owner.GetComponentsInChildren<ISkinPoseTarget>())
            _targets.Add(child);
        foreach (IKModifier modifier in Owner.GetComponentsInChildren<IKModifier>())
            AddIKModifier(modifier);
        foreach (Component component in Owner.Components)
        {
            if (component is IKModifier modifier)
                AddIKModifier(modifier);
        }
    }

    private readonly List<IPoseModifier> _poseModifiers = [];
    private bool _poseModifiersSorted = true;

    public IReadOnlyList<IIKModifier> IKModifiers => [.. _poseModifiers.OfType<IIKModifier>()];

    public IReadOnlyList<IPoseModifier> PoseModifiers => _poseModifiers;

    public void AddPoseModifier(IPoseModifier modifier)
    {
        ArgumentNullException.ThrowIfNull(modifier);
        if (_poseModifiers.Contains(modifier))
            return;
        _poseModifiers.Add(modifier);
        _poseModifiersSorted = false;
    }

    public void RemovePoseModifier(IPoseModifier modifier)
    {
        if (_poseModifiers.Remove(modifier))
            _poseModifiersSorted = false;
    }

    public void AddIKModifier(IIKModifier modifier) => AddPoseModifier(modifier);

    public void RemoveIKModifier(IIKModifier modifier) => RemovePoseModifier(modifier);

    private void BlendAndApply(float delta)
    {
        AnimationPose pose = _pose!;
        pose.SetToRestPose();
        EvaluateCurves();
        if (_layerRanges.Count == 0)
        {
            _rootSource = null;
            _rootSampled = false;
            FinishPose(pose);
            return;
        }

        int rootJoint = ResolveRootMotionJoint(out string rootJointName);
        _poseBlender ??= new PoseBlender(pose.JointCount);
        _blendWeight.Clear();

        foreach ((AnimationLayer layer, int start, int count) in _layerRanges)
        {
            AnimationPose scratch = ScratchPose(layer, pose.JointCount);
            scratch.SetToRestPose();
            _blendWeight.Clear();
            if (_touched.Length != pose.JointCount)
                _touched = new float[pose.JointCount];
            Array.Clear(_touched, 0, pose.JointCount);
            bool additiveInLayer = HasAdditiveStates(start, count);
            for (int index = start; index < start + count; index++)
            {
                AnimationStateEntry state = _states[index];
                if (additiveInLayer && state.Additive)
                    continue;
                AccumulateState(scratch, state, LayerStateWeight(start, count, additiveInLayer, state), rootJoint, additive: false);
            }
            if (additiveInLayer)
            {
                float additiveWeight = AdditiveWeight(start, count);
                for (int index = start; index < start + count; index++)
                {
                    AnimationStateEntry state = _states[index];
                    if (!state.Additive)
                        continue;
                    AccumulateState(scratch, state, MathF.Max(0f, state.Weight) / MathF.Max(1e-5f, additiveWeight), rootJoint, additive: true);
                }
            }

            float[] maskWeights = CombinedMask(layer, pose.JointCount);
            if (layer.BlendMode == AnimationLayerBlendMode.Additive)
            {
                MakeDeltaPose(scratch);
                _poseBlender.ApplyAdditive(pose, scratch, layer.Weight, maskWeights);
            }
            else
            {
                _poseBlender.ApplyOverride(pose, scratch, layer.Weight, maskWeights);
            }
        }

        if (Weight < 1f)
            BlendTowardsRestPose(pose);

        ExtractRootMotion(rootJointName, _states);

        FinishPose(pose);
    }

    private float[] CombinedMask(AnimationLayer layer, int jointCount)
    {
        float[] mask = layer.Mask is { } avatar && avatar.JointCount == jointCount ? avatar.GetJointWeights() : [];
        if (mask.Length != jointCount && _touched.Length == jointCount)
            return _touched;
        if (mask.Length != jointCount)
        {
            float[] all = new float[jointCount];
            Array.Fill(all, 1f);
            return all;
        }
        float[] combined = new float[jointCount];
        for (int joint = 0; joint < jointCount; joint++)
            combined[joint] = _touched.Length == jointCount ? _touched[joint] * mask[joint] : mask[joint];
        return combined;
    }

    private float LayerStateWeight(int start, int count, bool additiveInLayer, AnimationStateEntry state)
    {
        float total = 0f;
        float additive = 0f;
        for (int index = start; index < start + count; index++)
        {
            float weight = MathF.Max(0f, _states[index].Weight);
            if (_states[index].Additive)
                additive += weight;
            else
                total += weight;
        }
        bool mixed = additiveInLayer && total > 1e-5f;
        float normalizer = mixed ? total : total + additive;
        return normalizer <= 1e-5f ? 0f : MathF.Max(0f, state.Weight) / normalizer;
    }

    private bool HasAdditiveStates(int start, int count)
    {
        for (int index = start; index < start + count; index++)
        {
            if (_states[index].Additive)
                return true;
        }
        return false;
    }

    private float AdditiveWeight(int start, int count)
    {
        float total = 0f;
        for (int index = start; index < start + count; index++)
        {
            if (_states[index].Additive)
                total += MathF.Max(0f, _states[index].Weight);
        }
        return total;
    }

    private AnimationPose ScratchPose(AnimationLayer layer, int jointCount)
    {
        if (_layerPoses.TryGetValue(layer, out AnimationPose? pose) && pose.JointCount == jointCount)
            return pose;
        pose = new AnimationPose(_skeleton!);
        _layerPoses[layer] = pose;
        return pose;
    }

    private void MakeDeltaPose(AnimationPose pose)
    {
        if (_skeleton is null)
            return;
        for (int joint = 0; joint < pose.JointCount; joint++)
        {
            pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            JointRestPose rest = _skeleton.RestPose[joint];
            pose.SetLocalTRS(joint,
                translation - rest.Translation,
                rest.Rotation.Inverse * rotation,
                scale - rest.Scale);
        }
    }

    private void AccumulateState(AnimationPose pose, AnimationStateEntry state, float weight, int rootJoint, bool additive)
    {
        if (weight <= 1e-5f)
            return;
        AnimationData animation = state.Animation;
        foreach (AnimationTrack track in animation.Tracks)
        {
            if (!AnimationData.TryParseBonePath(track.Path, out string jointName, out string property))
                continue;
            int joint = ResolveJoint(jointName);
            if (joint < 0 || joint == rootJoint)
                continue;
            if (track.Type == AnimationTrackType.Method)
                continue;
            if (additive)
                AccumulateAdditive(pose, joint, property, track, animation, state.Time, weight);
            else
                Accumulate(pose, joint, property, track, animation, state.Time, weight);
        }
    }

    private void AccumulateAdditive(AnimationPose pose, int joint, string property, AnimationTrack track, AnimationData animation, float time, float weight)
    {
        float referenceTime = track.KeyCount > 0 ? track.Times[0] : 0f;
        float blend = Math.Clamp(weight, 0f, 1f);
        pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
        switch (track.Type)
        {
            case AnimationTrackType.Position:
                translation += (animation.SampleVector(track, time, translation)
                    - animation.SampleVector(track, referenceTime, translation)) * blend;
                break;
            case AnimationTrackType.Rotation:
            {
                Quaternion current = animation.SampleQuaternion(track, time, rotation);
                Quaternion reference = animation.SampleQuaternion(track, referenceTime, Quaternion.Identity);
                rotation *= Quaternion.Slerp(Quaternion.Identity, current * reference.Inverse, blend);
                break;
            }
            case AnimationTrackType.Scale:
            {
                Vector3 current = animation.SampleVector(track, time, scale);
                Vector3 reference = animation.SampleVector(track, referenceTime, Vector3.One);
                Vector3 ratio = new(
                    MathF.Abs(reference.X) > 1e-5f ? current.X / reference.X : 1f,
                    MathF.Abs(reference.Y) > 1e-5f ? current.Y / reference.Y : 1f,
                    MathF.Abs(reference.Z) > 1e-5f ? current.Z / reference.Z : 1f);
                scale *= Vector3.Lerp(Vector3.One, ratio, blend);
                break;
            }
        }
        pose.SetLocalTRS(joint, translation, rotation, scale);
        if (_touched.Length == pose.JointCount)
            _touched[joint] = 1f;
    }

    private AnimationData? _rootSource;
    private float _rootTimePrevious;
    private bool _rootSampled;
    private Vector3 _rootPositionPrevious;
    private Quaternion _rootRotationPrevious = Quaternion.Identity;
    private Vector3 _rootScalePrevious = Vector3.One;

    private int ResolveRootMotionJoint(out string jointName)
    {
        jointName = string.Empty;
        string path = RootMotionTrack;
        if (string.IsNullOrEmpty(path))
            return -1;
        if (!AnimationData.TryParseBonePath(path, out string joint, out _)
            && !AnimationData.TryParseBonePath(path + "/position", out joint, out _))
            return -1;
        jointName = joint;
        return ResolveJoint(joint);
    }

    private static bool HasRootMotionTracks(AnimationData animation, string jointName) =>
        animation.HasTrack(AnimationData.BonePath(jointName, "position"))
        || animation.HasTrack(AnimationData.BonePath(jointName, "rotation"))
        || animation.HasTrack(AnimationData.BonePath(jointName, "scale"));

    private void ExtractRootMotion(string jointName, List<AnimationStateEntry> states)
    {
        if (string.IsNullOrEmpty(jointName))
        {
            _rootSource = null;
            _rootSampled = false;
            return;
        }

        AnimationData? source = null;
        float time = 0f;
        float best = 0f;
        foreach (AnimationStateEntry state in states)
        {
            if (state.Additive)
                continue;
            float weight = MathF.Max(0f, state.Weight);
            if (weight <= best || !HasRootMotionTracks(state.Animation, jointName))
                continue;
            best = weight;
            source = state.Animation;
            time = state.Time;
        }
        if (source is null)
        {
            _rootSource = null;
            _rootSampled = false;
            return;
        }

        bool continuous = _rootSampled && ReferenceEquals(_rootSource, source);
        AnimationTrack? positionTrack = source.Track(AnimationData.BonePath(jointName, "position"));
        AnimationTrack? rotationTrack = source.Track(AnimationData.BonePath(jointName, "rotation"));
        AnimationTrack? scaleTrack = source.Track(AnimationData.BonePath(jointName, "scale"));

        Vector3 position = positionTrack is null
            ? continuous ? _rootPositionPrevious : Vector3.Zero
            : source.SampleVector(positionTrack, time, Vector3.Zero);
        Quaternion rotation = rotationTrack is null
            ? continuous ? _rootRotationPrevious : Quaternion.Identity
            : source.SampleQuaternion(rotationTrack, time, Quaternion.Identity);
        Vector3 scale = scaleTrack is null
            ? continuous ? _rootScalePrevious : Vector3.One
            : source.SampleVector(scaleTrack, time, Vector3.One);

        if (continuous)
        {
            RootMotionPositionDelta = RootVectorDelta(source, positionTrack, time, position, _rootPositionPrevious);
            RootMotionRotationDelta = RootRotationDelta(source, rotationTrack, time, rotation, _rootRotationPrevious);
        }

        _rootMotionPosition = position;
        _rootMotionRotation = rotation;
        _rootMotionScale = scale;
        _rootPositionPrevious = position;
        _rootRotationPrevious = rotation;
        _rootScalePrevious = scale;
        _rootTimePrevious = time;
        _rootSource = source;
        _rootSampled = true;
    }

    private Vector3 RootVectorDelta(AnimationData source, AnimationTrack? track, float time, Vector3 current, Vector3 previous) =>
        track is null || track.KeyCount == 0
            ? Vector3.Zero
            : Looped(source, time)
                ? (source.SampleVector(track, track.LastKeyTime, current) - previous)
                    + (current - source.SampleVector(track, track.Times[0], current))
                : current - previous;

    private Quaternion RootRotationDelta(AnimationData source, AnimationTrack? track, float time, Quaternion current, Quaternion previous)
    {
        if (track is null || track.KeyCount == 0)
            return Quaternion.Identity;
        if (!Looped(source, time))
            return (current * previous.Inverse).Normalized;
        Quaternion atEnd = source.SampleQuaternion(track, track.LastKeyTime, current);
        Quaternion atStart = source.SampleQuaternion(track, track.Times[0], current);
        return (atEnd * previous.Inverse * (current * atStart.Inverse)).Normalized;
    }

    private bool Looped(AnimationData source, float time) =>
        time < _rootTimePrevious && source.LoopMode != AnimationLoopMode.None && source.ResolvedLength > 0f;

    private void BlendTowardsRestPose(AnimationPose pose)
    {
        if (_skeleton is null)
            return;
        float weight = Math.Clamp(Weight, 0f, 1f);
        for (int joint = 0; joint < _skeleton.JointCount; joint++)
        {
            pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
            JointRestPose rest = _skeleton.RestPose[joint];
            pose.SetLocalTRS(joint,
                Vector3.Lerp(rest.Translation, translation, weight),
                Quaternion.Slerp(rest.Rotation, rotation, weight),
                Vector3.Lerp(rest.Scale, scale, weight));
        }
    }

    private void Accumulate(AnimationPose pose, int joint, string property, AnimationTrack track, AnimationData animation, float time, float weight)
    {
        pose.GetLocalTRS(joint, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
        if (_blendWeight.TryGetValue((joint, property), out float accumulated))
        {
            float blend = weight / (accumulated + weight);
            switch (track.Type)
            {
                case AnimationTrackType.Position:
                    translation = Vector3.Lerp(translation, animation.SampleVector(track, time, translation), blend);
                    break;
                case AnimationTrackType.Rotation:
                    rotation = Quaternion.Slerp(rotation, animation.SampleQuaternion(track, time, rotation), blend);
                    break;
                case AnimationTrackType.Scale:
                    scale = Vector3.Lerp(scale, animation.SampleVector(track, time, scale), blend);
                    break;
            }
            _blendWeight[(joint, property)] = accumulated + weight;
        }
        else
        {
            switch (track.Type)
            {
                case AnimationTrackType.Position:
                    translation = animation.SampleVector(track, time, translation);
                    break;
                case AnimationTrackType.Rotation:
                    rotation = animation.SampleQuaternion(track, time, rotation);
                    break;
                case AnimationTrackType.Scale:
                    scale = animation.SampleVector(track, time, scale);
                    break;
            }
            _blendWeight[(joint, property)] = weight;
        }
        pose.SetLocalTRS(joint, translation, rotation, scale);
        if (_touched.Length == pose.JointCount)
            _touched[joint] = 1f;
    }

    private readonly Dictionary<(int Joint, string Property), float> _blendWeight = [];

    private void InvokeMethod(string method)
    {
        if (string.IsNullOrEmpty(method))
            return;
        AnimationScriptBridge.Invoke(Owner, method);
    }

    private void EvaluateCurves()
    {
        _curves.Clear();
        _methodKeys.Clear();
        if (_layerRanges.Count == 0)
            return;

        float layerWeightSum = 0f;
        foreach ((AnimationLayer layer, _, _) in _layerRanges)
            layerWeightSum += MathF.Max(0f, layer.Weight);
        if (layerWeightSum <= 1e-5f)
            return;

        foreach ((AnimationLayer layer, int start, int count) in _layerRanges)
        {
            float layerWeight = MathF.Max(0f, layer.Weight) / layerWeightSum;
            bool additiveInLayer = HasAdditiveStates(start, count);
            float additiveWeight = additiveInLayer ? AdditiveWeight(start, count) : 0f;
            for (int index = start; index < start + count; index++)
            {
                AnimationStateEntry state = _states[index];
                float weight;
                if (state.Additive)
                {
                    if (!additiveInLayer)
                        continue;
                    weight = MathF.Max(0f, state.Weight) / MathF.Max(1e-5f, additiveWeight);
                }
                else
                {
                    weight = LayerStateWeight(start, count, additiveInLayer, state);
                }
                weight *= layerWeight;
                if (weight > 1e-5f)
                    AccumulateCurves(state, weight, state.Additive);
                EvaluateMethods(state);
            }
        }
    }

    private void AccumulateCurves(AnimationStateEntry state, float weight, bool additive)
    {
        AnimationData animation = state.Animation;
        foreach (AnimationTrack track in animation.Tracks)
        {
            if (!track.Path.StartsWith(AnimationData.Value, StringComparison.Ordinal))
                continue;
            float value = animation.SampleFloat(track, state.Time, 0f);
            if (additive)
            {
                float reference = animation.SampleFloat(track, track.KeyCount > 0 ? track.Times[0] : 0f, 0f);
                value -= reference;
            }
            _curves[track.Path] = _curves.TryGetValue(track.Path, out float existing) ? existing + value * weight : value * weight;
        }
    }

    private void EvaluateMethods(AnimationStateEntry state)
    {
        AnimationData animation = state.Animation;
        foreach (AnimationTrack track in animation.Tracks)
        {
            if (track.Type != AnimationTrackType.Method || track.KeyCount == 0 || track.Methods.Length == 0)
                continue;
            int key = animation.KeyAt(track, state.Time);
            if (key < 0 || key >= track.Methods.Length)
                continue;
            if (_methodKeys.TryGetValue(track.Path, out int previous) && previous == key)
                continue;
            _methodKeys[track.Path] = key;
            InvokeMethod(track.Methods[key]);
        }
    }

    private int ResolveJoint(string jointName)
    {
        if (_jointCache.TryGetValue(jointName, out int cached))
            return cached;
        int joint = _skeleton?.IndexOf(jointName) ?? -1;
        _jointCache[jointName] = joint;
        return joint;
    }

    private void SortPoseModifiers()
    {
        if (_poseModifiersSorted)
            return;
        _poseModifiers.Sort((left, right) => left.Order.CompareTo(right.Order));
        _poseModifiersSorted = true;
    }

    private void FinishPose(AnimationPose pose)
    {
        _blendWeight.Clear();
        pose.LocalToModel();
        SortPoseModifiers();
        foreach (IPoseModifier modifier in _poseModifiers)
        {
            if (modifier.Enabled)
                modifier.Modify(pose);
        }
        pose.UpdateModelAndSkinning();
        foreach (ISkinPoseTarget target in _targets)
            target.ApplyPose(pose.SkinningMatrices);
    }
}