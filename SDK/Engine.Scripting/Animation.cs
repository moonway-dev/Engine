using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Scripting;

public enum AnimationLayerBlend
{
    Override,
    Additive,
}

public abstract class AnimatorBridge
{
    public abstract void Play(GameObject owner, string clip, float crossFade);

    public abstract void SetFloat(GameObject owner, string name, float value);

    public abstract float GetFloat(GameObject owner, string name);

    public abstract void SetBool(GameObject owner, string name, bool value);

    public abstract bool GetBool(GameObject owner, string name);

    public abstract void SetInt(GameObject owner, string name, int value);

    public abstract int GetInt(GameObject owner, string name);

    public abstract void SetTrigger(GameObject owner, string name);

    public abstract void ResetTrigger(GameObject owner, string name);

    public abstract float GetNormalizedTime(GameObject owner);

    public abstract void SetNormalizedTime(GameObject owner, float value);

    public abstract bool IsPlaying(GameObject owner);

    public abstract void SetSpeed(GameObject owner, float speed);

    public abstract float GetSpeed(GameObject owner);

    public abstract bool HasCurve(GameObject owner, string path);

    public abstract float GetCurve(GameObject owner, string path, float fallback);

    public abstract void PlayOnLayer(GameObject owner, string clip, int layer, float crossFade, bool loop);

    public abstract int AddLayer(GameObject owner, string name, float weight, AnimationLayerBlend blend);

    public abstract void SetLayerWeight(GameObject owner, int layer, float weight);

    public abstract float GetLayerWeight(GameObject owner, int layer);

    public abstract void SetLayerMask(GameObject owner, int layer, string[] joints);

    public abstract string[] GetJointNames(GameObject owner);

    public abstract bool TryGetBoneLocalPosition(GameObject owner, string joint, out Vector3 position);

    public abstract bool TryGetBoneLocalRotation(GameObject owner, string joint, out Quaternion rotation);

    public abstract bool TryGetBoneLocalScale(GameObject owner, string joint, out Vector3 scale);

    public abstract void SetBoneLocalPosition(GameObject owner, string joint, Vector3 position);

    public abstract void SetBoneLocalRotation(GameObject owner, string joint, Quaternion rotation);

    public abstract void SetBoneLocalScale(GameObject owner, string joint, Vector3 scale);

    public abstract bool TryGetBoneModelPosition(GameObject owner, string joint, out Vector3 position);

    public abstract void SetPoseCallback(GameObject owner, Action? callback);

    public abstract void ClearPoseCallback(GameObject owner);

    public abstract void Travel(GameObject owner, string state);

    public abstract string GetCurrentState(GameObject owner);
}

public static class Animation
{
    public static AnimatorBridge? Bridge { get; set; }

    public static void Play(GameObject owner, string clip, float crossFade = 0.25f) => Bridge?.Play(owner, clip, crossFade);

    public static void SetFloat(GameObject owner, string name, float value) => Bridge?.SetFloat(owner, name, value);

    public static float GetFloat(GameObject owner, string name) => Bridge?.GetFloat(owner, name) ?? 0f;

    public static void SetBool(GameObject owner, string name, bool value) => Bridge?.SetBool(owner, name, value);

    public static bool GetBool(GameObject owner, string name) => Bridge?.GetBool(owner, name) ?? false;

    public static void SetInt(GameObject owner, string name, int value) => Bridge?.SetInt(owner, name, value);

    public static int GetInt(GameObject owner, string name) => Bridge?.GetInt(owner, name) ?? 0;

    public static void SetTrigger(GameObject owner, string name) => Bridge?.SetTrigger(owner, name);

    public static void ResetTrigger(GameObject owner, string name) => Bridge?.ResetTrigger(owner, name);

    public static float GetNormalizedTime(GameObject owner) => Bridge?.GetNormalizedTime(owner) ?? 0f;

    public static void SetNormalizedTime(GameObject owner, float value) => Bridge?.SetNormalizedTime(owner, value);

    public static bool IsPlaying(GameObject owner) => Bridge?.IsPlaying(owner) ?? false;

    public static void SetSpeed(GameObject owner, float speed) => Bridge?.SetSpeed(owner, speed);

    public static float GetSpeed(GameObject owner) => Bridge?.GetSpeed(owner) ?? 0f;

    public static bool HasCurve(GameObject owner, string path) => Bridge?.HasCurve(owner, path) ?? false;

    public static float GetCurve(GameObject owner, string path, float fallback = 0f) => Bridge?.GetCurve(owner, path, fallback) ?? fallback;

    public static void PlayOnLayer(GameObject owner, string clip, int layer, float crossFade = -1f, bool loop = true) =>
        Bridge?.PlayOnLayer(owner, clip, layer, crossFade, loop);

    public static int AddLayer(GameObject owner, string name, float weight = 1f, AnimationLayerBlend blend = AnimationLayerBlend.Override) =>
        Bridge?.AddLayer(owner, name, weight, blend) ?? -1;

    public static void SetLayerWeight(GameObject owner, int layer, float weight) => Bridge?.SetLayerWeight(owner, layer, weight);

    public static float GetLayerWeight(GameObject owner, int layer) => Bridge?.GetLayerWeight(owner, layer) ?? 0f;

    public static void SetLayerMask(GameObject owner, int layer, params string[] joints) => Bridge?.SetLayerMask(owner, layer, joints);

    public static string[] GetJointNames(GameObject owner) => Bridge?.GetJointNames(owner) ?? [];

    public static bool TryGetBoneLocalPosition(GameObject owner, string joint, out Vector3 position)
    {
        position = Vector3.Zero;
        return Bridge?.TryGetBoneLocalPosition(owner, joint, out position) ?? false;
    }

    public static bool TryGetBoneLocalRotation(GameObject owner, string joint, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        return Bridge?.TryGetBoneLocalRotation(owner, joint, out rotation) ?? false;
    }

    public static bool TryGetBoneLocalScale(GameObject owner, string joint, out Vector3 scale)
    {
        scale = Vector3.One;
        return Bridge?.TryGetBoneLocalScale(owner, joint, out scale) ?? false;
    }

    public static void SetBoneLocalPosition(GameObject owner, string joint, Vector3 position) =>
        Bridge?.SetBoneLocalPosition(owner, joint, position);

    public static void SetBoneLocalRotation(GameObject owner, string joint, Quaternion rotation) =>
        Bridge?.SetBoneLocalRotation(owner, joint, rotation);

    public static void SetBoneLocalScale(GameObject owner, string joint, Vector3 scale) =>
        Bridge?.SetBoneLocalScale(owner, joint, scale);

    public static bool TryGetBoneModelPosition(GameObject owner, string joint, out Vector3 position)
    {
        position = Vector3.Zero;
        return Bridge?.TryGetBoneModelPosition(owner, joint, out position) ?? false;
    }

    public static void SetPoseCallback(GameObject owner, Action? callback) => Bridge?.SetPoseCallback(owner, callback);

    public static void ClearPoseCallback(GameObject owner) => Bridge?.ClearPoseCallback(owner);

    public static void Travel(GameObject owner, string state) => Bridge?.Travel(owner, state);

    public static string GetCurrentState(GameObject owner) => Bridge?.GetCurrentState(owner) ?? string.Empty;
}
