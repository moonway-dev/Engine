using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using System.Diagnostics;
using System.Text.Json;
using Engine.Assets;
using Engine.Core;
using Engine.Mathematics;
using Engine.Physics;
using Engine.Platform;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Player;

public sealed class PlayerRuntimeModule : IUpdatableModule
{
    public const string LogCategory = "Player";

    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(15);

    private readonly PlayerOptions _options;
    private readonly RhiModule _rhiModule;
    private readonly RendererModule _renderer;
    private readonly PhysicsModule _physics;
    private readonly ScriptingModule _scripting;
    private readonly SceneBehavioursModule _behaviours;
    private readonly Engine.Audio.AudioModule _audio;
    private readonly Engine.UI.UiModule? _ui;
    private readonly string _projectRoot;
    private AssetDatabase? _assets;
    private SceneAssetSource? _assetSource;
    private Task<SceneModel>? _load;
    private Task<SceneModel>? _transition;
    private NetworkManager? _transitionManager;
    private NetworkMode _transitionMode;

    private SceneModel? _scene;
    private string? _scenePath;
    private IEngineContext? _context;
    private long _lastPresentation;
    private bool _presentationWasFocused;
    private bool _multiplayerPresentation;
    private IWindow? _window;
    private ILogger? _log;
    private string _lastStage = string.Empty;
    private long _settleStart;
    private int _settledFrames;
    private int _readyFrameIndex = -1;
    private bool _wired;
    private bool _sceneReady;

    public string Name => "Player";

    public SceneModel? Scene => _scene;

    public bool SceneReady => _sceneReady;

    public SceneLoadProgress LoadProgress { get; private set; }

    public int ReadyFrameIndex => _readyFrameIndex;

