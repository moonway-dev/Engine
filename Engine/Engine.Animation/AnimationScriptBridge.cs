using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Engine.Mathematics;
using Engine.Scene;
using Engine.Scripting;

namespace Engine.Animation;

public sealed class AnimationScriptBridge : AnimatorBridge
{
    private static readonly ConditionalWeakTable<GameObject, Dictionary<string, float>> FallbackParameters = new();
    private static readonly ConditionalWeakTable<GameObject, ScriptPoseModifier> PoseCallbacks = new();

    private static AnimationPlayer? FindPlayer(GameObject owner) => owner?.GetComponent<AnimationPlayer>();

    private static Dictionary<string, float> Parameters(GameObject owner)
    {
        if (owner is null)
            return new Dictionary<string, float>(StringComparer.Ordinal);
        if (owner.GetComponent<AnimationMixer>() is { } mixer)
            return mixer.Parameters;
        return FallbackParameters.GetOrCreateValue(owner);
    }

    public override void Play(GameObject owner, string clip, float crossFade) =>
        FindPlayer(owner)?.Play(clip, crossFade);

    public override void SetFloat(GameObject owner, string name, float value)
    {
        if (owner is null || string.IsNullOrEmpty(name))
            return;
        Parameters(owner)[name] = value;
    }

    public override float GetFloat(GameObject owner, string name) =>
        owner is not null && !string.IsNullOrEmpty(name) && Parameters(owner).TryGetValue(name, out float value) ? value : 0f;

    public override void SetBool(GameObject owner, string name, bool value) =>
        SetFloat(owner, name, value ? 1f : 0f);

    public override bool GetBool(GameObject owner, string name) => GetFloat(owner, name) >= 0.5f;

    public override void SetInt(GameObject owner, string name, int value) => SetFloat(owner, name, value);

    public override int GetInt(GameObject owner, string name) => (int)GetFloat(owner, name);

    public override void SetTrigger(GameObject owner, string name) => SetFloat(owner, name, 1f);

    public override void ResetTrigger(GameObject owner, string name) => SetFloat(owner, name, 0f);

    public override float GetNormalizedTime(GameObject owner)
    {
        if (FindPlayer(owner) is not { } player)
            return 0f;
        float length = player.CurrentAnimationLength;
        return length > 0f ? player.CurrentAnimationPosition / length : 0f;
    }

    public override void SetNormalizedTime(GameObject owner, float value)
    {
        if (FindPlayer(owner) is not { } player)
            return;
        player.Seek(Math.Clamp(value, 0f, 1f) * player.CurrentAnimationLength, true);
    }

    public override bool IsPlaying(GameObject owner) => FindPlayer(owner)?.IsPlaying ?? false;

    public override void SetSpeed(GameObject owner, float speed)
    {
        if (FindPlayer(owner) is { } player)
            player.SpeedScale = speed;
    }

    public override float GetSpeed(GameObject owner) => FindPlayer(owner)?.SpeedScale ?? 0f;

    public override bool HasCurve(GameObject owner, string path) =>
        !string.IsNullOrEmpty(path) && owner?.GetComponent<AnimationMixer>() is { } mixer && mixer.Curves.ContainsKey(path);

    public override float GetCurve(GameObject owner, string path, float fallback) =>
        !string.IsNullOrEmpty(path) && owner?.GetComponent<AnimationMixer>() is { } mixer ? mixer.GetCurveValue(path, fallback) : fallback;

    public override void PlayOnLayer(GameObject owner, string clip, int layer, float crossFade, bool loop)
    {
        if (FindPlayer(owner) is not { } player)
            return;
        if (layer < 0 || layer >= player.Layers.Count || player.Layers[layer] is not AnimationClipLayer target)
            return;
        target.Loop = loop;
        player.Play(clip, crossFade, 1f, false, layer);
    }

    public override int AddLayer(GameObject owner, string name, float weight, AnimationLayerBlend blend)
    {
        if (FindPlayer(owner) is not { } player)
            return -1;
        AnimationClipLayer layer = player.AddClipLayer(name, weight, (AnimationLayerBlendMode)blend);
        return player.Layers.IndexOf(layer);
    }

    public override void SetLayerWeight(GameObject owner, int layer, float weight)
    {
        if (FindMixer(owner) is { } mixer && layer >= 0 && layer < mixer.Layers.Count)
            mixer.Layers[layer].Weight = Math.Clamp(weight, 0f, 1f);
    }

    public override float GetLayerWeight(GameObject owner, int layer) =>
        FindMixer(owner) is { } mixer && layer >= 0 && layer < mixer.Layers.Count ? mixer.Layers[layer].Weight : 0f;

    public override void SetLayerMask(GameObject owner, int layer, string[] joints)
    {
        if (FindMixer(owner) is not { } mixer || layer < 0 || layer >= mixer.Layers.Count)
            return;
        if (mixer.Skeleton is not { } skeleton)
            return;
        AvatarMask mask = AvatarMask.None(skeleton);
        foreach (string joint in joints)
        {
            int index = skeleton.IndexOf(joint);
            if (index >= 0)
                mask[index] = true;
        }
        mixer.Layers[layer].Mask = mask;
    }

    public override string[] GetJointNames(GameObject owner) =>
        FindMixer(owner)?.Skeleton is { } skeleton ? [.. skeleton.JointNames] : [];

