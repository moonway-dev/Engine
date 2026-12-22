using Application = Engine.Core.Application;
﻿using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using Engine.Animation;
using Engine.Assets;
using Engine.Audio;
using Engine.Backends.Direct3D11;
using Engine.Backends.Direct3D12;
using Engine.Backends.Null;
using Engine.Physics;
using Engine.Backends.Vulkan;
using Engine.Core;
using Engine.Editor;
using Engine.Editor.Build;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;
using Engine.Scripting;

namespace Editor;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool FreeConsole();

    internal static int Main(string[] args)
    {
        SampleOptions options = SampleOptions.Parse(args);
        if (options.NoConsole && OperatingSystem.IsWindows())
            FreeConsole();
        if (options.Build)
            return BuildGame(options);
        string projectRoot;
        TemporalSettings temporal;
        RhiModule rhiModule;
        try
        {
            projectRoot = options.ProjectPath is not null ? ResolveExplicitProjectRoot(options.ProjectPath) : ResolveProjectRoot();
            temporal = ProjectSettings.Load(ProjectFilePath.Resolve(projectRoot)).Temporal;
            rhiModule = CreateRhiModule(options, temporal);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        RendererModule renderer = new(rhiModule, Path.Combine(AppContext.BaseDirectory, "Shaders")) { TemporalSettings = temporal };
        PhysicsModule physics = new();
        ScriptingModule scripting = ScriptingModule.ForProjectRoot(projectRoot);
        scripting.Physics = physics;
        scripting.Renderer = renderer;
        scripting.AssetsRoot = projectRoot;
        SceneBehavioursModule behaviours = new();
        AnimationModule animation = new();
        AudioModule audio = new(projectRoot);
        bool uiEnabled = Environment.GetEnvironmentVariable("ENGINE_NOUI") != "1";
        Engine.UI.UiModule uiModule = new(rhiModule, renderer, projectRoot) { Enabled = uiEnabled, PlayMode = !options.Editor };
        EditorAppModule module = new(options, rhiModule, renderer, physics, scripting, behaviours, audio, uiModule, projectRoot);
        renderer.ShaderCacheDirectory = Path.Combine(projectRoot, "Cache", "Shaders");
        renderer.ProjectRoot = projectRoot;
        renderer.CloudsCacheDirectory = Path.Combine(projectRoot, "Cache", "Clouds");

        ApplicationBuilder builder = ApplicationBuilder
            .Create()
            .AddLoggerSink(new ConsoleLogSink(LogLevel.Debug))
            .AddLoggerSink(new FileLogSink(Path.Combine("Logs"), "editor"))
            .AddModule(new PlatformModule(new WindowDescription
            {
                Title = "Editor",
                Icon = EditorBranding.LoadWindowIcon(),
                TitleBarIcon = OperatingSystem.IsWindows() ? EditorBranding.LoadTitleBarIcon() : null,
                TaskbarIdentity = EditorBranding.GetTaskbarIdentity(projectRoot),
                Width = options.Width > 0 ? options.Width : 1280,
                Height = options.Height > 0 ? options.Height : 720,
                Maximized = options.Width <= 0 && options.Height <= 0,
                MonitorIndex = -1,
            }))
            .AddModule(rhiModule)
            .AddModule(scripting)
            .AddModule(physics)
            .AddModule(behaviours)
            .AddModule(animation)
            .AddModule(module)
            .AddModule(uiModule)
            .AddModule(audio)
            .AddModule(renderer);
        if (options.Editor)
        {
            EditorModule editor = new(
                rhiModule,
                renderer,
                Path.Combine(AppContext.BaseDirectory, "Shaders"),
                projectRoot,
                layoutPath: FrameBenchmark.Enabled ? Path.Combine(projectRoot, "Cache", "BenchmarkLayout.ini") : null);
            editor.ScriptRuntime = scripting;
            editor.Behaviours = behaviours;
            editor.Audio = audio;
            editor.Ui = uiEnabled ? uiModule : null;
            editor.EngineRoot = ResolveEngineRoot();
            builder.AddModule(editor);
            module.SetEditor(editor);
        }
        Application application = builder.Build();
        module.SetApplication(application);
        application.Run();
        return application.Context.ExitCode;
    }

    private static int BuildGame(SampleOptions options)
    {
        string projectRoot;
        string engineRoot;
        try
        {
            projectRoot = options.ProjectPath is not null ? ResolveExplicitProjectRoot(options.ProjectPath) : ResolveProjectRoot();
            engineRoot = ResolveEngineRoot();
        }
        catch (DirectoryNotFoundException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        string settingsPath = ProjectFilePath.Resolve(projectRoot);
        ProjectSettings settings = File.Exists(settingsPath) ? ProjectSettings.Load(settingsPath) : new ProjectSettings();
        if (options.BuildMode is not null)
            settings.Build.Mode = options.BuildMode;
        if (options.BuildConfiguration is not null)
            settings.Build.Configuration = options.BuildConfiguration;
        if (options.BuildPlatform is not null)
            settings.Build.Platform = options.BuildPlatform;
        RhiBackendRegistry.RegisterAll(new VulkanRHIFactory(), new D3D12RHIFactory(), new D3D11RHIFactory(), new NullRHIFactory());
        GraphicsBackend editorBackend = GraphicsBackend.Null;
        if (options.RequestedBackendName is { } requestedName)
        {
            if (!RhiBackendRegistry.TryParse(requestedName, out editorBackend) || editorBackend == GraphicsBackend.Null)
            {
                Console.Error.WriteLine($"Unknown RHI '{requestedName}'. Available: {RhiBackendRegistry.AvailableNames}");
                return 1;
            }
            settings.Build.TargetRhi = RhiBackendRegistry.NameOf(editorBackend);
        }
        Console.WriteLine($"[build] project '{projectRoot}' → target RHI '{settings.Build.TargetRhi}' ({(settings.Build.TargetRhi.Length > 0 ? "explicit" : "auto")}), mode {settings.Build.Mode}, configuration {settings.Build.Configuration}, platform {settings.Build.Platform}");
        BuildRunner runner = new(new BuildRequest
        {
            ProjectRoot = projectRoot,
            EngineRoot = engineRoot,
            Profile = settings.Build,
            EditorBackend = editorBackend,
            Log = line => Console.WriteLine($"[build] {line}"),
        });
        BuildReport report = runner.Run();
        foreach (string warning in report.Warnings)
            Console.Error.WriteLine($"[build] warning: {warning}");
        if (!report.Success)
        {
            foreach (string error in report.Errors)
                Console.Error.WriteLine($"[build] error: {error}");
            return 1;
        }
        Console.WriteLine($"[build] ok → {report.OutputDirectory} ({report.FileCount} files, {report.TotalBytes / (1024.0 * 1024.0):F1} MB)");
        return 0;
    }

    internal static string ResolveEngineRoot()
    {
        string? current = Directory.GetCurrentDirectory();
        for (int i = 0; i < 6 && current is not null; i++)
        {
            if (File.Exists(Path.Combine(current, "Engine.sln")))
                return current;
            current = Path.GetDirectoryName(current);
        }
        return Directory.GetCurrentDirectory();
    }

    internal static string ResolveProjectRoot()
    {
        List<string> roots =
        [
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
        ];
        string? current = Directory.GetCurrentDirectory();
        for (int i = 0; i < 6 && current is not null; i++)
        {
            roots.Add(current);
            current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar));
        }
        List<string> candidates = [];
        foreach (string root in roots)
            candidates.Add(Path.Combine(root, "Projects", "Showcase"));
        foreach (string candidate in candidates)
        {
            if (Directory.Exists(candidate) && File.Exists(ProjectFilePath.Resolve(candidate)))
                return candidate;
        }
        throw new DirectoryNotFoundException(
            "Projects/Showcase project file not found. Searched: " + string.Join(", ", candidates.Select(c => Path.GetFullPath(c))));
    }

    internal static string ResolveExplicitProjectRoot(string path)
    {
        string full = Path.GetFullPath(path);
        if (File.Exists(full) && full.EndsWith(".project", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(full) ?? throw new DirectoryNotFoundException($"Project directory for '{full}' not found.");
        if (Directory.Exists(full))
        {
            if (Directory.EnumerateFiles(full, "*.project", SearchOption.TopDirectoryOnly).Any())
                return full;
            foreach (string child in Directory.EnumerateDirectories(full).OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                if (Directory.EnumerateFiles(child, "*.project", SearchOption.TopDirectoryOnly).Any())
                    return child;
            }
        }
        throw new DirectoryNotFoundException($"No .project file found at '{full}'.");
    }

    private static RhiModule CreateRhiModule(SampleOptions options, TemporalSettings temporal)
    {
        RhiBackendRegistry.RegisterAll(new VulkanRHIFactory(), new D3D12RHIFactory(), new D3D11RHIFactory(), new NullRHIFactory());
        return RhiBootstrap.Create(new RhiRequest
        {
            ApplicationName = "Editor",
            Validation = options.Validation,
            VSync = options.VSync,
            Temporal = options.Editor ? temporal with { FrameGeneration = FrameGenerationMode.Off } : temporal,
        }, options.RequestedBackendName);
    }
}

internal sealed class SampleOptions
{
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Frames { get; private set; }
    public string? RequestedBackendName { get; private set; }
    public bool Validation { get; private set; }

    public bool Editor { get; private set; }
    public bool NoConsole { get; private set; }
    public bool Build { get; private set; }
    public string? BuildMode { get; private set; }
    public string? BuildConfiguration { get; private set; }
    public string? BuildPlatform { get; private set; }
    public bool VSync { get; private set; } = true;
    public string? ScenePath { get; private set; }
    public string? ScreenshotPath { get; private set; }
    public string? ProjectPath { get; private set; }

    public static SampleOptions Parse(string[] args)
    {
        SampleOptions options = new();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--width":
                    options.Width = ParseInt(args, ref i, options.Width);
                    break;
                case "--height":
                    options.Height = ParseInt(args, ref i, options.Height);
                    break;
                case "--frames":
                    options.Frames = ParseInt(args, ref i, options.Frames);
                    break;
                case "--scene":
                    if (i + 1 < args.Length)
                        options.ScenePath = args[++i];
                    break;
                case "--screenshot":
                    if (i + 1 < args.Length)
                        options.ScreenshotPath = args[++i];
                    break;
                case "--project":
                    if (i + 1 < args.Length)
                        options.ProjectPath = args[++i];
                    break;
                case "--backend":
                    if (i + 1 < args.Length)
                        options.RequestedBackendName = args[++i];
                    break;
                case "--validation":
                    options.Validation = true;
                    break;
                case "--editor":
                    options.Editor = true;
                    break;
                case "--no-console":
                    options.NoConsole = true;
                    break;
                case "--build":
                    options.Build = true;
                    break;
                case "--build-mode":
                    if (i + 1 < args.Length)
                        options.BuildMode = args[++i];
                    break;
                case "--build-config":
                    if (i + 1 < args.Length)
                        options.BuildConfiguration = args[++i];
                    break;
                case "--build-platform":
                    if (i + 1 < args.Length)
                        options.BuildPlatform = args[++i];
                    break;
                case "--no-vsync":
                    options.VSync = false;
                    break;
            }
        }
        return options;
    }

    private static int ParseInt(string[] args, ref int index, int fallback)
    {
        if (index + 1 >= args.Length || !int.TryParse(args[index + 1], out int value))
            return fallback;
        index++;
        return value;
    }
}