    public PlayerRuntimeModule(
        PlayerOptions options,
        RhiModule rhiModule,
        RendererModule renderer,
        PhysicsModule physics,
        ScriptingModule scripting,
        SceneBehavioursModule behaviours,
        Engine.Audio.AudioModule audio,
        Engine.UI.UiModule? ui,
        string projectRoot)
    {
        _options = options;
        _rhiModule = rhiModule;
        _renderer = renderer;
        _physics = physics;
        _scripting = scripting;
        _behaviours = behaviours;
        _audio = audio;
        _ui = ui;
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public void Initialize(IEngineContext context)
    {
        _context = context;
        _log = context.Logging.CreateLogger(LogCategory);
        _window = context.Services.Resolve<IWindow>();
        if (_rhiModule.Instance is { Backend: GraphicsBackend.Vulkan } vulkan && _options.Frames <= 0)
        {
            vulkan.NonBlockingFrames = true;
            _renderer.ShouldPresentFrame = ShouldPresent;
        }
        _scripting.AlwaysPlay = true;
        _physics.SimulationActive = true;
        _behaviours.SimulationActive = true;
        _audio.SimulationActive = true;
    }

    public void Shutdown()
    {
    }

    private bool ShouldPresent()
    {
        if (_window is null || !_window.IsVisible || _window.IsMinimized)
        {
            _lastPresentation = 0;
            Thread.Sleep(1);
            return false;
        }

        bool focused = _window.IsFocused;
        long now = Stopwatch.GetTimestamp();
        int maxFramesPerSecond = focused ? (_multiplayerPresentation ? 60 : 0) : 30;
        if (focused == _presentationWasFocused && maxFramesPerSecond > 0
            && Stopwatch.GetElapsedTime(_lastPresentation, now).TotalSeconds < 1.0 / maxFramesPerSecond)
        {
            Thread.Sleep(1);
            return false;
        }

        _presentationWasFocused = focused;
        _lastPresentation = now;
        return true;
    }

    private void StartSceneLoad()
    {
        IRHI? rhi = _rhiModule.Instance;
        if (rhi is null)
            return;

        _wired = true;
        VirtualizedGeometrySettings geometry = _renderer.VirtualizedGeometry;
        _assets = new AssetDatabase(rhi.Device, _projectRoot) { HotReloadEnabled = false };
        _assets.ApplyVirtualizedGeometrySettings(geometry);
        _scripting.GeometrySettingsChanged = settings => _assets?.ApplyVirtualizedGeometrySettings(settings);
        _renderer.MeshResolver = _assets.LoadMesh;
        _renderer.MeshRequestResolver = _assets.RequestMesh;
        _renderer.ClusterProxyResolver = _assets.GetClusterProxyMesh;
        _renderer.ClusterResidencyResolver = _assets.TryRestoreClusters;
        _renderer.MeshImportFailedResolver = _assets.IsMeshImportFailed;
        _assets.Diagnostic += message => _log!.Warning(message);
        _physics.MeshDataResolver = _assets.RequestPhysicsMesh;
        _physics.PlayerPrefabResolver = reference => PrefabAsset.Load(_assets.Catalog.ResolvePath(reference), reference.Key);
        _renderer.TextureResolver = ResolveTexture;
        _renderer.MaterialResolver = reference => _assets.Materials.Resolve(reference);
        _renderer.TextureRevisionResolver = (reference, _) => _assets.GetTextureRevision(reference);
        _renderer.ParticleSweepQuery = (origin, direction, distance, radius, layerMask, includeDynamic) =>
        {
            if (!_physics.IsWorldInitialized || !_physics.World.SweepSphere(origin, direction, distance, radius, out PhysicsSweepHit hit, layerMask: layerMask, includeDynamic: includeDynamic))
                return null;
            return new ParticleSweepHit(hit.Position, hit.Normal, hit.Distance);
        };
        Engine.Animation.FootIK.GroundProbe = (origin, direction, distance, radius) =>
        {
            if (!_physics.IsWorldInitialized || !_physics.World.SweepSphere(origin, direction, distance, radius, out PhysicsSweepHit footHit))
                return null;
            return new Engine.Animation.IKProbeHit(footHit.Position, footHit.Normal, footHit.Distance);
        };
        _renderer.ParticleTriggerResolver = ResolveParticleTriggerShape;
        _renderer.ModelPartRequestResolver = (key, part) => _assets.RequestMesh(key, part);
        _renderer.SkinnedMeshRequestResolver = _assets.RequestSkinnedMesh;
        _renderer.SkinnedModelPartRequestResolver = (key, part) => _assets.RequestSkinnedMesh(key, part);
        Engine.Scripting.Animation.Bridge = new Engine.Animation.AnimationScriptBridge();
        Engine.Animation.AnimationModelResolver.SkeletonResolver = _assets.GetModelSkeleton;
        Engine.Animation.AnimationModelResolver.ClipResolver = _assets.GetClip;
        Engine.Animation.AnimationModelResolver.LibraryResolver = _assets.GetAnimationLibrary;

        _assetSource = new SceneAssetSource(_assets, _audio, _log);
        _renderer.AttachScene(new SceneModel("Loading")
        {
            SkyColor = _options.SplashEnabled ? Vector4.Zero : new Vector4(0.35f, 0.55f, 0.85f, 1f),
        });

        string? scenePath = ResolveScenePath();
        if (scenePath is null)
        {
            _scene = new SceneModel("Untitled");
            _log?.Warning("No scene found in the packaged project; starting empty.");
            AttachLoadedScene();
            return;
        }

        WriteLastScene(_projectRoot, scenePath);
        _scenePath = scenePath;
        _log?.Information($"Scene loading: {Path.GetFileName(scenePath)}");
        _load = SceneManager.LoadAsync(
            scenePath,
            _assetSource,
            _context!.Dispatcher,
            _log,
            new ProgressRelay(OnLoadProgress));
    }

    private string? ResolveScenePath()
    {
        string? scenePath = _options.ScenePath;
        if (scenePath is not null && VirtualFileSystem.Exists(scenePath))
            return scenePath;
        return ReadLastScene(_projectRoot) ?? FindFirstScene(_projectRoot);
    }

    private void OnLoadProgress(SceneLoadProgress progress)
    {
        LoadProgress = progress;
        if (string.Equals(progress.Stage, _lastStage, StringComparison.Ordinal))
            return;
        _lastStage = progress.Stage;
        _log?.Information(progress.Total > 0
            ? $"Scene load: {progress.Stage} ({progress.Resolved}/{progress.Total} assets)"
            : $"Scene load: {progress.Stage}");
    }

    private void PollSceneLoad(in FrameTime frameTime)
    {
        if (_load is null || _scene is not null || !_load.IsCompleted)
            return;
        if (_load.IsFaulted || _load.IsCanceled)
        {
            Exception? error = _load.Exception?.GetBaseException();
            if (error is not null)
                _log?.Error($"Scene could not be loaded: {error.Message}");
            else
                _log?.Warning("Scene loading was cancelled; starting with an empty scene.");
            _scene = new SceneModel("Untitled");
            AttachLoadedScene();
            return;
        }
        _scene = _load.Result;
        string name = _scenePath is null ? _scene.Name : Path.GetFileName(_scenePath);
        _log?.Information($"Scene loaded: {name} ({frameTime.FrameIndex} frame(s))");
        AttachLoadedScene();
    }

    private void AttachLoadedScene()
    {
        SceneModel scene = _scene!;
        EnsureHudDocument(scene);
        _renderer.AttachScene(scene);
        foreach (var manager in scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<Engine.Scene.NetworkManager>()))
        {
            manager.BindSceneStarter(StartNetworkScene);
            manager.Mode = _options.NetworkMode ?? manager.Mode;
            manager.Address = _options.NetworkAddress ?? manager.Address;
            manager.Port = _options.NetworkPort ?? manager.Port;
            if (_options.NetworkTransport is { } transportName)
            {
                manager.TransportName = transportName;
                manager.Transport = ComponentReference.Empty;
            }
        }
        _multiplayerPresentation = scene.EnumerateHierarchy().Any(gameObject =>
            gameObject.GetComponent<NetworkManager>() is { Enabled: true, Mode: not NetworkMode.Offline });
        _physics.AttachScene(scene);
        _behaviours.AttachScene(scene);
        _scripting.AttachScene(scene);
        _audio.AttachScene(scene);
        _ui?.AttachScene(scene);
        if (_ui is not null)
            _ui.PlayMode = true;
        _settleStart = Stopwatch.GetTimestamp();
        _settledFrames = 0;
    }

