using Engine.Animation;
using Engine.Mathematics;
using Engine.RHI;
using Engine.Scene;

namespace Engine.Rendering;

public sealed class SkinnedMeshRenderer : MeshRenderer, ISkinPoseTarget
{
    private Skeleton? _skeleton;
    private SkinPalette? _palette;
    private IDevice? _paletteDevice;

    [SceneIgnore]
    public Skeleton? Skeleton
    {
        get => _skeleton;
        set
        {
            if (ReferenceEquals(_skeleton, value))
                return;
            _skeleton = value;
            DisposePalette();
            PoseMatrices = null;
        }
    }

    [SceneIgnore]
    public int JointCount => _skeleton?.JointCount ?? 0;

    [SceneIgnore]
    internal SkinPalette? Palette => _palette;

    [SceneIgnore]
    internal bool HasPose { get; set; }

    [SceneIgnore]
    internal Matrix4x4[]? PoseMatrices { get; set; }

    public string ModelKey => ResourceKey;

    public void ApplyPose(ReadOnlySpan<Matrix4x4> skinningMatrices)
    {
        HasPose = true;
        if (_palette is null)
        {
            PoseMatrices ??= new Matrix4x4[skinningMatrices.Length];
            if (PoseMatrices.Length != skinningMatrices.Length)
                PoseMatrices = new Matrix4x4[skinningMatrices.Length];
            skinningMatrices.CopyTo(PoseMatrices);
            return;
        }
        _palette.SetMatrices(skinningMatrices);
        PoseMatrices = null;
    }

    internal SkinPalette? EnsurePalette(IDevice device)
    {
        if (_skeleton is null || _skeleton.JointCount == 0)
            return null;
        if (_palette is not null && ReferenceEquals(_paletteDevice, device) && _palette.JointCount == _skeleton.JointCount)
            return _palette;
        DisposePalette();
        _palette = new SkinPalette(device, _skeleton.JointCount);
        _paletteDevice = device;
        if (PoseMatrices is { } pending && pending.Length == _palette.JointCount)
            _palette.SetMatrices(pending);
        return _palette;
    }

    protected override void OnDetach()
    {
        DisposePalette();
        base.OnDetach();
    }

    internal void DisposePaletteResources() => DisposePalette();

    private void DisposePalette()
    {
        _palette?.Dispose();
        _palette = null;
        _paletteDevice = null;
        HasPose = false;
    }
}
