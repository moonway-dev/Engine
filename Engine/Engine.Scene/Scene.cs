namespace Engine.Scene;

using System.Diagnostics.CodeAnalysis;
using Engine.Mathematics;

public enum SkyboxMode
{
    SolidColor,
    Procedural,
}

public sealed class Scene
{
    private readonly Dictionary<Guid, GameObject> _objectsById = [];
    private readonly Dictionary<Guid, Component> _componentsById = [];
    private readonly Dictionary<Type, HashSet<Component>> _componentsByType = [];
    private readonly List<SceneChange> _changes = [];
    private readonly List<GameObject> _rootObjects = [];
    private readonly List<UnknownComponentPayload> _unknownComponents = [];
    private readonly List<SceneDiagnostic> _diagnostics = [];
    private readonly List<Component> _runtimeStartedComponents = [];
    private bool _runtimeActive;
    private Vector4 _skyColor = new(0.35f, 0.55f, 0.85f, 1f);
    private SkyboxMode _skyboxMode = SkyboxMode.SolidColor;
    private Vector3 _sunDirection = new(0.35f, 0.45f, -0.55f);
    private bool _cloudsEnabled;
    private string _cloudPreset = CloudPresets.Names[0];
    private float _cloudCoverage = 0.3f;
    private float _cloudDensity = 0.55f;
    private float _cloudWindSpeed = 0.3f;

    public string Name { get; set; } = "Scene";

    public SceneLoadingState Loading { get; set; } = new();

    public Func<SceneLoadRequest, bool>? SceneLoader { get; set; }

    public bool LoadScene(string path) => SceneLoader?.Invoke(new SceneLoadRequest(path)) ?? false;

