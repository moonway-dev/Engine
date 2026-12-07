using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Commands;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.Editor.Documents;

public sealed class AnimationClipDocument : IEditorObject, IDisposable
{
    bool IEditorObject.AllowsSceneEditing => true;
    void IEditorObject.Save() => Save();

    private readonly AnimationClipAssetStore _store;
    private AnimationClipAsset _asset;
    private string _diskContent;
    private bool _disposed;

    public AnimationClipDocument(AnimationClipAssetStore store, AssetReference reference)
    {
        _store = store;
        Reference = store.GetReference(store.ResolvePath(reference));
        _asset = store.Load(Reference);
        _diskContent = Read();
        History.Changed += OnChanged;
    }

    public AssetReference Reference { get; }
    public string Path => _store.ResolvePath(Reference);
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path) + (IsDirty ? "*" : string.Empty);
    public CommandHistory History { get; } = new();
    public bool IsDirty => !History.IsAtSavePoint;
    public bool HasExternalConflict { get; private set; }
    public AnimationClipAsset Asset => _asset.Clone();
    public AnimationClipAsset Working => _asset;
    public Skeleton? Skeleton { get; private set; }
    public ISkinPoseTarget? PreviewTarget { get; private set; }
    public float PreviewTime { get; set; }
    public bool Playing { get; set; }
    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1f;
    public event EventHandler? Changed;

    public void BindSkeleton(Skeleton? skeleton)
    {
        Skeleton = skeleton;
        _previewClip = null;
    }

    public void BindPreviewTarget(ISkinPoseTarget? target)
    {
        PreviewTarget = target;
        if (target is not null && Skeleton is not null)
            target.Skeleton = Skeleton;
    }

    public void Advance(float deltaTime)
    {
        if (!Playing)
            return;
        float duration = _asset.Duration;
        if (duration <= 0f)
        {
            Playing = false;
            return;
        }
        PreviewTime = AnimationSampler.WrapTime(PreviewTime + deltaTime * Speed, duration, Loop);
    }

    private AnimationClip? _previewClip;

    public AnimationClip PreviewClip()
    {
        if (_previewClip is null)
        {
            try
            {
                _previewClip = _asset.ToClip(Skeleton);
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                return AnimationClip.Empty;
            }
        }
        return _previewClip;
    }

    private AnimationPose? _pose;

    public void ApplyPreview()
    {
        if (PreviewTarget is not { } target || target.JointCount == 0)
            return;
        if (_pose is null || _pose.JointCount != target.JointCount)
        {
            Skeleton poseSkeleton = Skeleton is { } skeleton && skeleton.JointCount == target.JointCount
                ? skeleton
                : BuildFlatSkeleton(target.JointCount);
            _pose = new AnimationPose(poseSkeleton);
        }
        AnimationClip clip = PreviewClip();
        if (clip.JointCount > _pose.JointCount)
            return;
        AnimationSampler.Sample(clip, PreviewTime, _pose, Loop);
        _pose.UpdateModelAndSkinning();
        target.ApplyPose(_pose.SkinningMatrices);
    }

    private static Skeleton BuildFlatSkeleton(int jointCount)
    {
        string[] names = new string[jointCount];
        int[] parents = new int[jointCount];
        JointRestPose[] rest = new JointRestPose[jointCount];
        for (int index = 0; index < jointCount; index++)
        {
            names[index] = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            parents[index] = index == 0 ? -1 : index - 1;
            rest[index] = JointRestPose.Identity;
        }
        return new Skeleton("ClipPreview", names, parents, rest);
    }

    public void Edit(string label, Action<AnimationClipAsset> edit, bool allowMerge = true)
    {
        AnimationClipAsset before = _asset.Clone();
        AnimationClipAsset after = before.Clone();
        edit(after);
        after.Validate();
        if (Serialize(before) == Serialize(after))
            return;
        History.Execute(new PropertyCommand<AnimationClipAsset>(label, (Reference.Key, label),
            () => _asset.Clone(), ApplyAsset, before, after), allowMerge);
    }

    private void ApplyAsset(AnimationClipAsset asset)
    {
        _asset = asset;
        _previewClip = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Save(bool overwriteExternal = false)
    {
        if (HasExternalConflict && !overwriteExternal)
            return;
        _store.Save(Reference, _asset);
        _diskContent = Read();
        HasExternalConflict = false;
        History.MarkSavePoint();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Reload()
    {
        ApplyAsset(_store.Load(Reference));
        _diskContent = Read();
        HasExternalConflict = false;
        History.Reset();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Refresh()
    {
        try
        {
            string content = Read();
            if (content == _diskContent)
                return;
            HasExternalConflict = IsDirty;
            if (!IsDirty)
                Reload();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string Read() => File.Exists(Path) ? File.ReadAllText(Path) : string.Empty;

    private static string Serialize(AnimationClipAsset asset) =>
        System.Text.Json.JsonSerializer.Serialize(asset, AnimationClipAsset.JsonOptions);

    private void OnChanged(object? sender, EventArgs args) => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        History.Changed -= OnChanged;
    }
}
