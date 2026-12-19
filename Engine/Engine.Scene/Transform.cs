using Engine.Mathematics;

namespace Engine.Scene;

public sealed class Transform
{
    private Vector3 _localPosition = Vector3.Zero;
    private Quaternion _localRotation = Quaternion.Identity;
    private Vector3 _localScale = Vector3.One;
    private Matrix4x4 _localMatrix = Matrix4x4.Identity;
    private Matrix4x4 _worldMatrix = Matrix4x4.Identity;
    private Vector3 _renderPosition;
    private Quaternion _renderRotation = Quaternion.Identity;
    private bool _hasRenderPose;
    private bool _renderPoseRelative;
    private Matrix4x4 _relativeRenderMatrix;
    private bool _renderPoseOverridesCurrent;
    private bool _localDirty = true;
    private bool _worldDirty = true;
    private Matrix4x4 _interpolatedWorldMatrix = Matrix4x4.Identity;
    private ulong _interpolatedVersion = ulong.MaxValue;
    private ulong _interpolatedParentVersion = ulong.MaxValue;
    private int _interpolatedAlphaBits;
    private bool _interpolatedValid;

    public GameObject Owner { get; internal set; } = null!;

    public Transform? Parent => Owner.Parent?.Transform;

    public Transform Root
    {
        get
        {
            Transform root = this;
            while (root.Parent is { } parent)
                root = parent;
            return root;
        }
    }

    public int ChildCount => Owner.Children.Count;

    public Transform GetChild(int index) => Owner.Children[index].Transform;

    public Transform? Find(string path) => Owner.FindChild(path)?.Transform;

    public bool IsChildOf(Transform parent) => ReferenceEquals(this, parent) || parent.Owner.IsAncestorOf(Owner);

    public Vector3 LocalPosition
    {
        get => _localPosition;
        set
        {
            if (_localPosition == value)
                return;
            _localPosition = value;
            MarkDirty();
        }
    }

    public Quaternion LocalRotation
    {
        get => _localRotation;
        set
        {
            if (_localRotation == value)
                return;
            _localRotation = value;
            MarkDirty();
        }
    }

    public Vector3 LocalScale
    {
        get => _localScale;
        set
        {
            if (_localScale == value)
                return;
            _localScale = value;
            MarkDirty();
        }
    }

    public Vector3 Position
    {
        get
        {
            UpdateWorld();
            return new Vector3(_worldMatrix.M14, _worldMatrix.M24, _worldMatrix.M34);
        }
        set
        {
            if (Parent is { } parent)
            {
                Matrix4x4 parentInverse = parent.WorldMatrix.Invert();
                LocalPosition = Vector3.TransformPoint(value, parentInverse);
            }
            else
            {
                LocalPosition = value;
            }
        }
    }

    public Quaternion Rotation
    {
        get
        {
            UpdateWorld();
            Matrix4x4 world = _worldMatrix;
            world.Decompose(out _, out Quaternion rotation, out _);
            return rotation;
        }
        set
        {
            Quaternion parentRotation = Parent?.Rotation ?? Quaternion.Identity;
            LocalRotation = parentRotation.Inverse * value;
        }
    }

    public Vector3 LocalEulerAngles
    {
        get => ToEulerAngles(LocalRotation);
        set => LocalRotation = FromEulerAngles(value);
    }

    public Vector3 EulerAngles
    {
        get => ToEulerAngles(Rotation);
        set => Rotation = FromEulerAngles(value);
    }

    private static Vector3 ToEulerAngles(Quaternion rotation)
    {
        Vector3 yawPitchRoll = rotation.ToYawPitchRoll();
        return new Vector3(
            yawPitchRoll.Y * MathUtil.RadToDeg,
            yawPitchRoll.X * MathUtil.RadToDeg,
            yawPitchRoll.Z * MathUtil.RadToDeg);
    }

    private static Quaternion FromEulerAngles(Vector3 euler) => Quaternion.FromYawPitchRoll(
        euler.Y * MathUtil.DegToRad,
        euler.X * MathUtil.DegToRad,
        euler.Z * MathUtil.DegToRad);

    public Vector3 Scale
    {
        get
        {
            UpdateWorld();
            _worldMatrix.Decompose(out Vector3 scale, out _, out _);
            return scale;
        }
    }

    public Vector3 Forward
    {
        get
        {
            UpdateWorld();
            return Vector3.TransformDirection(Vector3.Forward, _worldMatrix).Normalized;
        }
    }

    public Vector3 Right
    {
        get
        {
            UpdateWorld();
            return Vector3.TransformDirection(Vector3.Right, _worldMatrix).Normalized;
        }
    }

    public Vector3 Up
    {
        get
        {
            UpdateWorld();
            return Vector3.TransformDirection(Vector3.Up, _worldMatrix).Normalized;
        }
    }

    public Matrix4x4 LocalMatrix
    {
        get
        {
            UpdateLocal();
            return _localMatrix;
        }
    }

    public Matrix4x4 WorldMatrix
    {
        get
        {
            UpdateWorld();
            return _worldMatrix;
        }
    }

    public ulong RenderMatrixVersion { get; private set; }

    public bool RenderPoseOverridesCurrent =>
        (_hasRenderPose && _renderPoseOverridesCurrent) || Parent?.RenderPoseOverridesCurrent == true;