    private bool StartNetworkScene(NetworkManager manager, string scenePath, NetworkMode mode)
    {
        if (_transition is not null || _scene is null || _assetSource is null || _context is null || manager.Owner.Parent is not null || string.IsNullOrWhiteSpace(scenePath))
            return false;
        string path = Path.IsPathRooted(scenePath) ? scenePath : Path.Combine(_projectRoot, scenePath);
        if (!VirtualFileSystem.Exists(path))
        {
            manager.Status = $"Scene not found: {scenePath}";
            return false;
        }
        _transitionManager = manager;
        _transitionMode = mode;
        manager.Status = "Loading scene";
        _transition = SceneManager.LoadAsync(path, _assetSource, _context.Dispatcher, _log, new ProgressRelay(OnLoadProgress));
        return true;
    }

    private void PollTransition()
    {
        if (_transition is not { IsCompleted: true } transition || _transitionManager is not { } manager || _scene is null)
            return;
        _transition = null;
        _transitionManager = null;
        if (!transition.IsCompletedSuccessfully)
        {
            manager.Status = transition.Exception?.GetBaseException().Message ?? "Scene loading was cancelled.";
            return;
        }
        SceneModel previous = _scene;
        SceneModel next = transition.Result;
        _scripting.DetachScene(previous);
        previous.MoveRootTo(manager.Owner, next);
        manager.Enabled = true;
        manager.Mode = _transitionMode;
        _scene = next;
        _sceneReady = false;
        _readyFrameIndex = -1;
        AttachLoadedScene();
    }

