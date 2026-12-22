namespace Engine.Scripting;

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using BodyHandle = RecursiveAI.OnePhysics.Physics3D.Body;
using ConstraintHandle = RecursiveAI.OnePhysics.Physics3D.Joint;
using Engine.Mathematics;
using Engine.Core;
using Engine.Platform;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;

public sealed class ScriptingModule : IUpdatableModule, IFixedUpdateModule, IDisposable
{
    public const string LogCategory = "Scripting";

    private const double ReloadDebounceSeconds = 0.4;
    private const int ScriptProfileIntervalSeconds = 10;
    private static readonly ConditionalWeakTable<Assembly, IReadOnlyList<ScriptTypeRegistration>> GeneratedScripts = new();

    private readonly record struct ScriptProfileKey(Type BehaviourType, string Method);

    private sealed class ScriptProfileStats
    {
        public long ElapsedTicks;
        public int Calls;
    }

    private string _scriptsRoot;
    private string? _projectRoot;
    private readonly List<SceneModel> _scenes = [];
    private readonly HashSet<Script> _newInstances = [];
    private readonly List<SceneModel> _playingScenes = [];
    private readonly List<(Script Component, ScriptBehaviour Behaviour)> _activeInstances = [];
    private readonly HashSet<ScriptBehaviour> _started = [];
    private readonly List<ScriptJoint> _joints = [];
    private readonly List<GameObject> _pendingDestroy = [];
    private ScriptCompilationResult? _current;
    private ScriptLoadContext? _retiredContext;
    private ILogger? _log;
    private FileSystemWatcher? _watcher;
    private DateTime? _reloadQueuedAt;
    private FrameTime _lastFrameTime;
    private bool _paused;
    private bool _stepRequested;
    private bool _lastCompileSuccessful;
    private IReadOnlyList<string> _lastErrors = [];
    private DateTime _lastCompileTime = DateTime.MinValue;
    private readonly Dictionary<ScriptProfileKey, ScriptProfileStats>? _scriptProfile;
    private long _scriptProfileNextReport;

    public string Name => "Scripting";

    public string ScriptsRoot => _scriptsRoot;

    public string ProjectRoot => _projectRoot ?? _scriptsRoot;

    private Engine.Physics.PhysicsModule? _physics;
    private Engine.Rendering.RendererModule? _renderer;
    private RendererQualityBackend? _qualityBackend;
    private bool _initialized;

    public Engine.Physics.PhysicsModule? Physics
    {
        get => _physics;
        set
        {
            if (ReferenceEquals(_physics, value))
                return;
            if (_physics is not null && _physics.ReplayScripts == ReplayFixedUpdate)
                _physics.ReplayScripts = null;
            _physics = value;
            if (_initialized && _physics is not null)
                _physics.ReplayScripts = ReplayFixedUpdate;
        }
    }

    public Engine.Rendering.RendererModule? Renderer
    {
        get => _renderer;
        set
        {
            _renderer = value;
            ConfigureScriptQuality();
        }
    }

    public bool AlwaysPlay { get; set; }

    public Action<int>? ScriptQuitRequested { get; set; }

    public Action<Engine.Rendering.VirtualizedGeometrySettings>? GeometrySettingsChanged { get; set; }

    public Action<Engine.RHI.TemporalSettings>? TemporalSettingsChanged { get; set; }

    public string? AssetsRoot { get; set; }

    public bool PrecompiledScripts { get; set; }

    public bool IsPaused => _paused;

    public bool HasScripts => _current is { Success: true } && _current.Scripts.Count > 0;

    public IReadOnlyList<ScriptTypeRegistration> Scripts =>
        _current is { Success: true } ? _current.Scripts : [];

    public bool LastCompileSuccessful => _lastCompileSuccessful;

    public IReadOnlyList<string> LastErrors => _lastErrors;

    public DateTime LastCompileTime => _lastCompileTime;

    public FrameTime LastFrameTime => _lastFrameTime;

    public event Action? ScriptsReloaded;

    public ScriptingModule(string scriptsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptsRoot);
        _scriptsRoot = Path.GetFullPath(scriptsRoot);
        _projectRoot = Path.GetFileName(_scriptsRoot).Equals("Scripts", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(_scriptsRoot) ?? _scriptsRoot : _scriptsRoot;
        if (Environment.GetEnvironmentVariable("ENGINE_SCRIPT_PROFILE") == "1")
        {
            _scriptProfile = [];
            _scriptProfileNextReport = System.Diagnostics.Stopwatch.GetTimestamp()
                + System.Diagnostics.Stopwatch.Frequency * ScriptProfileIntervalSeconds;
        }
    }

    public static ScriptingModule ForProjectRoot(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        string root = Path.GetFullPath(projectRoot);
        ScriptingModule module = new(root);
        module._projectRoot = root;
        return module;
    }