    public Vector4 SkyColor { get => _skyColor; set { if (_skyColor == value) return; _skyColor = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("SolidColor fills the background with SkyColor; Procedural renders a physically based sky driven by the sun direction.")]
    public SkyboxMode SkyboxMode { get => _skyboxMode; set { if (_skyboxMode == value) return; _skyboxMode = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("Direction toward the sun used by the procedural sky when the scene has no directional light.")]
    public Vector3 SunDirection { get => _sunDirection; set { if (_sunDirection == value) return; _sunDirection = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("Enables volumetric clouds in the procedural sky.")]
    public bool CloudsEnabled { get => _cloudsEnabled; set { if (_cloudsEnabled == value) return; _cloudsEnabled = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("Cloud preset: Sunny, Partly cloudy, Overcast or Stormy.")]
    public string CloudPreset { get => _cloudPreset; set { if (_cloudPreset == value) return; _cloudPreset = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("How much of the sky the clouds cover.")]
    [InspectorRange(0f, 1f)]
    public float CloudCoverage { get => _cloudCoverage; set { if (_cloudCoverage == value) return; _cloudCoverage = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("How thick and opaque the clouds are.")]
    [InspectorRange(0.1f, 2f)]
    public float CloudDensity { get => _cloudDensity; set { if (_cloudDensity == value) return; _cloudDensity = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    [InspectorTooltip("How fast the clouds drift with the wind.")]
    [InspectorRange(0f, 2f)]
    public float CloudWindSpeed { get => _cloudWindSpeed; set { if (_cloudWindSpeed == value) return; _cloudWindSpeed = value; NotifyChanged(null, null, SceneChangeKind.ComponentChanged); } }

    public int SourceVersion { get; internal set; } = SceneSerializer.CurrentVersion;

    public int Version { get; set; } = SceneSerializer.CurrentVersion;

    public IReadOnlyList<GameObject> RootObjects => _rootObjects;

    public IReadOnlyCollection<GameObject> AllObjects => _objectsById.Values;

    public IReadOnlyCollection<Component> AllComponents => _componentsById.Values;

    public long ChangeVersion { get; private set; }

    public bool HasChangeGap(long version) =>
        _changes.Count > 0 && version >= 0 && version < _changes[0].Version - 1;

    public IReadOnlyList<SceneChange> ChangesSince(long version)
    {
        if (version >= ChangeVersion)
            return [];
        int start = 0;
        while (start < _changes.Count && _changes[start].Version <= version)
            start++;
        return start == 0 ? _changes.ToArray() : _changes.Skip(start).ToArray();
    }

    public IReadOnlyCollection<T> ComponentsOfType<T>() where T : class
    {
        if (!_componentsByType.TryGetValue(typeof(T), out HashSet<Component>? components))
            return [];
        return components.OfType<T>().ToArray();
    }

    public void NotifyChanged(GameObject? gameObject, Component? component, SceneChangeKind kind)
    {
        ChangeVersion++;
        _changes.Add(new SceneChange(ChangeVersion, kind, gameObject, component));
        if (_changes.Count > 8192)
            _changes.RemoveRange(0, _changes.Count - 4096);
    }

    internal void NotifyTransformChanged(GameObject gameObject) =>
        NotifyChanged(gameObject, null, SceneChangeKind.TransformChanged);

    public IReadOnlyList<UnknownComponentPayload> UnknownComponents => _unknownComponents;

    public IReadOnlyList<SceneDiagnostic> Diagnostics => _diagnostics;

    public ComponentRegistry ComponentRegistry { get; }

    public Scene(string name = "Scene")
        : this(name, null)
    {
    }

    public Scene(string name, ComponentRegistry? componentRegistry)
    {
        Name = name;
        ComponentRegistry = componentRegistry?.Clone() ?? new ComponentRegistry();
        ComponentRegistry.RegisterBuiltIns();
        if (componentRegistry is null)
            ComponentRegistry.RegisterProjectScripts();
    }

    public void BeginRuntime()
    {
        if (_runtimeActive)
            return;
        _runtimeActive = true;
        foreach (Component component in _componentsById.Values.ToArray())
            StartRuntimeComponent(component);
    }

    public void EndRuntime()
    {
        if (!_runtimeActive)
            return;
        _runtimeActive = false;
        List<Exception>? errors = null;
        foreach (Component component in _runtimeStartedComponents.ToArray().Reverse())
        {
            try { StopRuntimeComponent(component); }
            catch (Exception exception) { (errors ??= []).Add(exception); }
        }
        if (errors is not null)
            throw new AggregateException("One or more runtime components failed to stop.", errors);
    }

    internal void StartRuntimeComponent(Component component)
    {
        if (!_runtimeActive || component.PlayStarted || component is not ISceneRuntimeComponent listener
            || !_componentsById.TryGetValue(component.Id, out Component? registered) || !ReferenceEquals(registered, component))
            return;
        component.PlayStarted = true;
        _runtimeStartedComponents.Add(component);
        listener.OnPlayStart();
    }

    internal void StopRuntimeComponent(Component component)
    {
        if (!component.PlayStarted)
            return;
        component.PlayStarted = false;
        _runtimeStartedComponents.Remove(component);
        component.OnPlayStop();
    }

    public GameObject CreateObject(string name = "GameObject", GameObject? parent = null)
    {
        if (parent is not null && !ReferenceEquals(parent.Scene, this))
            throw new InvalidOperationException("Cannot create a child under an object in another scene.");
        GameObject gameObject = new(this, name);
        Register(gameObject);
        if (parent is not null)
            gameObject.SetParent(parent);
        else
            _rootObjects.Add(gameObject);
        return gameObject;
    }

    internal void Register(GameObject gameObject)
    {
        if (gameObject.Id == Guid.Empty)
            gameObject.Id = Guid.NewGuid();
        if (!_objectsById.TryAdd(gameObject.Id, gameObject))
            throw new InvalidOperationException($"A GameObject with ID '{gameObject.Id}' already exists in scene '{Name}'.");
        NotifyChanged(gameObject, null, SceneChangeKind.ObjectAdded);
    }

    internal void Register(Component component)
    {
        if (component.Id == Guid.Empty)
            component.Id = Guid.NewGuid();
        if (!_componentsById.TryAdd(component.Id, component))
            throw new InvalidOperationException($"A component with ID '{component.Id}' already exists in scene '{Name}'.");
        foreach (Type type in ComponentTypes(ComponentRegistry.GetRegisteredComponentType(component)))
        {
            if (!_componentsByType.TryGetValue(type, out HashSet<Component>? components))
                _componentsByType.Add(type, components = []);
            components.Add(component);
        }
    }

    private static IEnumerable<Type> ComponentTypes(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
            yield return current;
        foreach (Type @interface in type.GetInterfaces())
            yield return @interface;
    }

    internal void ReRegisterWithId(GameObject gameObject, Guid id)
    {
        if (id == Guid.Empty)
            throw new InvalidOperationException("GameObject IDs cannot be empty.");
        if (gameObject.Id == id)
            return;
        if (_objectsById.TryGetValue(id, out GameObject? existing) && !ReferenceEquals(existing, gameObject))
            throw new InvalidOperationException($"A GameObject with ID '{id}' already exists in scene '{Name}'.");
        if (!_objectsById.TryGetValue(gameObject.Id, out GameObject? registered) || !ReferenceEquals(registered, gameObject))
            throw new InvalidOperationException("The GameObject is not registered in this scene.");
        _objectsById.Remove(gameObject.Id);
        gameObject.Id = id;
        _objectsById.Add(id, gameObject);
    }

    internal void ReRegisterWithId(Component component, Guid id)
    {
        if (id == Guid.Empty)
            throw new InvalidOperationException("Component IDs cannot be empty.");
        if (component.Id == id)
            return;
        if (_componentsById.TryGetValue(id, out Component? existing) && !ReferenceEquals(existing, component))
            throw new InvalidOperationException($"A component with ID '{id}' already exists in scene '{Name}'.");
        if (!_componentsById.TryGetValue(component.Id, out Component? registered) || !ReferenceEquals(registered, component))
            throw new InvalidOperationException("The component is not registered in this scene.");
        _componentsById.Remove(component.Id);
        component.Id = id;
        _componentsById.Add(id, component);
    }

    internal void AddToRoots(GameObject gameObject)
    {
        if (!_rootObjects.Contains(gameObject))
            _rootObjects.Add(gameObject);
    }

    internal void RemoveFromRoots(GameObject gameObject) => _rootObjects.Remove(gameObject);

    internal void Unregister(GameObject gameObject)
    {
        if (_objectsById.TryGetValue(gameObject.Id, out GameObject? registered) && ReferenceEquals(registered, gameObject))
            _objectsById.Remove(gameObject.Id);
        _unknownComponents.RemoveAll(payload => payload.OwnerId == gameObject.Id);
        NotifyChanged(gameObject, null, SceneChangeKind.ObjectRemoved);
    }

    internal void Unregister(Component component)
    {
        StopRuntimeComponent(component);
        if (_componentsById.TryGetValue(component.Id, out Component? registered) && ReferenceEquals(registered, component))
            _componentsById.Remove(component.Id);
        foreach (Type type in ComponentTypes(ComponentRegistry.GetRegisteredComponentType(component)))
            if (_componentsByType.TryGetValue(type, out HashSet<Component>? components))
                components.Remove(component);
    }

    internal void AddUnknownComponent(UnknownComponentPayload payload)
    {
        _unknownComponents.Add(payload);
    }

    internal void AddDiagnostic(SceneDiagnostic diagnostic)
    {
        _diagnostics.Add(diagnostic);
    }

    public void MoveDontDestroyOnLoadTo(Scene destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        GameObject[] roots = _rootObjects.Where(root => root.IsDontDestroyOnLoad).ToArray();
        GameObject[] duplicates = roots.Select(root => destination.FindById(root.Id))
            .Where(item => item is { Parent: null }).Cast<GameObject>().ToArray();
        bool IsDuplicate(GameObject item) => duplicates.Any(root => ReferenceEquals(root, item) || root.IsAncestorOf(item));
        GameObject[] objects = roots.SelectMany(root => EnumerateHierarchy().Where(item => ReferenceEquals(item, root) || root.IsAncestorOf(item))).ToArray();
        if (objects.Any(item => destination._objectsById.TryGetValue(item.Id, out GameObject? other) && !IsDuplicate(other)
            || item.Components.Any(component => destination._componentsById.TryGetValue(component.Id, out Component? existing) && !IsDuplicate(existing.Owner))))
            throw new InvalidOperationException("The destination already contains a persistent object or component ID.");
        foreach (GameObject duplicate in duplicates)
            destination.Remove(duplicate);
        foreach (GameObject root in roots)
            MoveRootTo(root, destination);
    }

    public void MoveRootTo(GameObject root, Scene destination)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(destination);
        if (!ReferenceEquals(root.Scene, this) || root.Parent is not null)
            throw new InvalidOperationException("Only a root object in this scene can be moved.");
        if (ReferenceEquals(this, destination))
            return;
        GameObject[] objects = EnumerateHierarchy().Where(item => ReferenceEquals(item, root) || root.IsAncestorOf(item)).ToArray();
        if (objects.Any(item => destination._objectsById.ContainsKey(item.Id) || item.Components.Any(component => destination._componentsById.ContainsKey(component.Id))))
            throw new InvalidOperationException("The destination already contains an object or component with the same ID.");
        _rootObjects.Remove(root);
        foreach (GameObject item in objects)
        {
            foreach (Component component in item.Components)
            {
                if (_componentsById.Remove(component.Id))
                {
                    foreach (Type type in ComponentTypes(ComponentRegistry.GetRegisteredComponentType(component)))
                        if (_componentsByType.TryGetValue(type, out HashSet<Component>? components))
                            components.Remove(component);
                    NotifyChanged(item, component, SceneChangeKind.ComponentRemoved);
                }
                _runtimeStartedComponents.Remove(component);
            }
            if (_objectsById.Remove(item.Id))
                NotifyChanged(item, null, SceneChangeKind.ObjectRemoved);
            _unknownComponents.RemoveAll(payload => payload.OwnerId == item.Id);
        }
        root.ChangeScene(destination);
        foreach (GameObject item in objects)
        {
            destination.Register(item);
            foreach (Component component in item.Components)
            {
                destination.Register(component);
                destination.NotifyChanged(item, component, SceneChangeKind.ComponentAdded);
                if (component.PlayStarted && !destination._runtimeStartedComponents.Contains(component))
                    destination._runtimeStartedComponents.Add(component);
            }
        }
        destination.AddToRoots(root);
    }

    public void Remove(GameObject gameObject)
    {
        ArgumentNullException.ThrowIfNull(gameObject);
        if (!_objectsById.TryGetValue(gameObject.Id, out GameObject? registered) || !ReferenceEquals(registered, gameObject))
            return;
        gameObject.DestroyInternal();
    }

    public GameObject? FindById(Guid id) => _objectsById.GetValueOrDefault(id);

    public GameObject? FindWithTag(string tag) => FindWithTag(tag, includeInactive: false);

    public GameObject? FindWithTag(string tag, bool includeInactive) =>
        HierarchyQueries.FindObject(_rootObjects, tag, byTag: true, includeInactive);

    public IEnumerable<GameObject> FindAllWithTag(string tag) => FindAllWithTag(tag, includeInactive: false);

    public IEnumerable<GameObject> FindAllWithTag(string tag, bool includeInactive)
    {
        foreach (GameObject item in HierarchyQueries.Enumerate(_rootObjects, includeInactive))
            if (item.CompareTag(tag))
                yield return item;
    }

    public Component? FindComponentById(Guid id) => _componentsById.GetValueOrDefault(id);

    public GameObject? FindByName(string name) =>
        _objectsById.Values.FirstOrDefault(item => item.Name.Equals(name, StringComparison.Ordinal));

    public GameObject? FindByName(string name, bool includeInactive) => includeInactive
        ? FindByName(name)
        : HierarchyQueries.FindObject(_rootObjects, name, byTag: false, includeInactive: false);

    public GameObject? Find(string name, bool includeInactive = true) =>
        name.Contains('/') ? FindByPath(name, includeInactive) : FindByName(name, includeInactive);

    public GameObject? FindByPath(string path, bool includeInactive = true) =>
        HierarchyQueries.FindPath(_rootObjects, path.AsSpan(path.StartsWith('/') ? 1 : 0), includeInactive);

    public T? FindComponent<T>(bool includeInactive = true) where T : class =>
        HierarchyQueries.FindComponent<T>(_rootObjects, includeInactive);

    public IEnumerable<T> FindComponents<T>(bool includeInactive = true) where T : class
    {
        foreach (Component component in _componentsById.Values)
            if ((includeInactive || component.Owner.IsActiveInHierarchy) && GameObject.Match<T>(component) is { } typed)
                yield return typed;
    }

    public T? FindFirstObjectByType<T>(bool includeInactive = false) where T : class
    {
        if (typeof(T) != typeof(GameObject) && typeof(T) != typeof(Transform))
            return FindComponent<T>(includeInactive);
        foreach (GameObject root in _rootObjects)
            if (includeInactive || root.Active)
                return typeof(T) == typeof(GameObject) ? (T)(object)root : (T)(object)root.Transform;
        return null;
    }

    public T? FindAnyObjectByType<T>(bool includeInactive = false) where T : class => FindFirstObjectByType<T>(includeInactive);

    public IEnumerable<T> FindObjectsByType<T>(bool includeInactive = false) where T : class
    {
        if (typeof(T) == typeof(GameObject))
            return (IEnumerable<T>)HierarchyQueries.Enumerate(_rootObjects, includeInactive);
        if (typeof(T) == typeof(Transform))
            return (IEnumerable<T>)HierarchyQueries.Enumerate(_rootObjects, includeInactive).Select(item => item.Transform);
        return FindComponents<T>(includeInactive);
    }

    public IEnumerable<GameObject> EnumerateHierarchy() => HierarchyQueries.Enumerate(_rootObjects, includeInactive: true);

    public SceneSnapshot CaptureSnapshot() => SceneSnapshot.Capture(this);

    public Scene Clone(CloneIdPolicy idPolicy = CloneIdPolicy.PreserveIds) =>
        CaptureSnapshot().Restore(idPolicy, ComponentRegistry).Scene;

    public GameObject CloneSubtree(
        GameObject root,
        CloneIdPolicy idPolicy = CloneIdPolicy.GenerateNewIds,
        GameObject? parent = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (!ReferenceEquals(root.Scene, this))
            throw new InvalidOperationException("The source GameObject belongs to another scene.");
        if (parent is not null && !ReferenceEquals(parent.Scene, this))
            throw new InvalidOperationException("The clone parent belongs to another scene.");
        SceneSnapshot snapshot = SceneSnapshot.CaptureSubtree(root);
        SceneSnapshotRestoreResult result = snapshot.RestoreInto(this, idPolicy, parent);
        return result.RootObjects.Single();
    }

    public void Save(string path) => SceneSerializer.Save(this, path);

    public string ToJson() => SceneSerializer.ToJson(this);
}

public sealed class SceneHost
{
    private Scene? _activeScene;

    public Scene? ActiveScene
    {
        get => _activeScene;
        set
        {
            if (ReferenceEquals(_activeScene, value))
                return;
            Scene? previous = _activeScene;
            _activeScene = value;
            ActiveSceneChanged?.Invoke(this, new ActiveSceneChangedEventArgs(previous, value));
        }
    }

    public event EventHandler<ActiveSceneChangedEventArgs>? ActiveSceneChanged;

    public Scene RequireActiveScene() =>
        _activeScene ?? throw new InvalidOperationException("No active scene is assigned.");
}

public sealed class ActiveSceneChangedEventArgs : EventArgs
{
    public Scene? Previous { get; }

    public Scene? Current { get; }

    public ActiveSceneChangedEventArgs(Scene? previous, Scene? current)
    {
        Previous = previous;
        Current = current;
    }
}

public sealed class ComponentRegistry
{
    private static readonly object GlobalLock = new();
    private static readonly Dictionary<string, ComponentRegistration> GlobalRegistrations =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<Type, string> GlobalKeysByType = [];

    private readonly Dictionary<string, ComponentRegistration> _registrations =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Type, ComponentRegistration> _registrationsByType = [];
    private readonly Dictionary<Type, RuntimeComponentTypeMetadata> _runtimeComponentTypes = [];
    private readonly Dictionary<Type, ScriptTypeMetadata> _scriptTypes = [];

    internal bool DeferScriptInstances { get; set; }

    public IReadOnlyCollection<string> RegisteredKeys => _registrations.Keys.ToArray();

    public static void RegisterGlobal<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] TComponent>(Func<TComponent> factory, string? key = null)
        where TComponent : Component
    {
        RegisterGlobal(typeof(TComponent), () => factory(), key);
    }

    public static void RegisterGlobal([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type componentType, Func<Component> factory, string? key = null, bool overwrite = false)
    {
        ComponentRegistration registration = CreateRegistration(componentType, factory, key);
        lock (GlobalLock)
        {
            if (!overwrite)
            {
                if (GlobalRegistrations.TryGetValue(registration.Key, out ComponentRegistration? byKey)
                    && byKey.ComponentType != registration.ComponentType)
                    throw new InvalidOperationException(
                        $"Component key '{registration.Key}' is already registered for type '{byKey.ComponentType.FullName}'.");
                if (GlobalKeysByType.TryGetValue(registration.ComponentType, out string? existingKey)
                    && !existingKey.Equals(registration.Key, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(
                        $"Component type '{registration.ComponentType.FullName}' is already registered with key '{existingKey}'.");
            }
            if (GlobalRegistrations.TryGetValue(registration.Key, out ComponentRegistration? replacedKey)
                && replacedKey.ComponentType != registration.ComponentType)
                GlobalKeysByType.Remove(replacedKey.ComponentType);
            if (GlobalKeysByType.TryGetValue(registration.ComponentType, out string? replacedType)
                && !replacedType.Equals(registration.Key, StringComparison.OrdinalIgnoreCase))
                GlobalRegistrations.Remove(replacedType);
            GlobalRegistrations[registration.Key] = registration;
            GlobalKeysByType[registration.ComponentType] = registration.Key;
        }
    }

    public void Register<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] TComponent>(Func<TComponent> factory, string? key = null)
        where TComponent : Component
    {
        Register(typeof(TComponent), () => factory(), key);
    }

    public void Register([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type componentType, Func<Component> factory, string? key = null, bool overwrite = false)
    {
        ComponentRegistration registration = CreateRegistration(componentType, factory, key);
        if (!overwrite)
        {
            if (_registrations.TryGetValue(registration.Key, out ComponentRegistration? byKey)
                && byKey.ComponentType != registration.ComponentType)
                throw new InvalidOperationException(
                    $"Component key '{registration.Key}' is already registered for type '{byKey.ComponentType.FullName}'.");
            if (_registrationsByType.TryGetValue(registration.ComponentType, out ComponentRegistration? byType)
                && !byType.Key.Equals(registration.Key, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Component type '{registration.ComponentType.FullName}' is already registered with key '{byType.Key}'.");
        }
        if (_registrations.TryGetValue(registration.Key, out ComponentRegistration? replacedKey)
            && replacedKey.ComponentType != registration.ComponentType)
            _registrationsByType.Remove(replacedKey.ComponentType);
        if (_registrationsByType.TryGetValue(registration.ComponentType, out ComponentRegistration? replacedType)
            && !replacedType.Key.Equals(registration.Key, StringComparison.OrdinalIgnoreCase))
            _registrations.Remove(replacedType.Key);
        _registrations[registration.Key] = registration;
        _registrationsByType[registration.ComponentType] = registration;
    }

    internal void RegisterBuiltIns()
    {
        SceneSerializer.RegisterSupportedType(typeof(InstanceGroupInstance));
        RegisterIfMissing(typeof(Engine.Scene.Camera), () => new Engine.Scene.Camera());
        RegisterIfMissing(typeof(Engine.Scene.Light), () => new Engine.Scene.Light());
        RegisterIfMissing(typeof(NetworkIdentity), () => new NetworkIdentity());
        RegisterIfMissing(typeof(NetworkTransform), () => new NetworkTransform());
        RegisterIfMissing(typeof(NetworkRigidbody), () => new NetworkRigidbody());
        RegisterIfMissing(typeof(NetworkManager), () => new NetworkManager());
        RegisterIfMissing(typeof(TcpTransport), () => new TcpTransport());
        RegisterIfMissing(typeof(KcpTransport), () => new KcpTransport());
        RegisterIfMissing(typeof(SteamTransport), () => new SteamTransport());
        RegisterIfMissing(typeof(NetworkAnimator), () => new NetworkAnimator());
        RegisterIfMissing(typeof(NetworkVisibility), () => new NetworkVisibility());
        RegisterIfMissing(typeof(NetworkStatistics), () => new NetworkStatistics());
        RegisterIfMissing(typeof(NetworkObserver), () => new NetworkObserver());
        RegisterIfMissing(typeof(NetworkPlayerStart), () => new NetworkPlayerStart());
        RegisterIfMissing(typeof(InstanceGroupComponent), () => new InstanceGroupComponent());
        lock (GlobalLock)
        {
            foreach (ComponentRegistration registration in GlobalRegistrations.Values)
                RegisterIfMissing(registration.ComponentType, registration.Factory, registration.Key);
        }
    }

    internal void RegisterProjectScripts()
    {
        foreach (ScriptDescription script in ScriptHost.AvailableScripts)
        {
            if (script.BehaviourType is { } behaviourType)
                _scriptTypes[behaviourType] = new ScriptTypeMetadata(behaviourType);
            if (!Contains(script.Key))
                Register(script.ComponentType, () => (Component)Activator.CreateInstance(script.ComponentType)!, script.Key);
        }
    }

    public ComponentRegistry Clone()
    {
        ComponentRegistry clone = new() { DeferScriptInstances = DeferScriptInstances };
        foreach (ComponentRegistration registration in _registrations.Values)
            clone.Register(registration.ComponentType, registration.Factory, registration.Key);
        foreach (RuntimeComponentTypeMetadata runtimeType in _runtimeComponentTypes.Values)
            clone._runtimeComponentTypes[runtimeType.ComponentType] = runtimeType;
        foreach (ScriptTypeMetadata scriptType in _scriptTypes.Values)
            clone._scriptTypes[scriptType.ComponentType] = scriptType;
        return clone;
    }

    private ComponentRegistration? FindRegistration(string componentKey)
    {
        if (_registrations.TryGetValue(componentKey, out ComponentRegistration? registration))
            return registration;
        string legacyKey = componentKey.EndsWith("Component", StringComparison.Ordinal)
            ? componentKey[..^"Component".Length]
            : componentKey;
        if (_registrations.TryGetValue(legacyKey, out registration))
            return registration;
        return _registrations.Values.FirstOrDefault(candidate =>
            string.Equals(candidate.ComponentType.FullName, legacyKey, StringComparison.OrdinalIgnoreCase));
    }

    public bool Contains(string componentKey) => FindRegistration(componentKey) is not null;

    internal void RegisterRuntimeComponentType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type componentType)
    {
        _runtimeComponentTypes.TryAdd(componentType, new RuntimeComponentTypeMetadata(componentType));
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
    internal Type GetRegisteredComponentType(Component component)
    {
#if ENGINE_NATIVE_AOT
        return GetRegisteredComponentTypeOrThrow(component);
#else
        return _registrationsByType.TryGetValue(component.GetType(), out ComponentRegistration? registration)
            ? registration.ComponentType
            : _runtimeComponentTypes.TryGetValue(component.GetType(), out RuntimeComponentTypeMetadata? metadata)
                ? metadata.ComponentType
                : component.GetType();
#endif
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
    internal Type GetRegisteredComponentTypeOrThrow(Component component)
    {
        if (_registrationsByType.TryGetValue(component.GetType(), out ComponentRegistration? registration))
            return registration.ComponentType;
        if (_runtimeComponentTypes.TryGetValue(component.GetType(), out RuntimeComponentTypeMetadata? metadata))
            return metadata.ComponentType;
        throw new InvalidOperationException(
            $"Component type '{component.GetType().FullName}' is not registered in the scene component registry.");
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
    internal Type GetRegisteredType(Type type) =>
        _registrationsByType.TryGetValue(type, out ComponentRegistration? registration)
            ? registration.ComponentType
            : _scriptTypes.TryGetValue(type, out ScriptTypeMetadata? scriptType)
                ? scriptType.ComponentType
                : throw new InvalidOperationException($"Type '{type.FullName}' is not registered in the scene component registry.");

    public string? GetKey(Type componentType) =>
        _registrationsByType.TryGetValue(componentType, out ComponentRegistration? registration)
            ? registration.Key
            : null;

    public Type? GetRegisteredType(string componentKey) => FindRegistration(componentKey)?.ComponentType;

    public Component? Create(string componentKey) => FindRegistration(componentKey)?.Factory();

    public Component? Create(Type componentType) =>
        _registrationsByType.TryGetValue(componentType, out ComponentRegistration? registration)
            ? registration.Factory()
            : null;

    public Component? Create(string componentKey, GameObject owner)
    {
        Component? component = Create(componentKey);
        if (component is null)
            return null;
        owner.AddComponent(component);
        return component;
    }

    public Component? Create(Type componentType, GameObject owner)
    {
        Component? component = Create(componentType);
        if (component is null)
            return null;
        owner.AddComponent(component);
        return component;
    }

    internal Component? CreateForRestore(string componentKey, GameObject owner)
    {
        Component? component = Create(componentKey);
        if (component is null)
            return null;
        owner.AttachComponentForRestore(component);
        return component;
    }

    internal Component CreateAndAttach(Type type, GameObject owner) =>
        Create(type, owner)
        ?? throw new InvalidOperationException($"Component type '{type.Name}' is not registered in the scene component registry.");

    public static string GetComponentKey(Type type) =>
        type.Name.EndsWith("Component", StringComparison.Ordinal)
            ? type.Name[..^"Component".Length]
            : type.Name;

    private void RegisterIfMissing([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type componentType, Func<Component> factory, string? key = null)
    {
        string resolvedKey = key ?? GetComponentKey(componentType);
        if (_registrationsByType.TryGetValue(componentType, out ComponentRegistration? existingType))
        {
            if (!existingType.Key.Equals(resolvedKey, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Component type '{componentType.FullName}' is already registered with key '{existingType.Key}'.");
            return;
        }
        Register(componentType, factory, resolvedKey);
    }

    private static ComponentRegistration CreateRegistration(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type componentType,
        Func<Component> factory,
        string? key)
    {
        ArgumentNullException.ThrowIfNull(componentType);
        ArgumentNullException.ThrowIfNull(factory);
        if (!componentType.IsSubclassOf(typeof(Component)) || componentType.IsAbstract)
            throw new ArgumentException($"Type '{componentType.FullName}' must be a concrete Component.", nameof(componentType));
        string resolvedKey = key ?? GetComponentKey(componentType);
        if (string.IsNullOrWhiteSpace(resolvedKey))
            throw new ArgumentException("Component keys cannot be empty.", nameof(key));
        return new ComponentRegistration(resolvedKey, componentType, factory);
    }

    private sealed record RuntimeComponentTypeMetadata(
        [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
        [param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type ComponentType);

    private sealed record ScriptTypeMetadata(
        [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
        [param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type ComponentType);

    private sealed record ComponentRegistration(
        string Key,
        [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)]
        [param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.Interfaces)] Type ComponentType,
        Func<Component> Factory);
}