    public Matrix4x4 RenderWorldMatrix
    {
        get
        {
            UpdateWorld();
            if (_hasRenderPose)
            {
                if (_renderPoseRelative && Parent is { } renderParent)
                    return renderParent.RenderWorldMatrix * _relativeRenderMatrix;
                _worldMatrix.Decompose(out Vector3 scale, out _, out _);
                return Matrix4x4.CreateTRS(_renderPosition, _renderRotation, scale);
            }
            return Parent is { } parent ? parent.RenderWorldMatrix * LocalMatrix : _worldMatrix;
        }
    }

    public Matrix4x4 GetInterpolatedWorldMatrix(float alpha)
    {
        float interpolation = Math.Clamp(alpha, 0f, 1f);
        int alphaBits = BitConverter.SingleToInt32Bits(interpolation);
        ulong parentVersion = Parent?.RenderMatrixVersion ?? 0;
        if (_interpolatedValid && _interpolatedVersion == RenderMatrixVersion
            && _interpolatedParentVersion == parentVersion && _interpolatedAlphaBits == alphaBits)
            return _interpolatedWorldMatrix;
        Matrix4x4 current = WorldMatrix;
        Matrix4x4 previous = RenderWorldMatrix;
        if (RenderPoseOverridesCurrent)
        {
            _interpolatedWorldMatrix = previous;
        }
        else if (interpolation >= 1f || previous == current)
        {
            _interpolatedWorldMatrix = current;
        }
        else
        {
            current.Decompose(out Vector3 scale, out Quaternion rotation, out Vector3 position);
            previous.Decompose(out _, out Quaternion previousRotation, out Vector3 previousPosition);
            _interpolatedWorldMatrix = Matrix4x4.CreateTRS(
                Vector3.Lerp(previousPosition, position, interpolation),
                Quaternion.Slerp(previousRotation, rotation, interpolation),
                scale);
        }
        _interpolatedVersion = RenderMatrixVersion;
        _interpolatedParentVersion = parentVersion;
        _interpolatedAlphaBits = alphaBits;
        _interpolatedValid = true;
        return _interpolatedWorldMatrix;
    }

    public void SetRenderPose(Vector3 position, Quaternion rotation, bool overridesCurrent = false)
    {
        _renderPosition = position;
        _renderRotation = rotation;
        _renderPoseOverridesCurrent = overridesCurrent;
        _hasRenderPose = true;
        _renderPoseRelative = false;
        _interpolatedValid = false;
        PropagateDirty(worldChanged: false);
        if (Owner is not null)
            Owner.Scene.NotifyTransformChanged(Owner);
    }

    public void SetRelativeRenderPose(Vector3 position, Quaternion rotation)
    {
        SetRenderPose(position, rotation, overridesCurrent: true);
        if (Parent is not { } parent)
            return;
        _worldMatrix.Decompose(out Vector3 scale, out _, out _);
        _relativeRenderMatrix = parent.RenderWorldMatrix.Invert() * Matrix4x4.CreateTRS(position, rotation, scale);
        _relativeRenderMatrix.M41 = 0f;
        _relativeRenderMatrix.M42 = 0f;
        _relativeRenderMatrix.M43 = 0f;
        _relativeRenderMatrix.M44 = 1f;
        _renderPoseRelative = true;
    }

    public void ClearRenderPose()
    {
        if (!_hasRenderPose)
            return;
        _hasRenderPose = false;
        _renderPoseOverridesCurrent = false;
        _interpolatedValid = false;
        PropagateDirty(worldChanged: false);
        if (Owner is not null)
            Owner.Scene.NotifyTransformChanged(Owner);
    }

    public void SetLocalTRS(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        _localPosition = position;
        _localRotation = rotation;
        _localScale = scale;
        MarkDirty();
    }

    public void Translate(Vector3 offset) => LocalPosition += offset;

    public void Rotate(Quaternion rotation) => LocalRotation = rotation * _localRotation;

    public void LookAt(Vector3 target, Vector3 up)
    {
        Vector3 forward = (target - Position).Normalized;
        if (forward.Length < MathUtil.Epsilon)
            return;
        Rotation = Quaternion.LookRotation(forward, up);
    }

    internal void MarkDirty()
    {
        _localDirty = true;
        _interpolatedValid = false;
        PropagateDirty(worldChanged: true);
        if (Owner is not null)
            Owner.Scene.NotifyTransformChanged(Owner);
    }

    private void PropagateDirty(bool worldChanged)
    {
        RenderMatrixVersion++;
        if (worldChanged)
            _worldDirty = true;
        if (!worldChanged && Owner is null)
            return;
        IReadOnlyList<GameObject> children = Owner.Children;
        for (int i = 0; i < children.Count; i++)
            children[i].Transform.PropagateDirty(worldChanged);
    }

    private void UpdateLocal()
    {
        if (!_localDirty)
            return;
        _localMatrix = Matrix4x4.CreateTRS(_localPosition, _localRotation, _localScale);
        _localDirty = false;
    }

    private void UpdateWorld()
    {
        UpdateLocal();
        if (!_worldDirty)
            return;
        Transform? parent = Parent;
        _worldMatrix = parent is not null ? parent.WorldMatrix * _localMatrix : _localMatrix;
        _worldDirty = false;
    }
}
