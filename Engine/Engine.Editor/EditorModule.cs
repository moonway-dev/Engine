using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using Engine.Core;
using Engine.Physics;
using Engine.Scene;
using Engine.Editor.Documents;
using Engine.Editor.Mcp;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Rendering;
using ImGuiNET;
using System.Text.Json;

namespace Engine.Editor;

public sealed class EditorModule : IUpdatableModule
{
    public const string LogCategory = "Editor";

    private readonly RhiModule _rhiModule;
    private readonly RendererModule _renderer;
    private readonly string _shaderDirectory;
    private string? _assetsDirectory;
    private readonly string? _layoutPath;
    private readonly Scene.SceneHost _sceneHost = new();
    private SceneHostAdapter? _sceneHostAdapter;
    private ImGuiBackend? _backend;
    private AssetPreviewCache? _previews;
    private GpuResourceRetirement? _resourceRetirement;
    private EditorOverlay? _overlay;
    private ILogger? _log;
    private IEngineContext? _engineContext;
    private readonly MemoryLogSink _memoryLogSink = new();
    private EditorMcpBridge? _mcpBridge;
    private McpHub? _mcp;
    private string? _pendingProjectPath;
    private IDisposable? _mcpDispatchPause;
    private Task _mcpDispatchDrained = Task.CompletedTask;
    private IWindow? _window;
    private Scene.Scene? _scene;
    private string? _projectPath;
    private string? _pendingScenePath;
    private ITexture? _viewTexture;
    private ITexture? _gameTexture;
    private bool _initialized;
    private readonly Queue<(KeyCode Key, KeyModifiers Modifiers)> _pendingHotkeys = new();

    public string Name => "Editor";

    public Scene.SceneHost SceneHost => _sceneHost;

    public Scene.Scene? ActiveScene => _sceneHost.ActiveScene;

    public EditorContext? Context => _overlay?.Context;

    public Engine.Assets.MaterialAssetStore? MaterialStore { get; set; }

    public Engine.Assets.AssetDatabase? ModelAssets { get; set; }

    public Engine.Scripting.ScriptingModule? ScriptRuntime { get; set; }

    public Engine.Physics.PhysicsModule? Physics { get; set; }

    public Engine.Scene.SceneBehavioursModule? Behaviours { get; set; }

    public Engine.Audio.AudioModule? Audio { get; set; }

    public Engine.UI.UiModule? Ui { get; set; }

    public PlayModeController? PlayMode { get; private set; }

    public string EngineRoot { get; set; } = string.Empty;

    public event Action<string>? ProjectOpenRequested;

    public bool CanSwitchProject => PlayMode is null or { State: EditorPlayState.Stopped, StartupProgress: null };

    public void RequestProjectOpen(string projectFilePath) => _pendingProjectPath = projectFilePath;

    public void ProcessProjectOpenRequest()
    {
        if (_pendingProjectPath is not { } path)
            return;
        if (_mcpDispatchPause is null && _mcp is not null)
            _mcpDispatchPause = _mcp.PauseDispatch(out _mcpDispatchDrained);
        if (!_mcpDispatchDrained.IsCompleted)
            return;
        _pendingProjectPath = null;
        try
        {
            ProjectOpenRequested?.Invoke(path);
        }
        finally
        {
            ReleaseMcpDispatchPause();
        }
    }

    private void ReleaseMcpDispatchPause()
    {
        _mcpDispatchPause?.Dispose();
        _mcpDispatchPause = null;
        _mcpDispatchDrained = Task.CompletedTask;
    }

    public EditorModule(
        RhiModule rhiModule,
        RendererModule renderer,
        string shaderDirectory,
        string? assetsDirectory = null,
        string? layoutPath = null)
    {
        _rhiModule = rhiModule;
        _renderer = renderer;
        _shaderDirectory = shaderDirectory;
        _assetsDirectory = assetsDirectory;
        _layoutPath = layoutPath;
    }