    public override bool TryGetBoneLocalPosition(GameObject owner, string joint, out Vector3 position)
    {
        position = Vector3.Zero;
        if (!TryResolvePose(owner, joint, out AnimationPose pose, out int index))
            return false;
        pose.GetLocalTRS(index, out position, out _, out _);
        return true;
    }

    public override bool TryGetBoneLocalRotation(GameObject owner, string joint, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        if (!TryResolvePose(owner, joint, out AnimationPose pose, out int index))
            return false;
        pose.GetLocalTRS(index, out _, out rotation, out _);
        return true;
    }

    public override bool TryGetBoneLocalScale(GameObject owner, string joint, out Vector3 scale)
    {
        scale = Vector3.One;
        if (!TryResolvePose(owner, joint, out AnimationPose pose, out int index))
            return false;
        pose.GetLocalTRS(index, out _, out _, out scale);
        return true;
    }

    public override void SetBoneLocalPosition(GameObject owner, string joint, Vector3 position) =>
        WriteBone(owner, joint, (pose, index, translation, rotation, scale) => pose.SetLocalTRS(index, position, rotation, scale));

    public override void SetBoneLocalRotation(GameObject owner, string joint, Quaternion rotation) =>
        WriteBone(owner, joint, (pose, index, translation, _, scale) => pose.SetLocalTRS(index, translation, rotation, scale));

    public override void SetBoneLocalScale(GameObject owner, string joint, Vector3 scale) =>
        WriteBone(owner, joint, (pose, index, translation, rotation, _) => pose.SetLocalTRS(index, translation, rotation, scale));

    public override bool TryGetBoneModelPosition(GameObject owner, string joint, out Vector3 position)
    {
        position = Vector3.Zero;
        if (!TryResolvePose(owner, joint, out AnimationPose pose, out int index))
            return false;
        position = pose.GetModelMatrix(index).DecomposeTranslation();
        return true;
    }

    public override void SetPoseCallback(GameObject owner, Action? callback)
    {
        if (owner?.GetComponent<AnimationMixer>() is not { } mixer)
            return;
        if (callback is null)
        {
            if (PoseCallbacks.TryGetValue(owner, out ScriptPoseModifier? existing))
                mixer.RemovePoseModifier(existing);
            PoseCallbacks.Remove(owner);
            return;
        }
        if (PoseCallbacks.TryGetValue(owner, out ScriptPoseModifier? modifier))
        {
            modifier.Callback = callback;
            return;
        }
        modifier = new ScriptPoseModifier { Callback = callback };
        PoseCallbacks.Add(owner, modifier);
        mixer.AddPoseModifier(modifier);
    }

    public override void ClearPoseCallback(GameObject owner) => SetPoseCallback(owner, null);

    public override void Travel(GameObject owner, string state) => FindTree(owner)?.Travel(state);

    public override string GetCurrentState(GameObject owner) => FindTree(owner)?.CurrentAnimationName ?? string.Empty;

    private static AnimationMixer? FindMixer(GameObject owner) => owner?.GetComponent<AnimationMixer>();

    private static AnimationTree? FindTree(GameObject owner) => owner?.GetComponent<AnimationTree>();

    private static bool TryResolvePose(GameObject owner, string joint, out AnimationPose pose, out int index)
    {
        pose = null!;
        index = -1;
        if (string.IsNullOrEmpty(joint) || FindMixer(owner) is not { } mixer || mixer.Pose is not { } current)
            return false;
        index = mixer.Skeleton?.IndexOf(joint) ?? -1;
        if (index < 0)
            return false;
        pose = current;
        return true;
    }

    private static void WriteBone(GameObject owner, string joint, Action<AnimationPose, int, Vector3, Quaternion, Vector3> write)
    {
        if (!TryResolvePose(owner, joint, out AnimationPose pose, out int index))
            return;
        pose.GetLocalTRS(index, out Vector3 translation, out Quaternion rotation, out Vector3 scale);
        write(pose, index, translation, rotation, scale);
        pose.LocalToModel();
    }

    private sealed class ScriptPoseModifier : IPoseModifier
    {
        public Action? Callback;

        public bool Enabled => Callback is not null;

        public int Order => 0;

        public void Modify(AnimationPose pose)
        {
            Callback?.Invoke();
            pose.LocalToModel();
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Generated script registrations preserve each behaviour's public methods; method tracks intentionally resolve the authored public method name at runtime.")]
    public static void Invoke(GameObject owner, string method)
    {
        if (owner is null || string.IsNullOrEmpty(method))
            return;
        foreach (Component component in owner.Components)
        {
            object? target = component is Script script ? script.Instance : component;
            if (target is null)
                continue;
            System.Reflection.MethodInfo? info = target.GetType().GetMethod(
                method,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                null,
                Type.EmptyTypes,
                null);
            if (info is null || info.ReturnType != typeof(void))
                continue;
            try
            {
                info.Invoke(target, null);
                return;
            }
            catch (System.Reflection.TargetInvocationException exception)
            {
                Log.Warning("Animation", $"Method track '{method}' failed: {exception.InnerException?.Message ?? exception.Message}");
                return;
            }
            catch (ArgumentException exception)
            {
                Log.Warning("Animation", $"Method track '{method}' failed: {exception.Message}");
                return;
            }
        }
    }
}