    private void UpdateSceneReady(in FrameTime frameTime)
    {
        if (_sceneReady || _scene is null || _load is { IsCompleted: false })
            return;
        bool settled = _renderer.LoadingMeshCount == 0
            && _assets is { PendingMeshImports: 0, GeneratingClusterBuilds: 0, PendingClusterUploads: 0 };
        _settledFrames = settled ? _settledFrames + 1 : 0;
        bool timedOut = Stopwatch.GetElapsedTime(_settleStart) > SettleTimeout;
        if (_settledFrames < 2 && !timedOut)
            return;
        if (!settled)
            _log?.Warning($"The scene still reports {_renderer.LoadingMeshCount} loading mesh(es) after " +
                          $"{SettleTimeout.TotalSeconds:F0}s; the game starts with what is loaded.");
        _sceneReady = true;
        _readyFrameIndex = (int)frameTime.FrameIndex;
        _log?.Information($"Scene ready after {frameTime.FrameIndex} frame(s)");
    }

    private void EnsureHudDocument(SceneModel scene)
    {
        if (!VirtualFileSystem.Exists(Path.Combine(_projectRoot, "Ui", "HUD.xaml"))
            || !scene.ComponentRegistry.Contains("HudController")
            || PlayerPrefabContainsHud(scene)
            || scene.EnumerateHierarchy().Any(gameObject => gameObject.GetComponent<UIDocument>() is not null))
            return;
        GameObject hudObject = scene.CreateObject("HUD");
        UIDocument hudDocument = hudObject.AddComponent<UIDocument>();
        hudDocument.XamlSource = "Ui/HUD.xaml";
        if (hudObject.AddComponent("HudController") is Script hudScript && hudScript.Instance is not null)
        {
            GameObject? carObject = scene.EnumerateHierarchy().FirstOrDefault(gameObject => gameObject.Name == "Car");
            Type scriptType = hudScript.Instance.GetType();
            scriptType.GetField("Car")?.SetValue(hudScript.Instance, new EntityReference(carObject is null ? Guid.Empty : carObject.Id));
            scriptType.GetField("Ui")?.SetValue(hudScript.Instance, new EntityReference(hudObject.Id));
        }
    }