    public void AttachScene(Scene.Scene scene, string? scenePath = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Scene.Scene? previous = _sceneHost.ActiveScene;
        bool switching = previous is not null && !ReferenceEquals(previous, scene);
        _scene = scene;
        _pendingScenePath = scenePath;
        if (switching)
            _suppressActiveSceneChanged = true;
        try
        {
            _sceneHost.ActiveScene = scene;
        }
        finally
        {
            _suppressActiveSceneChanged = false;
        }
        if (_overlay is null)
            CreateOverlay();
        if (switching)
        {
            _renderer.AttachScene(scene);
            Ui?.AttachScene(scene);
            Audio?.AttachScene(scene);
            if (scenePath is not null)
            {
                try
                {
                    SaveLastScene(scenePath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    public void SwitchProject(ProjectSwitchPreparation project, Engine.Assets.AssetDatabase assets,
        Action<ProjectSwitchTransaction>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(assets);
        if (!CanSwitchProject)
            throw new InvalidOperationException("Stop play mode before switching projects.");
        Task drained = _mcpDispatchDrained;
        using IDisposable? dispatchPause = _mcpDispatchPause is null ? _mcp?.PauseDispatch(out drained) : null;
        if (!drained.IsCompleted)
            throw new InvalidOperationException("Wait for active MCP requests before switching projects.");

        string? oldRoot = _assetsDirectory;
        string? oldProjectPath = _projectPath;
        Scene.Scene? oldScene = _scene;
        string? oldPendingPath = _pendingScenePath;
        var oldMaterials = MaterialStore;
        var oldAssets = ModelAssets;
        var oldOverlay = _overlay;
        var oldAdapter = _sceneHostAdapter;
        var oldPreviews = _previews;
        var oldPlayMode = PlayMode;
        var oldBridge = _mcpBridge;
        string[] oldLayers = PhysicsLayers.Names.ToArray();
        bool oldVsync = _rhiModule.Instance?.VSync ?? true;
        ProjectSettings oldSettings = ProjectSettings.FromRenderer(_renderer, oldVsync);
        using var uiChange = Ui?.PrepareProjectRoot(project.Root);
        EditorMcpBridge? newBridge = null;
        ProjectSwitchTransaction.Run(transaction =>
        {
            transaction.Step(() =>
            {
                _overlay = null;
                _sceneHostAdapter = null;
                _previews = null;
                PlayMode = null;
                _assetsDirectory = project.Root;
                _projectPath = project.ProjectPath;
                _scene = project.Scene;
                _pendingScenePath = project.ScenePath;
                MaterialStore = assets.Materials;
                ModelAssets = assets;
            }, () =>
            {
                _overlay = oldOverlay;
                _sceneHostAdapter = oldAdapter;
                _previews = oldPreviews;
                PlayMode = oldPlayMode;
                _assetsDirectory = oldRoot;
                _projectPath = oldProjectPath;
                _scene = oldScene;
                _pendingScenePath = oldPendingPath;
                MaterialStore = oldMaterials;
                ModelAssets = oldAssets;
            });
            transaction.Step(() => CreateOverlay(project),
                () => ReleaseWorkspace(_overlay, _sceneHostAdapter, PlayMode, _previews));
            if (uiChange is not null)
            {
                transaction.Step(() =>
                {
                    uiChange.Commit();
                    Ui!.AttachScene(project.Scene);
                }, uiChange.Rollback);
            }
            transaction.Step(() =>
            {
                PhysicsLayers.SetNames(project.Settings.PhysicsLayers);
                project.Settings.ApplyTo(_renderer, assets);
                OnVSyncChanged(project.Settings.VSync);
            }, () =>
            {
                PhysicsLayers.SetNames(oldLayers);
                oldSettings.ApplyTo(_renderer);
                OnVSyncChanged(oldVsync);
            });
            transaction.Step(project.Scripts.Commit, project.Scripts.Rollback);
            configureServices?.Invoke(transaction);
            if (_mcp is { } hub)
            {
                transaction.Step(() =>
                {
                    newBridge = CreateMcpBridge(project.Root);
                    hub.SwapBinding(newBridge, Path.Combine(project.Root, "Cache", "mcp-server.json"));
                    _mcpBridge = newBridge;
                }, () => newBridge?.Dispose());
            }
        });

        Engine.Scripting.Application.GameName = string.IsNullOrWhiteSpace(project.Settings.Build.ProductName)
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(project.Root)) : project.Settings.Build.ProductName;
        Engine.Scripting.Quality.LoadPreferences();
        CompleteProjectSwitch("releasing the previous workspace", () => ReleaseWorkspace(oldOverlay, oldAdapter, oldPlayMode, oldPreviews));
        CompleteProjectSwitch("attaching the renderer", () => _renderer.AttachScene(project.Scene));
        CompleteProjectSwitch("attaching audio", () => Audio?.AttachProject(project.Scene, project.Root, project.Settings.AudioMixers));
        CompleteProjectSwitch("publishing the new scene", () => _sceneHostAdapter!.Publish());
        _renderer.ColliderGizmoSource = CollectColliderGizmos;
        CompleteProjectSwitch("finalizing UI", () => uiChange?.FinalizeChange());
        CompleteProjectSwitch("finalizing scripts", project.Scripts.FinalizeChange);
        CompleteProjectSwitch("releasing the previous MCP bridge", () => oldBridge?.Dispose());
        if (project.ScenePath is { } scenePath)
            CompleteProjectSwitch("saving the last opened scene", () => SaveLastScene(scenePath));
    }

    private void ReleaseWorkspace(EditorOverlay? overlay, SceneHostAdapter? adapter, PlayModeController? playMode, AssetPreviewCache? previews)
    {
        adapter?.Dispose();
        playMode?.Dispose();
        if (overlay is not null)
        {
            overlay.VSyncChanged -= OnVSyncChanged;
            overlay.Dispose();
        }
        if (previews is not null)
        {
            _rhiModule.Instance?.WaitIdle();
            previews.Dispose();
        }
    }

    private void CompleteProjectSwitch(string operation, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            _log?.Warning($"Project opened, but {operation} failed: {exception.Message}");
        }
    }

    private bool _suppressActiveSceneChanged;

    private void OpenDiagnosticClip(EditorContext context)
    {
        string? requested = Environment.GetEnvironmentVariable("ENGINE_OPEN_ASSET") ?? Environment.GetEnvironmentVariable("ENGINE_OPEN_CLIP");
        if (string.IsNullOrWhiteSpace(requested))
            return;
        string path = Path.IsPathRooted(requested) ? requested : Path.Combine(context.AssetsRoot, requested);
        if (!File.Exists(path))
        {
            _log?.Warning($"Asset '{requested}' was not found for the diagnostic asset request.");
            return;
        }
        try
        {
            if (path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                context.SelectClip(path);
            else if (path.EndsWith(".animlib", StringComparison.OrdinalIgnoreCase))
                context.SelectLibrary(path);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        {
            _log?.Warning($"Asset '{requested}' could not be opened: {exception.Message}");
        }
    }

    public void SetAssetsRoot(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _assetsDirectory = Path.GetFullPath(path);
    }

    public void Initialize(IEngineContext context)
    {
        _engineContext = context;
        _log = context.Logging.CreateLogger(LogCategory);
        context.Logging.AddSink(_memoryLogSink);
        if (_rhiModule.Instance is not IRHI rhi)
            throw new InvalidOperationException("Editor requires an initialized RHI module.");
        _window = context.Services.Resolve<IWindow>();
        _window.KeyPressed += OnKeyPressed;
        _window.FocusChanged += OnFocusChanged;
        _window.FilesDropped += OnFilesDropped;
        Inspection.ScriptComponentInspector.Register();
        Inspection.PostProcessStackInspector.Register();
        Inspection.MeshRendererInspector.Register();
        Inspection.TerrainInspector.Register();
        Inspection.ParticleSystemInspector.Register();
        Inspection.DecalInspector.Register();
        _backend = new ImGuiBackend(rhi.Device, _window, _log, _shaderDirectory, _renderer.OverlayFormat, ResolveLayoutPath(), Path.Combine(ResolveAssetsPath(), "Cache", "Shaders"));
        _resourceRetirement = new GpuResourceRetirement((int)rhi.FramesInFlight);
        _backend.RetireResource = _resourceRetirement.Retire;
        _renderer.PrepareEditorResources = PrepareEditorResources;
        _renderer.SceneHandleSource = (overlay, depth) => _overlay?.CollectSceneHandles(overlay, depth);
        _renderer.RenderEditorResources = RenderEditorResources;
        _renderer.EnableEditorMode(new Size2D(1280, 720));
        CreateMcp();
        CreateOverlay();
        _initialized = true;
    }

    private void OnFilesDropped(IReadOnlyList<string> paths, Engine.Mathematics.Vector2 position)
    {
        _overlay?.QueueExternalDrop(paths, new System.Numerics.Vector2(position.X, position.Y));
    }

    public bool ViewportHovered => _overlay?.ViewportHovered ?? false;

    public bool SceneViewFocused => _overlay?.SceneViewFocused ?? false;

    public System.Numerics.Vector2 SceneViewCenter => _overlay?.SceneViewCenter ?? System.Numerics.Vector2.Zero;

    public System.Numerics.Vector2 SceneViewWindowPosition => _overlay?.SceneViewWindowPosition ?? System.Numerics.Vector2.Zero;

    public System.Numerics.Vector2 GameViewCenter => _overlay?.GameViewCenter ?? System.Numerics.Vector2.Zero;

    public bool ApplicationFocused => _window?.IsFocused ?? false;

    public bool WantCaptureMouse => _overlay?.WantCaptureMouse ?? false;

    public bool WantCaptureKeyboard => _overlay?.WantCaptureKeyboard ?? false;

    public bool WantTextInput => _overlay?.WantTextInput ?? false;

    public bool SceneViewMouseCaptured => _overlay?.SceneViewMouseCaptured ?? false;

    public Size2D? BenchmarkGameExtent { get; set; }

    public bool IsPlayModeActive => PlayMode is { State: not EditorPlayState.Stopped };

    private System.Numerics.Vector2? _mousePositionOverride;

    public void SetMousePositionOverride(System.Numerics.Vector2? position) => _mousePositionOverride = position;

    internal void CreateMcp(int port = 8777, bool enabled = true)
    {
        string projectRoot = ResolveAssetsPath();
        _mcpBridge = CreateMcpBridge(projectRoot);
        _mcp = new McpHub
        {
            Port = port,
            StatusPath = Path.Combine(projectRoot, "Cache", "mcp-server.json"),
        };
        _mcp.Log += message => _log?.Information(message);
        _mcp.Attach(_mcpBridge);
        if (enabled)
            _mcp.Start();
    }

    private EditorMcpBridge CreateMcpBridge(string projectRoot) => new(
            () => Context,
            () => PlayMode,
            () => _memoryLogSink,
            () => _rhiModule.Instance,
            () => _renderer.ViewTexture,
            () => _renderer.GameTexture,
            projectRoot);

    private void StopMcp()
    {
        _mcpBridge?.Dispose();
        _mcpBridge = null;
        _mcp?.Dispose();
        _mcp = null;
        ReleaseMcpDispatchPause();
    }

    private void CreateOverlay(ProjectSwitchPreparation? project = null)
    {
        if (_previews is not null)
        {
            _rhiModule.Instance?.WaitIdle();
            _previews.Dispose();
            _previews = null;
        }
        if (_overlay is not null)
        {
            _overlay.VSyncChanged -= OnVSyncChanged;
            _overlay.Dispose();
        }
        _overlay = null;
        if (_sceneHostAdapter is not null)
        {
            _sceneHostAdapter.ActiveSceneChanged -= OnActiveSceneChanged;
            _sceneHostAdapter.Dispose();
            _sceneHostAdapter = null;
        }
        if (_scene is null)
            return;
        _sceneHostAdapter = new SceneHostAdapter(_sceneHost, project?.Scene);
        _sceneHostAdapter.ActiveSceneChanged += OnActiveSceneChanged;
        SceneDocument document = new(_sceneHostAdapter, _scene, _pendingScenePath);
        _pendingScenePath = null;
        EditorContext editorContext = new(document, ResolveAssetsPath(), MaterialStore) { ModelAssets = ModelAssets, Audio = Audio, TerrainRenderer = _renderer };
        OpenDiagnosticClip(editorContext);
        ImGuiBackend? backend = _backend;
        if (backend is not null && _resourceRetirement is not null && _rhiModule.Instance is { } rhi)
        {
            _previews = new AssetPreviewCache(rhi.Device, editorContext.Materials, editorContext.AssetsRoot,
                () => new AssetPreviewRenderer(rhi.Device, _log!, _shaderDirectory, Path.Combine(editorContext.AssetsRoot, "Cache", "Shaders"), _renderer.ImageBasedLighting!),
                backend.GetTextureId, backend.RemoveTexture, _resourceRetirement);
        }
        string projectSettingsPath = project?.ProjectPath ?? ResolveProjectSettingsPath();
        ProjectSettings projectSettings = project?.Settings ?? LoadProjectSettings(projectSettingsPath);
        if (project is null)
        {
            projectSettings.NormalizeLayers();
            PhysicsLayers.SetNames(projectSettings.PhysicsLayers);
            projectSettings.ApplyTo(_renderer, ModelAssets);
            OnVSyncChanged(projectSettings.VSync);
        }
        PlayMode?.Dispose();
        PlayMode = new PlayModeController(editorContext, ScriptRuntime, Physics, Behaviours,
            () => projectSettings.LayerCollisionMasks, Audio, _renderer);
        _overlay = new EditorOverlay(
            _renderer,
            editorContext,
            _memoryLogSink,
            projectSettings,
            projectSettingsPath,
            _rhiModule.Instance?.Device.Features,
            _rhiModule.Instance,
            PlayMode,
            backend is null ? null : backend.GetIconTexture,
            entry => _previews?.Request(entry) ?? default,
            path => RequestProjectOpen(path),
            EngineRoot,
            _mcp,
            Path.ChangeExtension(ResolveLayoutPath(), ".panels.json"));
        if (project is null)
        {
            if (ScriptRuntime is not null)
                ScriptRuntime.ScriptQuitRequested = _ => PlayMode?.ExitPlay();
            _renderer.ColliderGizmoSource = CollectColliderGizmos;
        }
        _overlay.VSyncChanged += OnVSyncChanged;
    }

    private string? _lastWindowTitle;

    private void UpdateWindowTitle()
    {
        if (_overlay is null || _window is null)
            return;
        string title = $"Engine — {_overlay.Context.ActiveTitle}";
        if (title == _lastWindowTitle)
            return;
        _lastWindowTitle = title;
        _window.Title = title;
    }

    private void CollectColliderGizmos()
    {
        DebugDraw.Clear();
        if (_overlay is null || !_overlay.Context.ShowColliderGizmos)
            return;
        foreach (GameObject gameObject in _overlay.Context.Document.Scene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            foreach (Component component in gameObject.Components)
            {
                if (!component.IsActiveInHierarchy)
                    continue;
                component.OnDrawGizmos();
            }
        }
    }

    private string ResolveProjectSettingsPath()
    {
        string assetsRoot = ResolveAssetsPath();
        string? projectFile = FindProjectFile(assetsRoot);
        if (projectFile is not null)
            return projectFile;
        string? projectRoot = Path.GetDirectoryName(assetsRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(projectRoot)
            ? ProjectFilePath.Default(assetsRoot)
            : ProjectFilePath.Default(projectRoot);
    }

    private static string? FindProjectFile(string directory)
    {
        string? current = directory;
        for (int depth = 0; depth < 3 && current is not null; depth++)
        {
            try
            {
                string match = ProjectFilePath.Resolve(current);
                if (File.Exists(match))
                    return match;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        return null;
    }

    private ProjectSettings LoadProjectSettings(string path)
    {
        try
        {
            return ProjectSettings.Load(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            _log?.Warning($"Failed to load project settings from '{path}': {exception.Message}");
            return new ProjectSettings();
        }
    }

    private void OnActiveSceneChanged(object? sender, SceneChangedEventArgs args)
    {
        if (_suppressActiveSceneChanged)
            return;
        _scene = args.Current;
        _renderer.PrefabPreviewLightingEnabled = _overlay?.Context.Document.IsEditingPrefab == true;
        _renderer.AttachScene(args.Current);
        Ui?.AttachScene(args.Current);
        if (args.Current is not null)
            Audio?.AttachScene(args.Current);
        string? openedScene = _overlay?.Context.Document.Path;
        if (openedScene is not null)
        {
            try
            {
                SaveLastScene(openedScene);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void SaveLastScene(string scenePath)
    {
        string root = ResolveAssetsPath();
        ProjectSettings.WriteLastScene(root, scenePath, _projectPath ?? ProjectFilePath.Resolve(root));
    }

    private string ResolveAssetsPath() => string.IsNullOrWhiteSpace(_assetsDirectory)
        ? ResolveProjectPath(Path.Combine("Projects", "Showcase"))
        : Path.GetFullPath(_assetsDirectory);

    private string ResolveLayoutPath() => string.IsNullOrWhiteSpace(_layoutPath)
        ? Path.Combine(ResolveProjectPath("Config"), "EditorLayout.ini")
        : Path.GetFullPath(_layoutPath);

    private static string ResolveProjectPath(string directory)
    {
        string? current = Directory.GetCurrentDirectory();
        for (int index = 0; index < 6 && current is not null; index++)
        {
            string engineDirectory = Path.Combine(current, "Engine");
            if (File.Exists(Path.Combine(current, "Engine.sln")) && Directory.Exists(engineDirectory))
                return Path.Combine(current, directory);
            current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        return Path.Combine(Directory.GetCurrentDirectory(), directory);
    }

    private void OnKeyPressed(KeyCode key, KeyModifiers modifiers)
    {
        if (_overlay is not null && _pendingHotkeys.Count < 32)
            _pendingHotkeys.Enqueue((key, modifiers));
    }

    private void OnFocusChanged(bool focused)
    {
        if (!focused)
            _pendingHotkeys.Clear();
    }

    private void ProcessPendingHotkeys()
    {
        if (_overlay is null || _backend is null)
        {
            _pendingHotkeys.Clear();
            return;
        }
        bool textInputActive = ImGui.GetIO().WantTextInput || ImGui.IsAnyItemActive() || ImGui.IsAnyItemFocused();
        while (_pendingHotkeys.TryDequeue(out (KeyCode Key, KeyModifiers Modifiers) input))
            _overlay.HandleHotkey(input.Key, input.Modifiers, textInputActive);
    }

    private System.Numerics.Vector2? ResolveMousePositionOverride()
    {
        if (_mousePositionOverride is { } explicitOverride)
            return explicitOverride;
        if (IsPlayModeActive && _window is { CursorMode: CursorMode.Disabled })
            return _overlay?.GameViewCenter;
        return null;
    }

    private bool _playModeCursorLockDesired;
    private bool _terrainCursorHidden;

    private void UpdateTerrainCursor()
    {
        if (_window is null)
            return;
        bool hide = !IsPlayModeActive && _overlay?.TerrainCursorActive == true;
        if (hide && !_terrainCursorHidden && _window.CursorMode == CursorMode.Normal)
        {
            _window.CursorMode = CursorMode.Hidden;
            _terrainCursorHidden = true;
        }
        else if (!hide && _terrainCursorHidden)
        {
            if (_window.CursorMode == CursorMode.Hidden)
                _window.CursorMode = CursorMode.Normal;
            _terrainCursorHidden = false;
        }
    }

    private void TrackPlayModeCursorLock()
    {
        if (_window is null)
            return;
        if (!IsPlayModeActive)
        {
            _playModeCursorLockDesired = false;
            Engine.Scripting.Input.CursorCaptureSuppressed = false;
            return;
        }
        if (_window.CursorMode == CursorMode.Disabled)
            _playModeCursorLockDesired = true;
        if (_window.Keyboard.IsPressed(KeyCode.Escape))
        {
            _playModeCursorLockDesired = true;
            if (_window.CursorMode != CursorMode.Normal)
                _window.CursorMode = CursorMode.Normal;
            return;
        }
        if (_overlay is { GameViewFocused: false, GameViewHovered: false })
        {
            if (_window.CursorMode != CursorMode.Normal)
                _window.CursorMode = CursorMode.Normal;
            return;
        }
        if (_playModeCursorLockDesired
            && _overlay is { GameViewHovered: true }
            && !Engine.Scripting.Input.CursorCaptureSuppressed
            && _window.Mouse.IsReleased(MouseButton.Left)
            && _window.CursorMode != CursorMode.Disabled)
            _window.CursorMode = CursorMode.Disabled;
    }

    private void OnVSyncChanged(bool value)
    {
        if (_rhiModule.Instance is not null)
            _rhiModule.Instance.VSync = value;
    }

    private void PrepareEditorResources(int frameSlot)
    {
        _resourceRetirement?.BeginFrame(frameSlot);
        _previews?.PrepareFrame();
    }

    private void RenderEditorResources(ICommandBuffer commands, int frameSlot) => _previews?.Record(commands);

    public void Update(in FrameTime frameTime)
    {
        _mcpBridge?.Pump();
        PlayMode?.AdvanceStartup();
        if (!_initialized || _backend is null)
            return;
        if (Ui is not null)
        {
            Ui.PlayMode = IsPlayModeActive;
            Ui.SetSuspended(IsPlayModeActive && PlayMode is { State: EditorPlayState.Paused });
            if (IsPlayModeActive && _overlay is not null && _overlay.GameViewImageRect.Size.X > 0f && _overlay.GameViewImageRect.Size.Y > 0f)
            {
                (System.Numerics.Vector2 minimum, System.Numerics.Vector2 size) = _overlay.GameViewImageRect;
                Ui.InputViewport = (new Vector2(minimum.X, minimum.Y), new Vector2(size.X, size.Y));
            }
            else
            {
                Ui.InputViewport = null;
            }
            Ui.InputFocused = IsPlayModeActive && _overlay is not null && _overlay.GameViewFocused;
        }
        if (IsPlayModeActive && _overlay is not null && _overlay.GameViewImageRect.Size.X > 0f && _overlay.GameViewImageRect.Size.Y > 0f)
        {
            (System.Numerics.Vector2 minimum, System.Numerics.Vector2 size) = _overlay.GameViewImageRect;
            Engine.Scripting.Screen.InputViewport = (new Vector2(minimum.X, minimum.Y), new Vector2(size.X, size.Y));
        }
        else
        {
            Engine.Scripting.Screen.InputViewport = null;
        }
        if (_overlay is not null)
            _renderer.SetViewExtents(_overlay.DesiredViewExtent, BenchmarkGameExtent ?? _overlay.DesiredGameViewExtent);
        _renderer.RefreshTargets();
        _backend.MousePositionOverride = ResolveMousePositionOverride();
        if (_overlay is not null)
            _overlay.SuppressViewportClicks = ResolveMousePositionOverride() is not null;
        TrackPlayModeCursorLock();
        UpdateTerrainCursor();
        if (_overlay is not null && _renderer.ViewTexture is ITexture viewTexture)
        {
            if (_viewTexture is not null && !ReferenceEquals(_viewTexture, viewTexture))
                _backend.RemoveTexture(_viewTexture);
            _viewTexture = viewTexture;
            _overlay.SetViewTexture(viewTexture, _backend.GetTextureId(viewTexture));
        }
        if (_overlay is not null && _renderer.GameTexture is ITexture gameTexture)
        {
            if (_gameTexture is not null && !ReferenceEquals(_gameTexture, gameTexture))
                _backend.RemoveTexture(_gameTexture);
            _gameTexture = gameTexture;
            _overlay.SetGameTexture(gameTexture, _backend.GetTextureId(gameTexture));
        }
        _backend.NewFrame(frameTime);
        _overlay?.UpdateSceneNavigation(_window!.Mouse.IsDown(MouseButton.Right), _mousePositionOverride.HasValue);
        ProcessPendingHotkeys();
        _previews?.BeginRequests();
        _overlay?.Draw();
        UpdateWindowTitle();
        ImGui.Render();
        _renderer.OverlayRender = _backend.Render;
    }

    public void Shutdown()
    {
        if (_terrainCursorHidden && _window is { CursorMode: CursorMode.Hidden })
            _window.CursorMode = CursorMode.Normal;
        _terrainCursorHidden = false;
        StopMcp();
        _rhiModule.Instance?.WaitIdle();
        _renderer.PrepareEditorResources = null;
        _renderer.SceneHandleSource = null;
        _renderer.RenderEditorResources = null;
        _previews?.Dispose();
        _previews = null;
        _resourceRetirement?.Dispose();
        _resourceRetirement = null;
        if (_backend is not null)
            _backend.RetireResource = null;
        if (_overlay is not null)
        {
            _overlay.VSyncChanged -= OnVSyncChanged;
            _overlay.Dispose();
        }
        _overlay = null;
        if (_sceneHostAdapter is not null)
        {
            _sceneHostAdapter.ActiveSceneChanged -= OnActiveSceneChanged;
            _sceneHostAdapter.Dispose();
            _sceneHostAdapter = null;
        }
        PlayMode?.Dispose();
        PlayMode = null;
        _rhiModule.Instance?.WaitIdle();
        if (_backend is not null && _viewTexture is not null)
            _backend.RemoveTexture(_viewTexture);
        if (_backend is not null && _gameTexture is not null)
            _backend.RemoveTexture(_gameTexture);
        _viewTexture = null;
        _gameTexture = null;
        _backend?.Dispose();
        _backend = null;
        _engineContext?.Logging.RemoveSink(_memoryLogSink);
        if (_window is not null)
        {
            _window.KeyPressed -= OnKeyPressed;
            _window.FocusChanged -= OnFocusChanged;
            _window.FilesDropped -= OnFilesDropped;
        }
        _pendingHotkeys.Clear();
        _window = null;
        _engineContext = null;
        _initialized = false;
        _log?.Information("Editor shut down");
    }
}
