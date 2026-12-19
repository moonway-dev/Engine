namespace Engine.Scene;

public abstract class Component
{
    public Guid Id { get; internal set; } = Guid.NewGuid();

    internal bool PlayStarted { get; set; }

    public GameObject Owner { get; internal set; } = null!;

    public Transform Transform => Owner.Transform;

    public Scene Scene => Owner.Scene;

    private bool _enabled = true;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;
            _enabled = value;
            if (Owner is not null)
                Scene.NotifyChanged(Owner, this, SceneChangeKind.ComponentEnabledChanged);
        }
    }

    protected void NotifyComponentChanged()
    {
        if (Owner is not null)
            Scene.NotifyChanged(Owner, this, SceneChangeKind.ComponentChanged);
    }

    public virtual void OnDrawGizmos() { }

    public virtual void OnSceneGUI(SceneHandles handles) { }

    public bool CompareTag(string tag) => Owner.CompareTag(tag);

    public T? GetComponent<T>() where T : class => Owner.GetComponent<T>();

    public Component? GetComponent(Type componentType) => Owner.GetComponent(componentType);

    public bool TryGetComponent<T>(out T component) where T : class => Owner.TryGetComponent(out component);

    public IEnumerable<T> GetComponents<T>() where T : class => Owner.GetComponents<T>();

    public T? GetComponentInChildren<T>(bool includeInactive = false) where T : class =>
        Owner.GetComponentInChildren<T>(includeInactive);

    public IEnumerable<T> GetComponentsInChildren<T>() where T : class => Owner.GetComponentsInChildren<T>();

    public IEnumerable<T> GetComponentsInChildren<T>(bool includeInactive) where T : class =>
        Owner.GetComponentsInChildren<T>(includeInactive);

    public T? GetComponentInParent<T>(bool includeInactive = false) where T : class =>
        Owner.GetComponentInParent<T>(includeInactive);

    public IEnumerable<T> GetComponentsInParent<T>(bool includeInactive = false) where T : class =>
        Owner.GetComponentsInParent<T>(includeInactive);

    public GameObject? Find(string name) => Scene.Find(name);

    public GameObject? FindWithTag(string tag) => Scene.FindWithTag(tag);

    public IEnumerable<GameObject> FindAllWithTag(string tag) => Scene.FindAllWithTag(tag);

    public T? FindFirstObjectByType<T>(bool includeInactive = false) where T : class =>
        Scene.FindFirstObjectByType<T>(includeInactive);

    public T? FindAnyObjectByType<T>(bool includeInactive = false) where T : class =>
        Scene.FindAnyObjectByType<T>(includeInactive);

    public IEnumerable<T> FindObjectsByType<T>(bool includeInactive = false) where T : class =>
        Scene.FindObjectsByType<T>(includeInactive);

    public bool IsActiveInHierarchy => Owner.IsActiveInHierarchy && Enabled;

    public virtual bool AllowMultiplePerObject => false;

    public virtual string ComponentTypeName => GetType().Name;

    protected internal virtual void OnAttach()
    {
    }

    protected internal virtual void OnDetach()
    {
    }

    protected internal virtual void OnPlayStop()
    {
    }
}