    private bool PlayerPrefabContainsHud(SceneModel scene)
    {
        foreach (NetworkManager manager in scene.EnumerateHierarchy().SelectMany(gameObject => gameObject.Components.OfType<NetworkManager>()))
        {
            if (manager.PlayerPrefab.IsEmpty)
                continue;
            try
            {
                PrefabAsset? prefab = _physics.PlayerPrefabResolver?.Invoke(manager.PlayerPrefab);
                if (prefab?.Snapshot.Objects.Any(gameObject => gameObject.Components.Any(component =>
                    scene.ComponentRegistry.GetRegisteredType(component.Type) == typeof(UIDocument)
                    || component.Type.Equals("UI Document", StringComparison.OrdinalIgnoreCase)
                    || component.Type.Equals(nameof(UIDocument), StringComparison.OrdinalIgnoreCase))) == true)
                    return true;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
            {
                _log?.Warning($"Unable to inspect player prefab HUD: {exception.Message}");
            }
        }
        return false;
    }

    public void Update(in FrameTime frameTime)
    {
        _assets?.PumpClusterUploads();
        if (!_wired)
            StartSceneLoad();
        PollSceneLoad(frameTime);
        PollTransition();
        UpdateSceneReady(frameTime);
        if (_scene is null)
            return;
        if (_sceneReady && _options.Frames > 0 && _readyFrameIndex >= 0
            && frameTime.FrameIndex - (ulong)_readyFrameIndex >= (ulong)_options.Frames)
            _context!.RequestExit();
        if (_window is not null)
        {
            Size2D extent = _renderer.ViewTexture is not null
                ? new Size2D((int)_renderer.ViewTexture.Width, (int)_renderer.ViewTexture.Height)
                : _window.ClientSize;
            if (extent.Width > 0 && extent.Height > 0)
                _renderer.Camera.AspectRatio = (float)extent.Width / extent.Height;
        }
    }

    private string? FindFirstScene(string projectRoot)
    {
        try
        {
            if (VirtualFileSystem.IsMounted)
                return VirtualFileSystem.EnumerateFiles().FirstOrDefault(path => path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase));
            return Directory.EnumerateFiles(projectRoot, "*.scene", SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ReadLastScene(string projectRoot)
    {
        try
        {
            string projectFile = ProjectFilePath.Resolve(projectRoot);
            string? json = VirtualFileSystem.TryReadAllText(projectFile);
            if (json is null)
                return null;
            using JsonDocument document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("LastScene", out JsonElement value)
                || value.ValueKind != JsonValueKind.String)
                return null;
            string relative = value.GetString() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(relative))
                return null;
            string full = Path.Combine(projectRoot, relative);
            return VirtualFileSystem.Exists(full) ? full : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void WriteLastScene(string projectRoot, string scenePath)
    {
        try
        {
            string projectFile = ProjectFilePath.Resolve(projectRoot);
            if (!File.Exists(projectFile))
                return;
            string relative = Path.GetRelativePath(projectRoot, scenePath).Replace(Path.DirectorySeparatorChar, '/');
            string json = File.ReadAllText(projectFile);
            using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(json);
            System.Text.Json.JsonElement cloned = document.RootElement.Clone();
            using MemoryStream stream = new();
            using (System.Text.Json.Utf8JsonWriter writer = new(stream, new System.Text.Json.JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                bool written = false;
                foreach (System.Text.Json.JsonProperty property in cloned.EnumerateObject())
                {
                    if (property.Name == "LastScene")
                    {
                        writer.WriteString("LastScene", relative);
                        written = true;
                    }
                    else
                    {
                        property.WriteTo(writer);
                    }
                }
                if (!written)
                    writer.WriteString("LastScene", relative);
                writer.WriteEndObject();
            }
            File.WriteAllBytes(projectFile, stream.ToArray());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
        }
    }

    private static ParticleTriggerShape? ResolveParticleTriggerShape(GameObject gameObject)
    {
        Vector3 scale = gameObject.Transform.Scale;
        Vector3 absoluteScale = new(MathF.Abs(scale.X), MathF.Abs(scale.Y), MathF.Abs(scale.Z));
        if (gameObject.GetComponent<BoxCollider>() is { } box)
            return new ParticleTriggerShape(ParticleTriggerShapeKind.Box, gameObject.Transform.Position, new Vector3(box.Size.X * absoluteScale.X, box.Size.Y * absoluteScale.Y, box.Size.Z * absoluteScale.Z), 0f, 0f, gameObject.Transform.Rotation, box.PhysicsLayer);
        if (gameObject.GetComponent<SphereCollider>() is { } sphere)
            return new ParticleTriggerShape(ParticleTriggerShapeKind.Sphere, gameObject.Transform.Position, Vector3.Zero, sphere.Radius * MathF.Max(absoluteScale.X, MathF.Max(absoluteScale.Y, absoluteScale.Z)), 0f, gameObject.Transform.Rotation, sphere.PhysicsLayer);
        if (gameObject.GetComponent<CapsuleCollider>() is { } capsule)
            return new ParticleTriggerShape(ParticleTriggerShapeKind.Capsule, gameObject.Transform.Position, Vector3.Zero, capsule.Radius * MathF.Max(absoluteScale.X, absoluteScale.Z), capsule.Height * absoluteScale.Y, gameObject.Transform.Rotation, capsule.PhysicsLayer);
        return null;
    }

    private ITexture? ResolveTexture(AssetReference reference, MaterialTextureSlot slot)
    {
        if (_assets is null || reference.IsEmpty)
            return null;
        TextureSemantic semantic = slot switch
        {
            MaterialTextureSlot.Albedo => TextureSemantic.Albedo,
            MaterialTextureSlot.Metallic => TextureSemantic.Metallic,
            MaterialTextureSlot.Roughness => TextureSemantic.Roughness,
            MaterialTextureSlot.Normal => TextureSemantic.Normal,
            MaterialTextureSlot.AmbientOcclusion => TextureSemantic.AmbientOcclusion,
            MaterialTextureSlot.Emission => TextureSemantic.Emission,
            _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
        };
        try
        {
            return _assets.LoadTexture(reference.Key, semantic);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            _log?.Warning($"Texture '{reference}' could not be loaded: {exception.Message}");
            return null;
        }
    }

    private sealed class ProgressRelay(Action<SceneLoadProgress> handler) : IProgress<SceneLoadProgress>
    {
        public void Report(SceneLoadProgress value) => handler(value);
    }
}
