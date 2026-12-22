namespace Engine.Scene;

public sealed class GameObject
{
    private readonly List<Component> _components = [];
    private readonly List<GameObject> _children = [];
    private bool _active = true;

    public Guid Id { get; internal set; }

    public string Name { get; set; } = "GameObject";

    public string Tag { get; set; } = "Untagged";

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value)
                return;
            _active = value;
            Scene.NotifyChanged(this, null, SceneChangeKind.ObjectActiveChanged);
        }
    }

    public Transform Transform { get; }

    public GameObject? Parent { get; private set; }

    public IReadOnlyList<GameObject> Children => _children;

    public IReadOnlyList<Component> Components => _components;

    public Scene Scene { get; private set; }

    public PrefabInstance? PrefabInstance { get; internal set; }

    public bool IsDontDestroyOnLoad { get; private set; }

    public void DontDestroyOnLoad()
    {
        if (Parent is not null)
            throw new InvalidOperationException("Only root objects can be marked DontDestroyOnLoad.");
        IsDontDestroyOnLoad = true;
    }

    public bool IsActiveInHierarchy
    {
        get
        {
            GameObject? current = this;
            while (current is not null)
            {
                if (!current.Active)
                    return false;
                current = current.Parent;
            }
            return true;
        }
    }

    internal GameObject(Scene scene, string name)
    {
        Id = Guid.NewGuid();
        Scene = scene;
        Name = name;
        Transform = new Transform { Owner = this };
    }

    public T AddComponent<[
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces)] T>() where T : Component, new()
    {
        Scene.ComponentRegistry.RegisterRuntimeComponentType(typeof(T));
        T component = new();
        AttachComponent(component);
        return component;
    }

    public T AddComponent<[
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicFields | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.Interfaces)] T>(T component) where T : Component
    {
        Scene.ComponentRegistry.RegisterRuntimeComponentType(typeof(T));
        AttachComponent(component);
        return component;
    }

    public Component AddComponent(string componentKey)
    {
        Component? component = Scene.ComponentRegistry.Create(componentKey);
        if (component is null)
            throw new KeyNotFoundException($"Component key '{componentKey}' is not registered.");
        AttachComponent(component);
        return component;
    }

    public Component AddComponent(Type componentType)
    {
        Component? component = Scene.ComponentRegistry.Create(componentType);
        if (component is null)
            throw new KeyNotFoundException($"Component type '{componentType.FullName}' is not registered.");
        AttachComponent(component);
        return component;
    }

    internal void AttachComponent(Component component)
    {
        AttachComponent(component, invokeLifecycle: true);
    }

    internal void AttachComponentForRestore(Component component)
    {
        AttachComponent(component, invokeLifecycle: false);
    }

    internal void InvokeComponentAttach(Component component)
    {
        if (!_components.Contains(component) || !ReferenceEquals(component.Owner, this))
            throw new InvalidOperationException("The component is not attached to this GameObject.");
        component.OnAttach();
        Scene.StartRuntimeComponent(component);
    }

    internal void RemoveComponentAfterFailedAttach(Component component)
    {
        if (!_components.Remove(component))
            return;
        Scene.Unregister(component);
        component.Owner = null!;
    }

    private void AttachComponent(Component component, bool invokeLifecycle)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (component.Owner is not null)
            throw new InvalidOperationException("A component cannot be attached to more than one GameObject.");
        if (!component.AllowMultiplePerObject && _components.Any(c => c.GetType() == component.GetType()))
            throw new InvalidOperationException($"GameObject '{Name}' already has a component of type '{component.GetType().Name}'.");
        Scene.Register(component);
        component.Owner = this;
        _components.Add(component);
        Scene.NotifyChanged(this, component, SceneChangeKind.ComponentAdded);
        if (!invokeLifecycle)
            return;
        try
        {
            component.OnAttach();
            Scene.StartRuntimeComponent(component);
        }
        catch
        {
            RemoveComponentAfterFailedAttach(component);
            throw;
        }
    }

    public bool CompareTag(string tag) => string.Equals(Tag, tag, StringComparison.Ordinal);

    public GameObject? FindChild(string path) => HierarchyQueries.FindPath(_children, path, includeInactive: true);

    internal static T? Match<T>(Component component) where T : class =>
        component as T ?? (component as Script)?.Instance as T;

    public T? GetComponent<T>() where T : class
    {
        foreach (Component component in _components)
            if (Match<T>(component) is { } match)
                return match;
        return null;
    }

    public IEnumerable<T> GetComponents<T>() where T : class
    {
        foreach (Component component in _components)
            if (Match<T>(component) is { } match)
                yield return match;
    }

    public Component? GetComponent(Type componentType)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        foreach (Component component in _components)
            if (componentType.IsInstanceOfType(component))
                return component;
        return null;
    }

    public Component? GetComponent(string componentKey)
    {
        Type? type = Scene.ComponentRegistry.GetRegisteredType(componentKey);
        return type is null ? null : GetComponent(type);
    }

    public bool TryGetComponent<T>(out T component) where T : class
    {
        component = GetComponent<T>()!;
        return component is not null;
    }

    public T? GetComponentInChildren<T>(bool includeInactive = false) where T : class
    {
        if (GetComponent<T>() is { } match)
            return match;
        return includeInactive || IsActiveInHierarchy ? HierarchyQueries.FindComponent<T>(_children, includeInactive) : null;
    }

    public IEnumerable<T> GetComponentsInChildren<T>() where T : class
    {
        foreach (GameObject child in HierarchyQueries.Enumerate(_children, includeInactive: true))
            if (child.GetComponent<T>() is { } match)
                yield return match;
    }

    public IEnumerable<T> GetComponentsInChildren<T>(bool includeInactive) where T : class =>
        HierarchyQueries.Components<T>(_children, includeInactive, this);

    public T? GetComponentInParent<T>(bool includeInactive = false) where T : class
    {
        for (GameObject? item = this; item is not null; item = item.Parent)
            if ((item == this || includeInactive || item.IsActiveInHierarchy) && item.GetComponent<T>() is { } match)
                return match;
        return null;
    }

    public IEnumerable<T> GetComponentsInParent<T>(bool includeInactive = false) where T : class
    {
        for (GameObject? item = this; item is not null; item = item.Parent)
        {
            if (item != this && !includeInactive && !item.IsActiveInHierarchy)
                continue;
            foreach (Component component in item._components)
                if (Match<T>(component) is { } match)
                    yield return match;
        }
    }

    public bool RemoveComponent<T>() where T : Component
    {
        Component? component = _components.FirstOrDefault(c => c is T);
        return component is not null && RemoveComponent(component);
    }

    public bool RemoveComponent(string componentKey)
    {
        Component? component = GetComponent(componentKey);
        return component is not null && RemoveComponent(component);
    }

    public bool RemoveComponent(Type componentType)
    {
        Component? component = GetComponent(componentType);
        return component is not null && RemoveComponent(component);
    }

    public bool RemoveComponent(Component component)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (!_components.Contains(component))
            return false;
        Scene.StopRuntimeComponent(component);
        component.OnDetach();
        _components.Remove(component);
        Scene.Unregister(component);
        Scene.NotifyChanged(this, component, SceneChangeKind.ComponentRemoved);
        component.Owner = null!;
        return true;
    }

    public void SetParent(GameObject? newParent)
    {
        if (newParent is not null && IsDontDestroyOnLoad)
            throw new InvalidOperationException("A DontDestroyOnLoad object must remain a root object.");
        if (newParent == this)
            throw new InvalidOperationException("Cannot parent a GameObject to itself.");
        if (newParent is not null && !ReferenceEquals(newParent.Scene, Scene))
            throw new InvalidOperationException("Cannot parent a GameObject to an object in another scene.");
        if (newParent is not null && IsAncestorOf(newParent))
            throw new InvalidOperationException("Cannot parent a GameObject to one of its own descendants.");
        if (Parent == newParent)
            return;
        GameObject? oldParent = Parent;
        oldParent?._children.Remove(this);
        if (oldParent is null)
            Scene.RemoveFromRoots(this);
        Parent = newParent;
        if (newParent is not null)
            newParent._children.Add(this);
        else
            Scene.AddToRoots(this);
        Transform.MarkDirty();
        Scene.NotifyChanged(this, null, SceneChangeKind.ParentChanged);
    }

    public bool IsAncestorOf(GameObject other)
    {
        GameObject? current = other.Parent;
        while (current is not null)
        {
            if (current == this)
                return true;
            current = current.Parent;
        }
        return false;
    }

    internal void ChangeScene(Scene scene)
    {
        Scene = scene;
        foreach (GameObject child in _children)
            child.ChangeScene(scene);
    }

    public GameObject Clone() => Scene.CloneSubtree(this, CloneIdPolicy.GenerateNewIds);

    public GameObject Clone(CloneIdPolicy idPolicy, GameObject? parent = null) =>
        Scene.CloneSubtree(this, idPolicy, parent);

    internal void DestroyInternal()
    {
        foreach (GameObject child in _children.ToArray())
            child.DestroyInternal();
        _children.Clear();
        foreach (Component component in _components.ToArray())
            RemoveComponent(component);
        if (Parent is null)
            Scene.RemoveFromRoots(this);
        else
            Parent._children.Remove(this);
        Parent = null;
        Scene.Unregister(this);
    }

    public void Destroy() => Scene.Remove(this);
}