    public void Initialize(IEngineContext context)
    {
        _log = context.Logging.CreateLogger(LogCategory);
        Time.Clock = context.Clock;
        _initialized = true;
        if (_physics is not null)
            _physics.ReplayScripts = ReplayFixedUpdate;
        Screen.RenderSizeProvider = () => _renderer is { } renderer
            ? AlwaysPlay ? renderer.RenderExtent : renderer.GameRenderExtent
            : default;
        Application.Playing = () => _playingScenes.Count > 0;
        Application.Editor = () => !AlwaysPlay;
        Application.ProjectPath = () => AssetsRoot;
        if (string.IsNullOrWhiteSpace(Application.GameName) && !string.IsNullOrWhiteSpace(AssetsRoot))
            Application.GameName = Path.GetFileName(Path.TrimEndingDirectorySeparator(AssetsRoot));
        Application.QuitRequested = code => context.Dispatcher.Post(() =>
        {
            if (ScriptQuitRequested is { } quit)
                quit(code);
            else
                context.RequestExit(code);
        });
        Log.Sink = (severity, message) =>
        {
            switch (severity)
            {
                case "Warning":
                    _log?.Warning(message);
                    break;
                case "Error":
                    _log?.Error(message);
                    break;
                default:
                    _log?.Information(message);
                    break;
            }
        };
        try
        {
            Input.Window = context.Services.Resolve<IWindow>();
        }
        catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException)
        {
            Input.Window = null;
        }
        ScriptHost.InstanceFactory = CreateInstance;
        ScriptHost.InstanceAttached = QueueNewInstance;
        ScriptHost.InstanceReleaser = ReleaseInstance;
        ScriptHost.ScriptsProvider = ListScripts;
        ConfigureScriptPhysics();
        ConfigureScriptQuality();
        if (!Engine.Rendering.FrameBenchmark.Enabled)
            Quality.LoadPreferences();
        else if (Environment.GetEnvironmentVariable("ENGINE_BENCH_SAVED") == "1")
            Quality.LoadPreferences(includeTemporal: false);
        Recompile();
        StartWatcher();
    }

    public void AttachScene(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (!_scenes.Contains(scene))
            _scenes.Add(scene);
        RegisterInto(scene.ComponentRegistry);
        PrepareInstances(scene);
    }

    private static Script[] PrepareInstances(SceneModel scene)
    {
        Script[] scripts = scene.AllComponents.OfType<Script>().Where(script => !string.IsNullOrWhiteSpace(script.Script)).ToArray();
        foreach (Script script in scripts)
            script.EnsureInstance();
        foreach (Script script in scripts)
            script.ApplyPending();
        return scripts;
    }

    public void DetachScene(SceneModel scene)
    {
        if (_playingScenes.Contains(scene))
            EndPlay(scene);
        _scenes.Remove(scene);
    }

    public void BeginPlay(SceneModel scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (_playingScenes.Contains(scene))
            return;
        _playingScenes.Add(scene);
        if (!_scenes.Contains(scene))
            _scenes.Add(scene);
        RegisterInto(scene.ComponentRegistry);
        int started = 0;
        foreach (Script component in PrepareInstances(scene))
        {
            if (component.Instance is not ScriptBehaviour behaviour)
                continue;
            if (_activeInstances.Any(entry => ReferenceEquals(entry.Component, component)))
                continue;
            _activeInstances.Add((component, behaviour));
            started++;
            SafeRun(component, behaviour, behaviour.OnEnable);
        }
    }

    public void EndPlay(SceneModel scene)
    {
        if (!_playingScenes.Remove(scene))
            return;
        foreach (Script component in scene.AllComponents.OfType<Script>().ToArray())
        {
            if (component.Instance is ScriptBehaviour behaviour)
            {
                SafeRun(component, behaviour, behaviour.OnDisable);
                SafeRun(component, behaviour, behaviour.OnDestroy);
                _started.Remove(behaviour);
            }
            component.Instance = null;
            _activeInstances.RemoveAll(entry => ReferenceEquals(entry.Component, component));
        }
        ClearJoints();
    }

    public void Pause() => _paused = true;

    public void Resume() => _paused = false;

    public void Step()
    {
        if (_playingScenes.Count == 0)
            return;
        _paused = true;
        _stepRequested = true;
    }

    public void Recompile()
    {
        ScriptCompilationResult result = PrecompiledScripts ? LoadPrecompiledScripts() : new ScriptCompiler().Compile(ProjectRoot);
        _lastCompileTime = DateTime.Now;
        _lastErrors = result.Errors;
        _lastCompileSuccessful = result.Success;
        if (!result.Success)
        {
            foreach (string error in result.Errors)
                _log?.Error(error);
            return;
        }
        foreach (string error in result.Errors)
            _log?.Warning(error);

        ScriptCompilationResult? previous = _current;
        _current = result;
        foreach (SceneModel scene in _scenes)
            RegisterInto(scene.ComponentRegistry);
        foreach (SceneModel scene in _scenes)
            SwapSceneInstances(scene);
        if (previous is not null)
            RetireLoadContext(previous);
        _log?.Information($"Scripts compiled: {result.Scripts.Count} script(s)");
        ScriptsReloaded?.Invoke();
    }

    public static ScriptTypeRegistration CreateRegistration<
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.Interfaces)] TComponent,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.Interfaces)] TBehaviour>(
        string key, Func<TComponent> createComponent, Func<TBehaviour> createBehaviour)
        where TComponent : Script where TBehaviour : ScriptBehaviour =>
        new(key, typeof(TComponent).Name, typeof(TComponent), typeof(TBehaviour), createComponent, createBehaviour,
            ScriptCompiler.InspectorCategory(typeof(TBehaviour)), ScriptCompiler.InspectorCategoryOrder(typeof(TBehaviour)),
            typeof(TBehaviour).GetMethod(nameof(ScriptBehaviour.OnFixedUpdate))?.DeclaringType == typeof(ScriptBehaviour));

    public static void RegisterGeneratedScripts(Assembly assembly, IReadOnlyList<ScriptTypeRegistration> scripts) =>
        GeneratedScripts.Add(assembly, scripts);

    internal static IReadOnlyList<ScriptTypeRegistration> GetGeneratedScripts(Assembly assembly)
    {
        if (RuntimeFeature.IsDynamicCodeSupported)
            RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);
        return GeneratedScripts.TryGetValue(assembly, out var scripts) ? scripts : Array.Empty<ScriptTypeRegistration>();
    }

    private static ScriptCompilationResult LoadPrecompiledScripts()
    {
        try
        {
            var registrations = new Dictionary<string, ScriptTypeRegistration>(StringComparer.OrdinalIgnoreCase);
            List<string> errors = [];
            var builtIns = new ComponentRegistry();
            builtIns.RegisterBuiltIns();
            foreach (Assembly assembly in GetPrecompiledAssemblies())
            foreach (ScriptTypeRegistration script in GetGeneratedScripts(assembly))
            {
                if (registrations.TryGetValue(script.Key, out var first))
                    errors.Add($"Duplicate script component key '{script.Key}' for '{first.BehaviourType.FullName}' and '{script.BehaviourType.FullName}'.");
                else if (builtIns.GetRegisteredType(script.Key) is { } builtIn)
                    errors.Add($"Script component key '{script.Key}' for '{script.BehaviourType.FullName}' conflicts with component '{builtIn.FullName}'.");
                else
                    registrations.Add(script.Key, script);
            }
            return new ScriptCompilationResult { Success = errors.Count == 0, Errors = errors, Scripts = registrations.Values.ToArray() };
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException or TypeLoadException or TypeInitializationException)
        {
            return new ScriptCompilationResult { Errors = [$"Failed to load precompiled scripts: {exception.GetBaseException().Message}"] };
        }
    }

    private static IEnumerable<Assembly> GetPrecompiledAssemblies()
    {
        if (Assembly.GetEntryAssembly() is { } entryAssembly)
            yield return entryAssembly;
        if (!RuntimeFeature.IsDynamicCodeSupported)
            yield break;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            if (assembly.GetName().Name == ScriptCompiler.ScriptAssemblyName && AssemblyLoadContext.GetLoadContext(assembly) is ScriptLoadContext { IsPackaged: true })
                yield return assembly;
    }

    public ProjectChange PrepareProject(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        string root = Path.GetFullPath(projectRoot);
        ScriptCompilationResult result = PrecompiledScripts ? LoadPrecompiledScripts() : new ScriptCompiler().Compile(root);
        if (!result.Success)
            throw new InvalidOperationException($"Project scripts failed to compile: {string.Join(Environment.NewLine, result.Errors)}");
        return new ProjectChange(this, root, root, result);
    }

    public sealed class ProjectChange : IDisposable
    {
        private readonly ScriptingModule _owner;
        private readonly string _root;
        private readonly string _scriptsRoot;
        private readonly ScriptCompilationResult _compilation;
        private ScriptCompilationResult? _previousCompilation;
        private string? _previousAssetsRoot;
        private string? _previousScriptsRoot;
        private string? _previousProjectRoot;
        private bool _committed;
        private bool _finished;

        internal ProjectChange(ScriptingModule owner, string root, string scriptsRoot, ScriptCompilationResult compilation)
        {
            _owner = owner;
            _root = root;
            _scriptsRoot = scriptsRoot;
            _compilation = compilation;
        }

        public SceneModel LoadScene(string? scenePath)
        {
            ObjectDisposedException.ThrowIf(_finished, this);
            var registry = new ComponentRegistry { DeferScriptInstances = true };
            registry.RegisterBuiltIns();
            foreach (ScriptTypeRegistration script in _compilation.Scripts)
                registry.Register(script.ComponentType, script.CreateComponent, script.Key);
            SceneModel scene = scenePath is null ? new SceneModel("Untitled", registry) : SceneManager.Load(scenePath, registry);
            Script[] scripts = scene.AllComponents.OfType<Script>().ToArray();
            foreach (Script script in scripts)
                script.Instance = CreateInstance(_compilation, script);
            foreach (Script script in scripts)
                script.ApplyPending();
            scene.ComponentRegistry.DeferScriptInstances = false;
            return scene;
        }

        public void Commit()
        {
            if (_committed || _finished)
                throw new InvalidOperationException("The script project change is not pending.");
            if (_owner._playingScenes.Count > 0)
                throw new InvalidOperationException("Stop play mode before switching projects.");
            _previousCompilation = _owner._current;
            _previousAssetsRoot = _owner.AssetsRoot;
            _previousScriptsRoot = _owner._scriptsRoot;
            _previousProjectRoot = _owner._projectRoot;
            _owner._current = _compilation;
            _owner.AssetsRoot = _root;
            _owner._scriptsRoot = _scriptsRoot;
            _owner._projectRoot = _root;
            _committed = true;
        }

        public void Rollback()
        {
            if (!_committed || _finished)
                return;
            _owner._current = _previousCompilation;
            _owner.AssetsRoot = _previousAssetsRoot;
            _owner._scriptsRoot = _previousScriptsRoot!;
            _owner._projectRoot = _previousProjectRoot;
            _committed = false;
        }

        public void FinalizeChange()
        {
            if (!_committed || _finished)
                throw new InvalidOperationException("The script project change has not been committed.");
            _finished = true;
            _owner._lastCompileTime = DateTime.Now;
            _owner._lastErrors = _compilation.Errors;
            _owner._lastCompileSuccessful = true;
            _owner.StopWatcher();
            _owner._reloadQueuedAt = null;
            _owner.StartWatcher();
            if (_previousCompilation is not null)
                _owner.RetireLoadContext(_previousCompilation);
            foreach (string warning in _compilation.Errors)
                _owner._log?.Warning(warning);
            _owner._log?.Information($"Scripts compiled: {_compilation.Scripts.Count} script(s)");
            _owner.ScriptsReloaded?.Invoke();
        }

        public void Dispose()
        {
            if (_finished)
                return;
            Rollback();
            _finished = true;
            _compilation.LoadContext?.Unload();
        }
    }

    public void SetScriptsRoot(string scriptsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptsRoot);
        string full = Path.GetFullPath(scriptsRoot);
        if (full.Equals(_scriptsRoot, StringComparison.OrdinalIgnoreCase))
            return;
        StopWatcher();
        _reloadQueuedAt = null;
        _scriptsRoot = full;
        _projectRoot = full;
        foreach (SceneModel scene in _playingScenes.ToArray())
            EndPlay(scene);
        Recompile();
        StartWatcher();
    }

    private void RetireLoadContext(ScriptCompilationResult previous)
    {
        if (_retiredContext is not null)
            return;
        _retiredContext = previous.LoadContext;
        previous.LoadContext?.Unload();
        _retiredContext = null;
    }

    private void RegisterInto(ComponentRegistry registry)
    {
        if (_current is not { Success: true } compilation)
            return;
        foreach (ScriptTypeRegistration registration in compilation.Scripts)
        {
            try
            {
                registry.Register(registration.ComponentType, registration.CreateComponent, registration.Key, overwrite: true);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private void SwapSceneInstances(SceneModel scene)
    {
        bool playing = _playingScenes.Contains(scene);
        Script[] scripts = scene.AllComponents.OfType<Script>().Where(script => !string.IsNullOrWhiteSpace(script.Script)).ToArray();
        HashSet<Script> ticking = playing ? _activeInstances.Select(entry => entry.Component).ToHashSet() : [];
        foreach (Script script in scripts)
        {
            if (script.Instance is null)
                continue;
            var values = SceneSerializer.CaptureProperties(script, out var kinds);
            SceneSerializer.StageScriptProperties(script, values, kinds);
        }
        foreach (Script script in scripts)
            ScriptHost.DetachInstance(script);
        foreach (Script script in scripts)
            script.EnsureInstance();
        foreach (Script script in scripts)
            script.ApplyPending();
        foreach (Script component in scripts)
        {
            if (!ticking.Contains(component) || component.Instance is not ScriptBehaviour behaviour)
                continue;
            _activeInstances.Add((component, behaviour));
            SafeRun(component, behaviour, behaviour.OnEnable);
        }
    }

    private void ConfigureScriptPhysics()
    {
        Engine.Scripting.Physics.LinearVelocityGetter = gameObject => WithBody(gameObject, (world, handle) => world.GetBodyLinearVelocity(handle), Vector3.Zero);
        Engine.Scripting.Physics.LinearVelocitySetter = (gameObject, velocity) => WithBodyVoid(gameObject, (world, handle) => world.SetBodyVelocity(handle, velocity));
        Engine.Scripting.Physics.AngularVelocityGetter = gameObject => WithBody(gameObject, (world, handle) => world.GetBodyAngularVelocity(handle), Vector3.Zero);
        Engine.Scripting.Physics.AngularVelocitySetter = (gameObject, velocity) => WithBodyVoid(gameObject, (world, handle) => world.SetBodyVelocity(handle, world.GetBodyLinearVelocity(handle), velocity));
        Engine.Scripting.Physics.ImpulseApplier = (gameObject, impulse) => WithBodyVoid(gameObject, (world, handle) => world.ApplyImpulse(handle, impulse));
        Engine.Scripting.Physics.ImpulseAtPointApplier = (gameObject, impulse, point) => WithBodyVoid(gameObject, (world, handle) => world.ApplyImpulseAtPoint(handle, impulse, point));
        Engine.Scripting.Physics.AngularImpulseApplier = (gameObject, impulse) => WithBodyVoid(gameObject, (world, handle) => world.ApplyAngularImpulse(handle, impulse));
        Engine.Scripting.Physics.MassGetter = gameObject => WithBody(gameObject, (world, handle) => world.GetBodyMass(handle), 0f);
        Engine.Scripting.Physics.Waker = gameObject => WithBodyVoid(gameObject, (world, handle) => world.SetBodyAwake(handle, true));
        Engine.Scripting.Physics.Sleeper = gameObject => WithBodyVoid(gameObject, (world, handle) => world.SetBodyAwake(handle, false));
        Engine.Scripting.Physics.SleepingChecker = gameObject => WithBody(gameObject, (world, handle) => !world.IsBodyAwake(handle), false);
        Engine.Scripting.Physics.BodyChecker = gameObject => _physics is not null && _physics.TryGetBodyHandle(gameObject, out _, synchronize: false);
        Engine.Scripting.Physics.GroundedChecker = (gameObject, distance) =>
        {
            Engine.Scene.ScriptRayHit? hit = RayCastInternal(gameObject.Transform.Position, Vector3.Down, distance, gameObject);
            return hit is not null;
        };
        Engine.Scripting.Physics.RayCaster = (origin, direction, maximumDistance, ignore) => RayCastInternal(origin, direction, maximumDistance, ignore);
        Engine.Scripting.Physics.SphereCaster = (origin, direction, maximumDistance, radius, ignore) =>
        {
            if (_physics is null)
                return null;
            BodyHandle? ignored = SynchronizeQuery(_physics, ignore);
            return _physics.World.SweepSphere(origin, direction, maximumDistance, radius, out Engine.Physics.PhysicsSweepHit hit, ignored)
                ? new Engine.Scene.ScriptRayHit(hit.Position, hit.Normal, hit.Distance)
                : null;
        };
        Engine.Scripting.Physics.InterpolatedPoseGetter = gameObject =>
            _physics is not null && _physics.TryGetRenderPose(gameObject, out Vector3 position, out Quaternion rotation)
                ? (position, rotation)
                : (gameObject.Transform.Position, gameObject.Transform.Rotation);
        Engine.Scripting.Physics.BallJointCreator = (a, b, anchorA, anchorB) => WithBodies(a, b, (world, handleA, handleB) => new ScriptJoint(world.AddBallJoint(Endpoint(handleA), Endpoint(handleB), anchorA, anchorB).Cast<object>().ToArray()));
        Engine.Scripting.Physics.HingeJointCreator = (a, b, anchor, axis) => WithBodies(a, b, (world, handleA, handleB) => new ScriptJoint(world.AddHingeJoint(Endpoint(handleA), Endpoint(handleB), anchor, anchor, axis).Cast<object>().ToArray()));
        Engine.Scripting.Physics.WeldJointCreator = (a, b) => WithBodies(a, b, (world, handleA, handleB) => new ScriptJoint(world.AddFixedJoint(Endpoint(handleA), Endpoint(handleB)).Cast<object>().ToArray()));
        Engine.Scripting.Physics.DistanceJointCreator = (a, b, minimum, maximum) => WithBodies(a, b, (world, handleA, handleB) => new ScriptJoint(world.AddLinearLimit(Endpoint(handleA), Endpoint(handleB), (b.Transform.Position - a.Transform.Position).Normalized, a.Transform.Position, a.Transform.Position, minimum, maximum).Cast<object>().ToArray()));
        Engine.Scripting.Physics.JointDestroyer = DestroyJointInternal;
        ConfigureScriptScene();
    }

    private static BodyHandle Endpoint(BodyHandle handle) => handle;

    private void ConfigureScriptQuality()
    {
        if (_renderer is null)
        {
            if (_qualityBackend is not null && ReferenceEquals(Quality.Backend, _qualityBackend))
                Quality.Backend = null;
            _qualityBackend = null;
            return;
        }
        _qualityBackend = new RendererQualityBackend(_renderer, settings => GeometrySettingsChanged?.Invoke(settings),
            settings => TemporalSettingsChanged?.Invoke(settings));
        Quality.Backend = _qualityBackend;
    }

    private void ConfigureScriptScene()
    {
        Scene.ActiveSceneProvider = () => _playingScenes.LastOrDefault() ?? _scenes.LastOrDefault();
        Scene.Finder = name =>
        {
            SceneModel? active = Scene.ActiveScene;
            if (active?.Find(name) is { } result)
                return result;
            foreach (SceneModel scene in _scenes)
                if (!ReferenceEquals(scene, active) && scene.Find(name) is { } match)
                    return match;
            return null;
        };
        Scene.Destroyer = gameObject =>
        {
            if (gameObject is not null && !_pendingDestroy.Contains(gameObject))
                _pendingDestroy.Add(gameObject);
        };
        Scene.PrefabSpawner = SpawnPrefab;
    }

    private GameObject? SpawnPrefab(GameObject context, AssetReference prefab, Vector3? position, Quaternion? rotation)
    {
        if (string.IsNullOrWhiteSpace(AssetsRoot) || prefab.IsEmpty || context is null)
            return null;
        try
        {
            PrefabAsset asset = PrefabAsset.Load(Path.GetFullPath(Path.Combine(AssetsRoot, prefab.Key)), prefab.Key);
            GameObject created = asset.Instantiate(context.Scene, null);
            if (position is { } spawnPosition)
                created.Transform.Position = spawnPosition;
            if (rotation is { } spawnRotation)
                created.Transform.Rotation = spawnRotation;
            return created;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            _log?.Warning($"Failed to spawn prefab '{prefab.Key}': {exception.Message}");
            return null;
        }
    }

    private ScriptJoint? WithBodies(GameObject a, GameObject b, Func<Engine.Physics.PhysicsWorld, BodyHandle, BodyHandle, ScriptJoint> create)
    {
        if (_physics is null
            || !_physics.TryGetBodyHandle(a, out BodyHandle handleA)
            || !_physics.TryGetBodyHandle(b, out BodyHandle handleB))
            return null;
        try
        {
            ScriptJoint joint = create(_physics.World, handleA, handleB);
            _joints.Add(joint);
            return joint;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private void DestroyJointInternal(ScriptJoint joint)
    {
        if (!joint.IsValid)
            return;
        if (_physics is not null)
        {
            foreach (object constraint in joint.Constraint)
            {
                try
                {
                    _physics.World.RemoveJoint((ConstraintHandle)constraint);
                }
                catch (Exception exception) when (exception is InvalidOperationException or ArgumentOutOfRangeException or KeyNotFoundException)
                {
                }
            }
        }
        _joints.Remove(joint);
        joint.Invalidate();
    }

    private void ClearJoints()
    {
        foreach (ScriptJoint joint in _joints.ToArray())
            DestroyJointInternal(joint);
        _joints.Clear();
        _pendingDestroy.Clear();
    }

    private void ProcessDestroyed()
    {
        while (_pendingDestroy.Count > 0)
        {
            GameObject gameObject = _pendingDestroy[^1];
            _pendingDestroy.RemoveAt(_pendingDestroy.Count - 1);
            try
            {
                gameObject.Scene.Remove(gameObject);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private static BodyHandle? SynchronizeQuery(Engine.Physics.PhysicsModule physics, GameObject? ignore)
    {
        if (ignore is not null)
            return physics.TryGetBodyHandle(ignore, out BodyHandle handle) ? handle : null;
        physics.Synchronize();
        return null;
    }

    private Engine.Scene.ScriptRayHit? RayCastInternal(Vector3 origin, Vector3 direction, float maximumDistance, GameObject? ignore)
    {
        if (_physics is null)
            return null;
        BodyHandle? ignored = SynchronizeQuery(_physics, ignore);
        try
        {
            return _physics.World.RayCast(origin, direction, maximumDistance, out Engine.Physics.PhysicsRayHit hit, ignored)
                ? new Engine.Scene.ScriptRayHit(origin + direction * hit.Distance, hit.Normal, hit.Distance)
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private T WithBody<T>(GameObject gameObject, Func<Engine.Physics.PhysicsWorld, BodyHandle, T> action, T fallback)
    {
        if (_physics is null || !_physics.TryGetBodyHandle(gameObject, out BodyHandle handle, synchronize: false))
            return fallback;
        try
        {
            return action(_physics.World, handle);
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
    }

    private void WithBodyVoid(GameObject gameObject, Action<Engine.Physics.PhysicsWorld, BodyHandle> action)
    {
        if (_physics is null || !_physics.TryGetBodyHandle(gameObject, out BodyHandle handle))
            return;
        try
        {
            action(_physics.World, handle);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private IReadOnlyList<ScriptDescription> ListScripts() =>
        _current is not { Success: true } compilation
            ? []
            : [.. compilation.Scripts.Select(script => new ScriptDescription(script.Key, script.DisplayName, script.ComponentType, script.Category, script.CategoryOrder, script.BehaviourType))];

    private object? CreateInstance(Script component) => CreateInstance(_current, component);

    private static object? CreateInstance(ScriptCompilationResult? compilation, Script component)
    {
        if (compilation is not { Success: true })
            return null;
        ScriptTypeRegistration? registration = compilation.Scripts.FirstOrDefault(script =>
            script.Key.Equals(component.Script, StringComparison.OrdinalIgnoreCase));
        if (registration is null)
            return null;
        ScriptBehaviour behaviour = registration.CreateBehaviour();
        behaviour.Component = component;
        return behaviour;
    }

    private void QueueNewInstance(Script component)
    {
        if (_playingScenes.Contains(component.Scene))
            _newInstances.Add(component);
    }

    private void ActivateNewInstances()
    {
        if (_newInstances.Count == 0)
            return;
        var pending = _newInstances.ToArray();
        _newInstances.Clear();
        foreach (var component in pending)
        {
            if (component.Owner is null || !_playingScenes.Contains(component.Scene)
                || component.Instance is not ScriptBehaviour behaviour
                || _activeInstances.Any(entry => ReferenceEquals(entry.Component, component)))
                continue;
            component.ApplyPending();
            _activeInstances.Add((component, behaviour));
            SafeRun(component, behaviour, behaviour.OnEnable);
        }
    }

    private void ReleaseInstance(Script component, object instance)
    {
        _newInstances.Remove(component);
        if (instance is not ScriptBehaviour behaviour)
            return;
        if (_playingScenes.Contains(component.Scene))
        {
            SafeRun(component, behaviour, behaviour.OnDisable);
            SafeRun(component, behaviour, behaviour.OnDestroy);
            _activeInstances.RemoveAll(entry => ReferenceEquals(entry.Component, component));
        }
        _started.Remove(behaviour);
    }

    public void Update(in FrameTime frameTime)
    {
        _lastFrameTime = frameTime;
        PumpReload();
        if (AlwaysPlay)
            SyncAlwaysPlayScenes();
        if (_stepRequested)
        {
            _stepRequested = false;
            RunUpdateTick(_lastFrameTime);
            RunFixedTick(_lastFrameTime);
            return;
        }
        if (_paused)
            return;
        RunUpdateTick(frameTime);
    }

    public void FixedUpdate(in FrameTime frameTime)
    {
        if (_paused)
            return;
        RunFixedTick(frameTime);
    }

    private void RunUpdateTick(in FrameTime frameTime)
    {
        ActivateNewInstances();
        Time.DeltaTime = frameTime.DeltaTime;
        Time.UnscaledDeltaTime = frameTime.UnscaledDeltaTime;
        Time.TotalTime = frameTime.TotalTime;
        for (int index = 0; index < _activeInstances.Count; index++)
        {
            (Script component, ScriptBehaviour behaviour) = _activeInstances[index];
            if (!behaviour.IsActive)
                continue;
            if (_started.Add(behaviour))
                SafeRun(component, behaviour, behaviour.OnStart);
            RunProfiledCallback(component, behaviour, behaviour.OnUpdate, nameof(ScriptBehaviour.OnUpdate));
        }
        ProcessDestroyed();
        ReportScriptProfileIfDue();
    }

    private static int _fixedOperation;

    private readonly struct FixedOperation : IDisposable
    {
        public FixedOperation()
        {
            if (Interlocked.CompareExchange(ref _fixedOperation, 1, 0) != 0)
                throw new InvalidOperationException("Concurrent or nested script steps are not supported.");
        }

        public void Dispose() => Volatile.Write(ref _fixedOperation, 0);
    }

    private void RunFixedTick(in FrameTime frameTime)
    {
        using var operation = new FixedOperation();
        ActivateNewInstances();
        Time.FixedTick = _physics?.PredictedTick ?? frameTime.FixedTick;
        Time.DeltaTime = frameTime.FixedDeltaTime;
        Time.FixedDeltaTime = frameTime.FixedDeltaTime;
        Time.UnscaledDeltaTime = frameTime.FixedDeltaTime;
        Time.TotalTime = frameTime.TotalTime;
        for (int index = 0; index < _activeInstances.Count; index++)
        {
            (Script component, ScriptBehaviour behaviour) = _activeInstances[index];
            if (!behaviour.IsActive)
                continue;
            if (_started.Add(behaviour))
                SafeRun(component, behaviour, behaviour.OnStart);
            RunProfiledCallback(component, behaviour, behaviour.OnFixedUpdate, nameof(ScriptBehaviour.OnFixedUpdate));
        }
        ProcessDestroyed();
        ReportScriptProfileIfDue();
    }

    private void ReplayFixedUpdate(SceneModel scene, FrameTime frameTime, Action? applyInputs)
    {
        using var operation = new FixedOperation();
        if (Time.IsReplaying)
            throw new InvalidOperationException("Nested script replay is not supported.");
        if (!_playingScenes.Contains(scene) || _newInstances.Any(component => ReferenceEquals(component.Owner?.Scene, scene)))
            throw new InvalidOperationException("The scene is not ready for fixed-step replay.");
        var scripts = _activeInstances.Where(entry => ReferenceEquals(entry.Component.Owner?.Scene, scene) && entry.Behaviour.IsActive).ToArray();
        var components = ScriptSet().ToArray();
        IEnumerable<(Script, object?, bool)> ScriptSet() => scene.AllComponents.OfType<Script>()
            .Select(script => (script, script.Instance, script.IsActiveInHierarchy));
        foreach (var (component, behaviour) in scripts)
        {
            bool usesBaseFixedUpdate = _current?.Scripts.Any(registration =>
                registration.BehaviourType == behaviour.GetType() && registration.SupportsFixedUpdateReplay) == true;
            if (!usesBaseFixedUpdate && behaviour is not IReplayableFixedScript)
                throw new InvalidOperationException($"Script '{behaviour.GetType().Name}' does not support fixed-step replay.");
            if (behaviour is IReplayableFixedScript && !_started.Contains(behaviour))
                throw new InvalidOperationException($"Script '{behaviour.GetType().Name}' has not started.");
        }

        float delta = Time.DeltaTime;
        float unscaled = Time.UnscaledDeltaTime;
        float total = Time.TotalTime;
        float fixedDelta = Time.FixedDeltaTime;
        ulong fixedTick = Time.FixedTick;
        try
        {
            Time.IsReplaying = true;
            Time.DeltaTime = frameTime.FixedDeltaTime;
            Time.UnscaledDeltaTime = frameTime.FixedDeltaTime;
            Time.TotalTime = frameTime.TotalTime;
            Time.FixedDeltaTime = frameTime.FixedDeltaTime;
            Time.FixedTick = frameTime.FixedTick;
            applyInputs?.Invoke();
            if (!ScriptSet().SequenceEqual(components) || !_playingScenes.Contains(scene)
                || _newInstances.Any(component => ReferenceEquals(component.Owner?.Scene, scene)) ||
                !_activeInstances.Where(entry => ReferenceEquals(entry.Component.Owner?.Scene, scene) && entry.Behaviour.IsActive)
                    .SequenceEqual(scripts))
                throw new InvalidOperationException("The active script set changed during replay input application.");
            foreach (var (component, behaviour) in scripts)
                if (behaviour is IReplayableFixedScript replayable)
                {
                    bool collect = FrameProfiler.CollectScripts;
                    long start = collect ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                    try
                    {
                        replayable.OnReplayFixedUpdate();
                    }
                    finally
                    {
                        if (collect)
                            FrameProfiler.RecordScript(behaviour.GetType().Name, component.Owner?.Name ?? "<null>", nameof(IReplayableFixedScript.OnReplayFixedUpdate), System.Diagnostics.Stopwatch.GetTimestamp() - start);
                    }
                }
        }
        finally
        {
            Time.IsReplaying = false;
            Time.DeltaTime = delta;
            Time.UnscaledDeltaTime = unscaled;
            Time.TotalTime = total;
            Time.FixedDeltaTime = fixedDelta;
            Time.FixedTick = fixedTick;
        }
    }

    private void SyncAlwaysPlayScenes()
    {
        bool synchronized = _scenes.Count == _playingScenes.Count;
        for (int index = 0; synchronized && index < _scenes.Count; index++)
            synchronized = ReferenceEquals(_scenes[index], _playingScenes[index]);
        if (synchronized)
            return;

        foreach (SceneModel scene in _scenes.ToArray())
        {
            if (!_playingScenes.Contains(scene))
                BeginPlay(scene);
        }
        foreach (SceneModel scene in _playingScenes.ToArray())
        {
            if (!_scenes.Contains(scene))
                EndPlay(scene);
        }
    }

    private void StartWatcher()
    {
        if (PrecompiledScripts || !Directory.Exists(ProjectRoot))
            return;
        try
        {
            _watcher = new FileSystemWatcher(ProjectRoot, "*.cs")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            };
            _watcher.Changed += OnScriptFileChanged;
            _watcher.Created += OnScriptFileChanged;
            _watcher.Deleted += OnScriptFileChanged;
            _watcher.Renamed += OnScriptFileRenamed;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StopWatcher();
            _log?.Warning($"Script file watcher unavailable: {exception.Message}");
        }
    }

    private void StopWatcher()
    {
        FileSystemWatcher? watcher = _watcher;
        _watcher = null;
        watcher?.Dispose();
    }

    private void OnScriptFileChanged(object? sender, FileSystemEventArgs args)
    {
        if (ReferenceEquals(sender, _watcher) && !ProjectFiles.IsServicePath(ProjectRoot, args.FullPath)
            && !Path.GetFileName(args.FullPath).EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
            QueueReload(sender);
    }

    private void OnScriptFileRenamed(object? sender, RenamedEventArgs args)
    {
        if (ReferenceEquals(sender, _watcher) && !ProjectFiles.IsServicePath(ProjectRoot, args.FullPath)
            && !ProjectFiles.IsServicePath(ProjectRoot, args.OldFullPath)
            && !Path.GetFileName(args.FullPath).EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
            QueueReload(sender);
    }

    private void QueueReload(object? watcher)
    {
        if (ReferenceEquals(watcher, _watcher))
            _reloadQueuedAt ??= DateTime.UtcNow;
    }

    private void PumpReload()
    {
        if (_reloadQueuedAt is not { } queuedAt)
            return;
        if ((DateTime.UtcNow - queuedAt).TotalSeconds < ReloadDebounceSeconds)
            return;
        _reloadQueuedAt = null;
        try
        {
            Recompile();
        }
        catch (Exception exception)
        {
            _log?.Error($"Script recompile failed: {exception.Message}");
        }
    }

    private void SafeRun(Script component, ScriptBehaviour behaviour, Action action)
    {
        bool collect = FrameProfiler.CollectScripts;
        long start = collect ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        try
        {
            action();
        }
        catch (Exception exception)
        {
            _log?.Error($"Script '{behaviour.GetType().Name}' on '{component.Owner?.Name ?? "<null>"}' threw: {exception.Message}");
        }
        finally
        {
            if (collect)
                FrameProfiler.RecordScript(behaviour.GetType().Name, component.Owner?.Name ?? "<null>", action.Method.Name, System.Diagnostics.Stopwatch.GetTimestamp() - start);
        }
    }

    private void RunProfiledCallback(Script component, ScriptBehaviour behaviour, Action action, string method)
    {
        Dictionary<ScriptProfileKey, ScriptProfileStats>? profile = _scriptProfile;
        bool collectFrame = FrameProfiler.CollectScripts;
        if (profile is null && !collectFrame)
        {
            SafeRun(component, behaviour, action);
            return;
        }

        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            action();
        }
        catch (Exception exception)
        {
            _log?.Error($"Script '{behaviour.GetType().Name}' on '{component.Owner?.Name ?? "<null>"}' threw: {exception.Message}");
        }
        finally
        {
            long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - start;
            if (profile is not null)
                RecordScriptProfile(profile, behaviour.GetType(), method, elapsed);
            if (collectFrame)
                FrameProfiler.RecordScript(behaviour.GetType().Name, component.Owner?.Name ?? "<null>", method, elapsed);
        }
    }

    private static void RecordScriptProfile(
        Dictionary<ScriptProfileKey, ScriptProfileStats> profile,
        Type behaviourType,
        string method,
        long elapsed)
    {
        ScriptProfileKey key = new(behaviourType, method);
        if (profile.TryGetValue(key, out ScriptProfileStats? stats))
        {
            stats.ElapsedTicks += elapsed;
            stats.Calls++;
        }
        else
        {
            profile.Add(key, new ScriptProfileStats { ElapsedTicks = elapsed, Calls = 1 });
        }
    }

    private void ReportScriptProfileIfDue()
    {
        Dictionary<ScriptProfileKey, ScriptProfileStats>? profile = _scriptProfile;
        if (profile is null || profile.Count == 0)
            return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (now < _scriptProfileNextReport)
            return;
        _scriptProfileNextReport = now + System.Diagnostics.Stopwatch.Frequency * ScriptProfileIntervalSeconds;
        foreach ((ScriptProfileKey key, ScriptProfileStats stats) in profile)
        {
            double totalMilliseconds = stats.ElapsedTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            _log?.Information($"Script profile {key.BehaviourType.FullName}.{key.Method}: {totalMilliseconds:F2} ms total, {stats.Calls} calls, {totalMilliseconds / Math.Max(stats.Calls, 1):F4} ms/call");
        }
        profile.Clear();
    }

    public void Shutdown()
    {
        _initialized = false;
        if (_physics is not null && _physics.ReplayScripts == ReplayFixedUpdate)
            _physics.ReplayScripts = null;
        foreach (SceneModel scene in _playingScenes.ToArray())
            EndPlay(scene);
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
        ScriptHost.InstanceFactory = null;
        ScriptHost.InstanceAttached = null;
        _newInstances.Clear();
        ScriptHost.InstanceReleaser = null;
        ScriptHost.ScriptsProvider = null;
        Engine.Scripting.Physics.LinearVelocityGetter = null;
        Engine.Scripting.Physics.LinearVelocitySetter = null;
        Engine.Scripting.Physics.AngularVelocityGetter = null;
        Engine.Scripting.Physics.AngularVelocitySetter = null;
        Engine.Scripting.Physics.ImpulseApplier = null;
        Engine.Scripting.Physics.ImpulseAtPointApplier = null;
        Engine.Scripting.Physics.AngularImpulseApplier = null;
        Engine.Scripting.Physics.MassGetter = null;
        Engine.Scripting.Physics.Waker = null;
        Engine.Scripting.Physics.Sleeper = null;
        Engine.Scripting.Physics.SleepingChecker = null;
        Engine.Scripting.Physics.BodyChecker = null;
        Engine.Scripting.Physics.GroundedChecker = null;
        Engine.Scripting.Physics.RayCaster = null;
        Engine.Scripting.Physics.SphereCaster = null;
        Engine.Scripting.Physics.InterpolatedPoseGetter = null;
        Engine.Scripting.Physics.BallJointCreator = null;
        Engine.Scripting.Physics.HingeJointCreator = null;
        Engine.Scripting.Physics.WeldJointCreator = null;
        Engine.Scripting.Physics.DistanceJointCreator = null;
        Engine.Scripting.Physics.JointDestroyer = null;
        Scene.PrefabSpawner = null;
        Scene.Finder = null;
        Scene.ActiveSceneProvider = null;
        Scene.Destroyer = null;
        Time.Clock = null;
        Screen.RenderSizeProvider = null;
        Application.Playing = null;
        Application.Editor = null;
        Application.ProjectPath = null;
        Application.QuitRequested = null;
        if (_qualityBackend is not null && ReferenceEquals(Quality.Backend, _qualityBackend))
            Quality.Backend = null;
        _qualityBackend = null;
        ClearJoints();
        Input.Window = null;
        Log.Sink = null;
        _scenes.Clear();
        _current = null;
        _retiredContext = null;
        _log?.Information("Scripting shut down");
    }

    public void Dispose() => Shutdown();
}
