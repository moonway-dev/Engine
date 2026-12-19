using Engine.Mathematics;

namespace Engine.Scene;

public sealed class InstanceGroupComponent : Component
{
    static InstanceGroupComponent() => SceneSerializer.RegisterSupportedType(typeof(InstanceGroupInstance));

    private AssetReference _meshAsset;
    private AssetReference _materialAsset;
    private List<InstanceGroupInstance> _instances = [];
    private ulong _revision;

    public AssetReference MeshAsset
    {
        get => _meshAsset;
        set
        {
            if (_meshAsset == value)
                return;
            _meshAsset = value;
            Touch();
        }
    }

    public AssetReference MaterialAsset
    {
        get => _materialAsset;
        set
        {
            if (_materialAsset == value)
                return;
            _materialAsset = value;
            Touch();
        }
    }

    public List<InstanceGroupInstance> Instances
    {
        get => _instances;
        set
        {
            _instances = value ?? [];
            Touch();
        }
    }

    public Vector3 BoundsCenter { get; set; }
    public Vector3 BoundsExtents { get; set; } = Vector3.One;
    public int RandomSeed { get; set; }
    public ulong Revision => _revision;
    public int ActiveInstanceCount => _instances.Count(instance => instance.Enabled);

    public int AddInstance(Vector3 position, Quaternion rotation, Vector3 scale, bool enabled = true)
    {
        _instances.Add(new InstanceGroupInstance
        {
            Position = position,
            Rotation = rotation,
            Scale = scale,
            Enabled = enabled,
        });
        Touch();
        return _instances.Count - 1;
    }

    public bool RemoveInstanceAt(int index)
    {
        if ((uint)index >= (uint)_instances.Count)
            return false;
        _instances.RemoveAt(index);
        Touch();
        return true;
    }

    public void UpdateInstance(int index, Vector3 position, Quaternion rotation, Vector3 scale, bool enabled = true)
    {
        if ((uint)index >= (uint)_instances.Count)
            throw new ArgumentOutOfRangeException(nameof(index));
        _instances[index] = new InstanceGroupInstance
        {
            Position = position,
            Rotation = rotation,
            Scale = scale,
            Enabled = enabled,
        };
        Touch();
    }

    public void ClearInstances()
    {
        if (_instances.Count == 0)
            return;
        _instances.Clear();
        Touch();
    }

    private void Touch()
    {
        _revision++;
        if (Owner is not null)
            Scene.NotifyChanged(Owner, this, SceneChangeKind.ComponentChanged);
    }
}

public sealed class InstanceGroupInstance
{
    public Vector3 Position { get; set; }
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    public Vector3 Scale { get; set; } = Vector3.One;
    public bool Enabled { get; set; } = true;
}