internal sealed class EditorAppModule(
    SampleOptions options,
    RhiModule rhiModule,
    RendererModule renderer,
    PhysicsModule physics,
    ScriptingModule scripting,
    SceneBehavioursModule behaviours,
    AudioModule audio,
    Engine.UI.UiModule ui,
    string projectRoot) : IUpdatableModule
{
    private IEngineContext? _context;
    private IWindow? _window;
    private IRHI? _rhi;
    private ILogger? _log;
    private EditorModule? _editor;
    private Vector2 _lastMousePosition;
    private bool _mouseCaptured;
    private Vector2 _cursorRestorePosition;
    private float _orbitYaw = MathUtil.DegToRad * float.Parse(Environment.GetEnvironmentVariable("ENGINE_ORBITYAW") ?? "35", System.Globalization.CultureInfo.InvariantCulture);
    private readonly float _orbitSpin = MathUtil.DegToRad * float.Parse(Environment.GetEnvironmentVariable("ENGINE_ORBITSPIN") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
    private float _orbitPitch = MathUtil.DegToRad * 25f;
    private float _flyYaw = MathUtil.DegToRad * 35f;
    private float _flyPitch = MathUtil.DegToRad * 25f;
    private float _flySpeed = 4f;
    private float _lastFrameDelta = 1f / 60f;
    private bool _flyInitialized;
    private Vector3 _flyPosition;
    private float _orbitDistance = float.Parse(Environment.GetEnvironmentVariable("ENGINE_ORBIT") ?? "9", System.Globalization.CultureInfo.InvariantCulture);
    private readonly List<GameObject> _rotatingObjects = [];
    private AssetDatabase? _assets;
    private Engine.Scene.Scene? _scene;
    private GameObject? _cameraObject;
    private string? _screenshotPath;
    private ulong _screenshotFrame = 90;
    private FrameBenchmark? _vehicleBenchmark;
    private long _benchmarkStart;
    private int _benchmarkFrames;
    private readonly int _benchmarkWarmupFrames = ParseBenchmarkWarmupFrames();
    private bool _benchmarkReported;
    private bool _benchmarkPlayStarted;
    private double _benchmarkSyncMilliseconds;
    private double _benchmarkWaitMilliseconds;
    private double _benchmarkRecordMilliseconds;
    private double _benchmarkUploadMilliseconds;
    private double _benchmarkLightMilliseconds;
    private double _benchmarkPrepareMilliseconds;
    private double _benchmarkDescriptorMilliseconds;
    private double _benchmarkGraphMilliseconds;
    private double _benchmarkSubmitMilliseconds;
    private double _benchmarkGraphCommandMilliseconds;
    private double _benchmarkGraphOverheadMilliseconds;
    private readonly Dictionary<string, double> _benchmarkCpuPassMilliseconds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _benchmarkModuleMilliseconds = new(StringComparer.Ordinal);
    private Application? _application;
    private readonly Dictionary<string, double> _benchmarkGpuMilliseconds = new(StringComparer.Ordinal);
    private long _benchmarkGpuFrame = -1;
    private int _benchmarkGpuFrames;

    private static int ParseBenchmarkWarmupFrames() =>
        int.TryParse(Environment.GetEnvironmentVariable("ENGINE_BENCH_WARMUP_FRAMES"), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out int warmupFrames)
            ? Math.Clamp(warmupFrames, 0, int.MaxValue - 181)
            : 60;

    public string Name => "Editor";

    public void SetApplication(Application application) => _application = application;

    public void SetEditor(EditorModule editor)
    {
        _editor = editor;
        editor.Physics = physics;
        editor.ProjectOpenRequested += OnProjectOpenRequested;
        editor.SceneHost.ActiveSceneChanged += (_, args) =>
        {
            if (args.Current is not null)
            {
                if (args.Previous is not null && !ReferenceEquals(args.Previous, args.Current))
                {
                    scripting.DetachScene(args.Previous);
                    behaviours.DetachScene(args.Previous);
                }
                _scene = args.Current;
                _cameraObject = null;
                physics.AttachScene(args.Current);
                behaviours.AttachScene(args.Current);
                scripting.AttachScene(args.Current);
            }
        };
    }

    private void OnProjectOpenRequested(string projectFilePath)
    {
        try
        {
            OpenProject(projectFilePath);
        }
        catch (Exception exception)
        {
            if (_editor?.Context is { } context)
                context.Error = $"Failed to open project: {exception.Message}";
            _log?.Error($"Failed to open project '{projectFilePath}': {exception}");
        }
    }

    private void OpenProject(string projectFilePath)
    {
        EditorModule editor = _editor!;
        if (!editor.CanSwitchProject)
            throw new InvalidOperationException("Stop play mode before switching projects.");
        using ProjectSwitchPreparation project = ProjectSwitchPreparation.Prepare(projectFilePath, scripting);
        AssetDatabase previousAssets = _assets!;
        string previousRoot = projectRoot;
        string? previousRendererRoot = renderer.ProjectRoot;
        string? previousShaderCache = renderer.ShaderCacheDirectory;
        string? previousCloudsCache = renderer.CloudsCacheDirectory;
        AssetDatabase nextAssets = new(_rhi!.Device, project.Root);
        try
        {
            nextAssets.Diagnostic += message => _log?.Warning(message);
            editor.SwitchProject(project, nextAssets, transaction => transaction.Step(() =>
            {
                projectRoot = project.Root;
                _assets = nextAssets;
                renderer.ProjectRoot = project.Root;
                renderer.ShaderCacheDirectory = Path.Combine(project.Root, "Cache", "Shaders");
                renderer.CloudsCacheDirectory = Path.Combine(project.Root, "Cache", "Clouds");
            }, () =>
            {
                projectRoot = previousRoot;
                _assets = previousAssets;
                renderer.ProjectRoot = previousRendererRoot;
                renderer.ShaderCacheDirectory = previousShaderCache;
                renderer.CloudsCacheDirectory = previousCloudsCache;
            }));
        }
        catch
        {
            ReleaseProjectAssets(nextAssets);
            throw;
        }
        _cameraObject = null;
        _flyInitialized = false;
        ReleaseProjectAssets(previousAssets);
    }

    private void ReleaseProjectAssets(AssetDatabase assets)
    {
        try
        {
            _rhi?.WaitIdle();
            assets.Dispose();
        }
        catch (Exception exception)
        {
            _log?.Warning($"Could not release project assets: {exception.Message}");
        }
    }

    private void BindAssetResolvers()
    {
        renderer.MeshResolver = key => _assets!.LoadMesh(key);
        renderer.MeshRequestResolver = key => _assets!.RequestMesh(key);
        renderer.ClusterProxyResolver = mesh => _assets!.GetClusterProxyMesh(mesh);
        renderer.ClusterResidencyResolver = mesh => _assets!.TryRestoreClusters(mesh);
        renderer.MeshImportFailedResolver = key => _assets!.IsMeshImportFailed(key);
        renderer.SkinnedMeshRequestResolver = key => _assets!.RequestSkinnedMesh(key);
        renderer.SkinnedModelPartRequestResolver = (key, part) => _assets!.RequestSkinnedMesh(key, part);
        renderer.ModelPartRequestResolver = (key, part) => _assets!.RequestMesh(key, part);
        physics.MeshDataResolver = gameObject => _assets!.RequestPhysicsMesh(gameObject);
        physics.MeshLoadPending = gameObject => _assets!.IsPhysicsMeshPending(gameObject);
        physics.PlayerPrefabResolver = reference => PrefabAsset.Load(_assets!.Catalog.ResolvePath(reference), reference.Key);
        AnimationModelResolver.SkeletonResolver = key => _assets!.GetModelSkeleton(key);
        AnimationModelResolver.ClipResolver = (key, clip) => _assets!.GetClip(key, clip);
        AnimationModelResolver.LibraryResolver = (key, library) => _assets!.GetAnimationLibrary(key, library);
    }

    public void Initialize(IEngineContext context)
    {
        _context = context;
        _log = context.Logging.CreateLogger(Name);
        _window = context.Services.Resolve<IWindow>();
        _screenshotPath = options.ScreenshotPath;
        if (ulong.TryParse(Environment.GetEnvironmentVariable("ENGINE_SCREENSHOT_FRAME"), out ulong screenshotFrame) && screenshotFrame > 0)
            _screenshotFrame = screenshotFrame;
        scripting.AlwaysPlay = !options.Editor;
        scripting.GeometrySettingsChanged = settings => _assets?.ApplyVirtualizedGeometrySettings(settings);
        physics.SimulationActive = !options.Editor;
        behaviours.SimulationActive = !options.Editor;
        audio.SimulationActive = !options.Editor;
    }

    private void EnsureScene()
    {
        if (_scene is not null)
            return;
        _rhi = rhiModule.Instance;
        if (_rhi is null)
            return;
        IDevice device = _rhi.Device;

        _assets = new AssetDatabase(device, ResolveAssetsDirectory());

        string? scenePath = options.ScenePath;
        if (scenePath is null || !File.Exists(scenePath))
            scenePath = FindLastOpenedScene(projectRoot) ?? FindFirstScene(projectRoot);
        if (scenePath is not null)
        {
            _scene = Engine.Scene.SceneManager.Load(scenePath);
            if (Environment.GetEnvironmentVariable("ENGINE_BENCH") != "1" && Environment.GetEnvironmentVariable("ENGINE_MESH_BENCHMARK") != "1")
                WriteLastOpenedScene(projectRoot, scenePath);
        }
        else
        {
            _scene = new Engine.Scene.Scene("Untitled");
        }

        _cameraObject = _scene.EnumerateHierarchy().FirstOrDefault(gameObject => gameObject.GetComponent<Engine.Scene.Camera>() is not null);
        BindAssetResolvers();
        if (Environment.GetEnvironmentVariable("ENGINE_NOGI") == "1")
            renderer.GiMode = GlobalIlluminationMode.Off;
        if (Environment.GetEnvironmentVariable("ENGINE_SSGI") == "1")
            renderer.GiMode = GlobalIlluminationMode.ScreenSpace;
        if (Environment.GetEnvironmentVariable("ENGINE_RTGI") == "1")
            renderer.GiMode = GlobalIlluminationMode.RayTraced;
        if (Environment.GetEnvironmentVariable("ENGINE_NOREFL") == "1")
            renderer.RayTracingReflectionsEnabled = false;
        if (Environment.GetEnvironmentVariable("ENGINE_NOSHADOW") == "1")
            renderer.ShadowMode = ShadowMode.Off;
        if (Environment.GetEnvironmentVariable("ENGINE_RTSHADOWS") == "1")
            renderer.ShadowMode = ShadowMode.RayTraced;
        if (Enum.TryParse(Environment.GetEnvironmentVariable("ENGINE_RTQUALITY"), true, out RayTracingQualityPreset rtQuality))
        {
            renderer.RayTracingShadowQuality = rtQuality;
            renderer.RayTracingReflectionQuality = rtQuality;
            renderer.RayTracingGiQuality = rtQuality;
        }
        if (Environment.GetEnvironmentVariable("ENGINE_RTADAPTIVE") == "0")
            renderer.RayTracingAdaptiveQualityEnabled = false;
        if (int.TryParse(Environment.GetEnvironmentVariable("ENGINE_RTSAMPLES"), out int rtSamples))
            renderer.RayTracingSamples = rtSamples;
        if (Enum.TryParse(Environment.GetEnvironmentVariable("ENGINE_AA"), true, out AntialiasingMode antialiasingMode))
            renderer.Antialiasing = antialiasingMode;
        ProjectSettings editorSettings = ProjectSettings.Load(ProjectFilePath.Resolve(projectRoot));
        editorSettings.ApplyTo(renderer, _assets);
        if (Environment.GetEnvironmentVariable("ENGINE_NORT") == "1")
        {
            renderer.RayTracingEnabled = false;
            if (renderer.GiMode == GlobalIlluminationMode.RayTraced)
                renderer.GiMode = GlobalIlluminationMode.ScreenSpace;
            if (renderer.ShadowMode == ShadowMode.RayTraced)
                renderer.ShadowMode = ShadowMode.Cascaded;
        }
        Animation.Bridge = new AnimationScriptBridge();
        _assets.Diagnostic += message => _log!.Warning(message);
        _assets.TextureRetirementWithCompletion = renderer.RetireTexture;
        renderer.TextureResidencyRequested = _assets.RequestTextureResidency;
        renderer.TextureResolver = ResolveTexture;
        renderer.MaterialResolver = reference => _assets.Materials.Resolve(reference);
        renderer.MaterialRevisionResolver = () => _assets.Materials.Generation;
        renderer.TerrainPathResolver = reference => _assets.Catalog.ResolvePath(reference);
        renderer.TextureRevisionResolver = (reference, _) => _assets.GetTextureRevision(reference);
        renderer.ParticleSweepQuery = (origin, direction, distance, radius, layerMask, includeDynamic) =>
        {
            if (!physics.IsWorldInitialized || !physics.World.SweepSphere(origin, direction, distance, radius, out PhysicsSweepHit hit, layerMask: layerMask, includeDynamic: includeDynamic))
                return null;
            return new ParticleSweepHit(hit.Position, hit.Normal, hit.Distance);
        };
        Engine.Animation.FootIK.GroundProbe = (origin, direction, distance, radius) =>
        {
            if (!physics.IsWorldInitialized || !physics.World.SweepSphere(origin, direction, distance, radius, out PhysicsSweepHit hit))
                return null;
            return new Engine.Animation.IKProbeHit(hit.Position, hit.Normal, hit.Distance);
        };
        renderer.ParticleTriggerResolver = ResolveParticleTriggerShape;
        if (_editor is not null)
        {
            _editor.MaterialStore = _assets.Materials;
            _editor.ModelAssets = _assets;
        }
        renderer.AttachScene(_scene);
        physics.AttachScene(_scene);
        behaviours.AttachScene(_scene);
        scripting.AttachScene(_scene);
        audio.AttachScene(_scene);
        ui.AttachScene(_scene);
        _editor?.AttachScene(_scene, scenePath);
    }

    private string ResolveAssetsDirectory() => projectRoot;

    internal static string? FindLastOpenedScene(string projectRoot) => Engine.Editor.ProjectSettings.ReadLastScene(projectRoot);

    internal static void WriteLastOpenedScene(string projectRoot, string scenePath) =>
        Engine.Editor.ProjectSettings.WriteLastScene(projectRoot, scenePath);

    internal static string? FindFirstScene(string projectRoot)
    {
        try
        {
            return ProjectFiles.EnumerateFiles(projectRoot)
                .Where(file => Path.GetExtension(file).Equals(".scene", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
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
            MaterialTextureSlot.Height => TextureSemantic.Height,
            _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
        };
        try
        {
            return _assets.GetStreamedTexture(reference, semantic);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or ArgumentException)
        {
            _log?.Warning($"Texture '{reference}' could not be loaded: {exception.Message}");
            return null;
        }
    }

    public void Update(in FrameTime frameTime)
    {
        EnsureScene();
        _editor?.ProcessProjectOpenRequest();
        _assets?.AdvanceTextureStreaming();
        _assets?.PumpClusterUploads();
        if (_assets is not null)
            renderer.ExternalResourceRevision = _assets.TextureRevision;
        if (_scene is null)
            return;

        if (FrameBenchmark.Enabled && _editor is not null && !_benchmarkPlayStarted && _editor.PlayMode is { } play)
        {
            _benchmarkPlayStarted = true;
            _editor.BenchmarkGameExtent = new Size2D(options.Width, options.Height);
            play.EnterPlay();
        }
        if (FrameBenchmark.Enabled && _editor is not null)
            (_vehicleBenchmark ??= new()).Update(_scene, renderer, _rhi!, _application!, _log!, true, _window!.IsFocused);
        if (Environment.GetEnvironmentVariable("ENGINE_BENCH") == "1" && _editor is not null)
        {
            renderer.RayTracingEnabled = Environment.GetEnvironmentVariable("ENGINE_NORT") != "1";
            if (Environment.GetEnvironmentVariable("ENGINE_RTGI") == "1")
                renderer.GiMode = GlobalIlluminationMode.RayTraced;
            if (Enum.TryParse(Environment.GetEnvironmentVariable("ENGINE_RTQUALITY"), true, out RayTracingQualityPreset quality))
            {
                renderer.RayTracingReflectionQuality = quality;
                renderer.RayTracingGiQuality = quality;
            }
            renderer.RayTracingAdaptiveQualityEnabled = Environment.GetEnvironmentVariable("ENGINE_RTADAPTIVE") != "0";
            if (Environment.GetEnvironmentVariable("ENGINE_BENCHVIEWS") == "1")
            {
                renderer.SceneViewVisible = true;
                renderer.GameViewVisible = true;
            }
            if (Environment.GetEnvironmentVariable("ENGINE_BENCHPLAY") == "1" && !_benchmarkPlayStarted)
            {
                _benchmarkPlayStarted = true;
                _editor.PlayMode?.EnterPlay();
            }
        }
        HandleInput();
        UpdateCamera(frameTime);
        if (Environment.GetEnvironmentVariable("ENGINE_MESH_BENCHMARK") == "1" || Environment.GetEnvironmentVariable("ENGINE_BENCH") == "1")
        {
            _benchmarkFrames++;
            if (_benchmarkFrames == _benchmarkWarmupFrames + 1)
                _benchmarkStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_benchmarkFrames > _benchmarkWarmupFrames && _benchmarkFrames <= _benchmarkWarmupFrames + 180)
            {
                _benchmarkSyncMilliseconds += renderer.SceneSyncMilliseconds;
                _benchmarkWaitMilliseconds += renderer.FrameWaitMilliseconds;
                _benchmarkRecordMilliseconds += renderer.RenderCpuMilliseconds;
                _benchmarkUploadMilliseconds += renderer.UniformUploadMilliseconds;
                _benchmarkLightMilliseconds += renderer.LightUpdateMilliseconds;
                _benchmarkPrepareMilliseconds += renderer.DrawPrepareMilliseconds;
                _benchmarkDescriptorMilliseconds += renderer.DescriptorMilliseconds;
                _benchmarkGraphMilliseconds += renderer.GraphExecuteMilliseconds;
                _benchmarkSubmitMilliseconds += renderer.FrameSubmitMilliseconds;
                _benchmarkGraphCommandMilliseconds += renderer.GraphCommandMilliseconds;
                _benchmarkGraphOverheadMilliseconds += renderer.GraphOverheadMilliseconds;
                if (renderer.GraphPassMilliseconds is { } passMilliseconds)
                    foreach ((string name, double value) in passMilliseconds)
                        _benchmarkCpuPassMilliseconds[name] = _benchmarkCpuPassMilliseconds.GetValueOrDefault(name) + value;
                if (_application is { } application)
                    foreach ((string name, double value) in application.ModuleUpdateMilliseconds)
                        _benchmarkModuleMilliseconds[name] = _benchmarkModuleMilliseconds.GetValueOrDefault(name) + value;
                if (_rhi!.LatestGpuFrameTiming is { Incomplete: false } timing && timing.FrameNumber != _benchmarkGpuFrame)
                {
                    _benchmarkGpuFrame = timing.FrameNumber;
                    _benchmarkGpuFrames++;
                    foreach (GpuPassTiming pass in timing.Passes)
                        _benchmarkGpuMilliseconds[pass.Name] = _benchmarkGpuMilliseconds.GetValueOrDefault(pass.Name) + pass.Milliseconds;
                }
            }
            if (_benchmarkFrames == _benchmarkWarmupFrames + 181 && !_benchmarkReported)
            {
                double milliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(_benchmarkStart).TotalMilliseconds / 180;
                if (_log is { } logger)
                {
                    logger.Information($"RT configuration: enabled {renderer.RayTracingEnabled}, GI {renderer.GiMode}, reflections {renderer.RayTracingReflectionsEnabled}, quality {renderer.RayTracingReflectionQuality}/{renderer.RayTracingGiQuality}, adaptive {renderer.RayTracingAdaptiveQualityEnabled}, scale {renderer.RayTracingResolutionScale}, samples {renderer.RayTracingSamples}, stage changes {renderer.RtStageChangeCount}, trace skips {renderer.RtTraceSkipCount}, TLAS builds/updates {renderer.RtTopLevelBuilds}/{renderer.RtTopLevelUpdates}, dynamic geometry {renderer.RayTracingDynamicGeometry}, BLAS refits {renderer.RtBottomLevelRefits}, skin draws {renderer.SkinnedDrawCount}");
                    logger.Information($"Benchmark averages: sync {_benchmarkSyncMilliseconds / 180:F2} ms, wait {_benchmarkWaitMilliseconds / 180:F2} ms, record {_benchmarkRecordMilliseconds / 180:F2} ms, uniforms/uploads {_benchmarkUploadMilliseconds / 180:F2} ms");
                    logger.Information($"CPU phases: lights {_benchmarkLightMilliseconds / 180:F2} ms, draw prepare {_benchmarkPrepareMilliseconds / 180:F2} ms, descriptors {_benchmarkDescriptorMilliseconds / 180:F2} ms, graph record {_benchmarkGraphMilliseconds / 180:F2} ms (passes {_benchmarkGraphCommandMilliseconds / 180:F2}, overhead {_benchmarkGraphOverheadMilliseconds / 180:F2}), submit {_benchmarkSubmitMilliseconds / 180:F2} ms, extents {renderer.RenderExtent.Width}x{renderer.RenderExtent.Height} / game {renderer.GameRenderExtent.Width}x{renderer.GameRenderExtent.Height}");
                    foreach ((string name, double total) in _benchmarkGpuMilliseconds.OrderByDescending(pair => pair.Value))
                        logger.Information($"GPU {name}: {total / Math.Max(_benchmarkGpuFrames, 1):F3} ms");
                    foreach ((string name, double total) in _benchmarkCpuPassMilliseconds.OrderByDescending(pair => pair.Value).Take(10))
                        logger.Information($"CPU pass {name}: {total / 180:F3} ms");
                    foreach ((string name, double total) in _benchmarkModuleMilliseconds.OrderByDescending(pair => pair.Value))
                        logger.Information($"CPU module {name}: {total / 180:F3} ms");
                    logger.Information($"Particles: live {renderer.ParticleCount}, draws {renderer.ParticleDrawCount}");
                    logger.Information($"Mesh benchmark: source {renderer.SceneSourceVertexCount} vertices/{renderer.SceneSourceTriangleCount} triangles; submitted Scene/Game/Shadow {renderer.SceneDrawnTriangleCount}/{renderer.GameDrawnTriangleCount}/{renderer.ShadowDrawnTriangleCount} triangles; views {renderer.SceneViewVisible}/{renderer.GameViewVisible}, drawn {renderer.DrawnObjects}, culled {renderer.CulledObjects}; {milliseconds:F2} ms/frame, {1000 / milliseconds:F2} FPS; sync {renderer.SceneSyncMilliseconds:F2} ms, wait {renderer.FrameWaitMilliseconds:F2} ms, record {renderer.RenderCpuMilliseconds:F2} ms; import/cache {_assets!.LastMeshImportMilliseconds:F2} ms, cache hit {_assets.LastMeshCacheHit}; upload {_assets.LastMeshUploadMilliseconds:F2} ms; virtualized geometry {(renderer.VirtualizedGeometry.Enabled ? "on" : "off")}, preset {renderer.VirtualizedGeometry.Preset}, {renderer.VirtualizedGeometry.MaxPixelsPerEdge:F2} px/edge");
                    logger.Information($"Virtualized geometry pass: {(renderer.VirtualGeometryActive ? "active" : "inactive")}, items {renderer.VirtualGeometryDrawnItems}, clusters {renderer.VirtualGeometryVisibleClusters}, triangles {renderer.VirtualGeometryDrawnTriangles}");
                    logger.Information($"Cluster DAGs: sets {_assets.ClusterSetCount} uploaded {_assets.UploadedClusterSets}, building {_assets.GeneratingClusterBuilds}, pending upload {_assets.PendingClusterUploads}, build {_assets.LastClusterBuildMilliseconds:F1} ms, cache hits/misses {_assets.ClusterCacheHits}/{_assets.ClusterCacheMisses}, resident {_assets.ResidentClusterBytes / (1024.0 * 1024.0):F1} MiB, pool {_assets.StreamingPoolBytes / (1024.0 * 1024.0):F0} MiB, evicted {_assets.EvictedClusterSets}");
                }
                _benchmarkReported = true;
                if (options.Frames <= 0)
                    _context!.RequestExit();
            }
        }

        for (int i = 0; i < _rotatingObjects.Count; i++)
        {
            GameObject gameObject = _rotatingObjects[i];
            gameObject.Transform.LocalRotation =
                Quaternion.FromAxisAngle(Vector3.Up, frameTime.TotalTime * 0.8f) *
                Quaternion.FromAxisAngle(Vector3.Right, frameTime.TotalTime * 0.3f);
            if (i == 1)
            {
                float angle = frameTime.TotalTime * 0.6f;
                gameObject.Transform.Position = new Vector3(
                    -2.6f + MathF.Sin(angle) * 0.4f,
                    0.4f + MathF.Sin(angle * 1.7f) * 0.5f,
                    0.8f + MathF.Cos(angle) * 0.4f);
            }
        }

        if (options.Frames > 0 && frameTime.FrameIndex >= (ulong)options.Frames)
            _context!.RequestExit();

        if (_screenshotPath is not null && frameTime.FrameIndex >= (ulong)_screenshotFrame && renderer.DebugPresentTexture is { } screenshotTexture)
        {
            _rhi!.WaitIdle();
            byte[]? pixels = _rhi.ReadTexturePixels(screenshotTexture, renderer.DebugPresentLayout);
            if (pixels is not null)
            {
                WritePpm(_screenshotPath, (int)screenshotTexture.Width, (int)screenshotTexture.Height, pixels);
                _log!.Information($"Screenshot saved to {Path.GetFullPath(_screenshotPath)}");
            }
            _screenshotPath = null;
            _context!.RequestExit();
        }
    }

    private void HandleInput()
    {
        if (_editor is null && _window!.Keyboard.IsPressed(KeyCode.Escape))
            _context!.RequestExit();

        bool editorMode = _editor is not null;
        bool viewportOwnsMouse = editorMode && (!_editor!.ViewportHovered || _editor.SceneViewMouseCaptured);

        if (editorMode)
        {
            HandleFlyInput();
            return;
        }

        IWindow window = _window!;
        if (!viewportOwnsMouse && (window.Mouse.IsDown(MouseButton.Right) || window.Mouse.IsDown(MouseButton.Left)))
        {
            if (!_mouseCaptured)
            {
                _mouseCaptured = true;
                _lastMousePosition = window.Mouse.Position;
            }
            Vector2 delta = window.Mouse.Position - _lastMousePosition;
            _orbitYaw -= delta.X * 0.005f;
            _orbitPitch = MathUtil.Clamp(_orbitPitch - delta.Y * 0.005f, -MathUtil.HalfPi + 0.1f, MathUtil.HalfPi - 0.1f);
            _lastMousePosition = window.Mouse.Position;
        }
        else
        {
            _mouseCaptured = false;
        }
        if (!viewportOwnsMouse && window.Mouse.ScrollDelta.Y != 0f)
            _orbitDistance = MathUtil.Clamp(_orbitDistance - window.Mouse.ScrollDelta.Y * 0.7f, 3f, 30f);
    }

    private void HandleFlyInput()
    {
        if (_editor!.IsPlayModeActive)
        {
            _mouseCaptured = false;
            return;
        }
        IWindow window = _window!;
        bool overScene = _editor.ViewportHovered;
        bool sceneFocused = _editor.SceneViewFocused;
        bool hasSceneInput = overScene && _editor.ApplicationFocused;
        bool canUseKeyboard = _editor.ApplicationFocused && sceneFocused && !_editor.WantTextInput;
        KeyboardState keyboard = window.Keyboard;
        MouseState mouse = window.Mouse;
        bool looking = _editor.ApplicationFocused
            && mouse.IsDown(MouseButton.Right)
            && (_mouseCaptured || (overScene && sceneFocused && !_editor.SceneViewMouseCaptured));

        if (looking)
        {
            if (!_mouseCaptured)
            {
                _mouseCaptured = true;
                _cursorRestorePosition = mouse.Position;
                window.CursorMode = CursorMode.Disabled;
                window.ResetMouseDelta();
            }
            _editor.SetMousePositionOverride(_editor.SceneViewCenter);
            Vector2 delta = mouse.Delta;
            _flyYaw -= delta.X * 0.004f;
            _flyPitch = MathUtil.Clamp(_flyPitch - delta.Y * 0.004f, -MathUtil.HalfPi + 0.05f, MathUtil.HalfPi - 0.05f);
        }
        else if (_mouseCaptured)
        {
            _mouseCaptured = false;
            window.CursorMode = CursorMode.Normal;
            window.SetCursorPosition(_cursorRestorePosition);
            window.ResetMouseDelta();
            _editor.SetMousePositionOverride(null);
        }
        else
        {
            _editor.SetMousePositionOverride(null);
            if (window.CursorMode != CursorMode.Normal)
                window.CursorMode = CursorMode.Normal;
        }

        if (!hasSceneInput)
            return;

        if (mouse.ScrollDelta.Y != 0f && !_editor.SceneViewMouseCaptured && !_editor.WantCaptureMouse)
            _flySpeed = MathUtil.Clamp(_flySpeed + mouse.ScrollDelta.Y * 0.5f, 0.5f, 40f);
        if (!canUseKeyboard)
            return;

        float speed = _flySpeed * (keyboard.IsDown(KeyCode.LeftShift) ? 3f : 1f);
        Quaternion rotation = EulerToQuaternion(_flyYaw, _flyPitch);
        Vector3 forward = rotation.Rotate(Vector3.Forward);
        Vector3 right = rotation.Rotate(Vector3.Right);
        Vector3 up = Vector3.UnitY;
        Vector3 movement = Vector3.Zero;
        if (keyboard.IsDown(KeyCode.W))
            movement += forward;
        if (keyboard.IsDown(KeyCode.S))
            movement -= forward;
        if (keyboard.IsDown(KeyCode.A))
            movement -= right;
        if (keyboard.IsDown(KeyCode.D))
            movement += right;
        if (keyboard.IsDown(KeyCode.E))
            movement += up;
        if (keyboard.IsDown(KeyCode.Q))
            movement -= up;
        if (movement.Length > MathUtil.Epsilon)
            _flyPosition += movement.Normalized * speed * _lastFrameDelta;

    }

    private static Quaternion EulerToQuaternion(float yaw, float pitch)
    {
        return Quaternion.FromAxisAngle(Vector3.UnitY, yaw)
            * Quaternion.FromAxisAngle(Vector3.UnitX, pitch);
    }

    private void UpdateCamera(FrameTime frameTime)
    {
        _lastFrameDelta = frameTime.DeltaTime;
        _orbitYaw += _orbitSpin * frameTime.DeltaTime;
        _cameraObject = _scene?.EnumerateHierarchy().FirstOrDefault(gameObject => gameObject.GetComponent<Engine.Scene.Camera>() is not null);
        Transform? cameraTransform = _cameraObject?.Transform;
        if (_editor is not null)
        {
            if (!_flyInitialized)
            {
                _flyInitialized = true;
                _flyPosition = cameraTransform?.Position ?? new Vector3(0f, 2.5f, 8f);
                _flyYaw = MathUtil.DegToRad * 35f;
                _flyPitch = -MathUtil.DegToRad * 25f;
            }
            renderer.EditorCamera.Position = _flyPosition;
            renderer.EditorCamera.Rotation = EulerToQuaternion(_flyYaw, _flyPitch);
            Size2D editorExtent = renderer.ViewTexture is not null
                ? new Size2D((int)renderer.ViewTexture.Width, (int)renderer.ViewTexture.Height)
                : _window!.ClientSize;
            renderer.EditorCamera.AspectRatio = (float)editorExtent.Width / Math.Max(1, editorExtent.Height);
        }
        else if (Environment.GetEnvironmentVariable("ENGINE_STATICCAMERA") != "1" && cameraTransform is not null && !_cameraObject!.Components.OfType<Script>()
            .Any(script => script.IsActiveInHierarchy && script.Instance is ScriptBehaviour { IsActive: true }))
        {
            float cosPitch = MathF.Cos(_orbitPitch);
            Vector3 orbitPosition = new(
                MathF.Sin(_orbitYaw) * cosPitch * _orbitDistance,
                MathF.Sin(_orbitPitch) * _orbitDistance,
                MathF.Cos(_orbitYaw) * cosPitch * _orbitDistance + 0.8f);
            cameraTransform.Position = orbitPosition;
            cameraTransform.LookAt(new Vector3(0f, 0.8f, 0f), Vector3.Up);
        }

        Size2D viewExtent = renderer.ViewTexture is not null ? new Size2D((int)renderer.ViewTexture.Width, (int)renderer.ViewTexture.Height) : _window!.ClientSize;
        renderer.Camera.AspectRatio = (float)viewExtent.Width / Math.Max(1, viewExtent.Height);
    }

    private static void WritePpm(string path, int width, int height, byte[] bgraPixels)
    {
        using FileStream stream = File.Create(path);
        using BinaryWriter writer = new(stream);
        writer.Write(System.Text.Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n"));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                writer.Write(bgraPixels[index + 2]);
                writer.Write(bgraPixels[index + 1]);
                writer.Write(bgraPixels[index]);
            }
        }
    }

    public void Shutdown()
    {
        _rhi?.WaitIdle();
        _assets?.Dispose();
        _assets = null;
        _log?.Information("Editor stopped");
    }
}
