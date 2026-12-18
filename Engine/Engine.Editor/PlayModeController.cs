namespace Engine.Editor;

using Engine.Editor.Documents;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;
using Engine.Core;
using Engine.Scripting;

public enum EditorPlayState
{
    Stopped,
    Playing,
    Paused,
}

public sealed class PlayModeController : IDisposable
{
    private readonly EditorContext _context;
    private readonly ScriptingModule? _scripts;
    private readonly Engine.Physics.PhysicsModule? _physics;
    private readonly Engine.Scene.SceneBehavioursModule? _behaviours;
    private readonly Engine.Audio.AudioModule? _audio;
    private (Engine.Scripting.AudioMixer Mixer, float Volume)[]? _editMixerVolumes;
    private float _editMasterVolume;
    private SceneModel? _editScene;
    private SceneModel? _playScene;
    private IEnumerator<(string Label, float Fraction)>? _startup;
    private long _startupTimestamp;
    private float _editTimeScale = 1f;
    private bool _suppressSceneWatch;
    private (SceneLoadRequest Request, string Path)? _sceneTransition;
    private readonly MainThreadDispatcher _loadDispatcher = new();
    private CancellationTokenSource? _transitionCancellation;
    private Task<SceneModel>? _transitionLoad;
    private bool _transitionShown;
    private EditorSceneAssetSource? _transitionAssets;
    private readonly Engine.Rendering.RendererModule? _renderer;


    public (string Label, float Fraction)? StartupProgress { get; private set; }
    public TimeSpan StartupElapsed => StartupProgress.HasValue
        ? System.Diagnostics.Stopwatch.GetElapsedTime(_startupTimestamp) : TimeSpan.Zero;

    public EditorPlayState State { get; private set; } = EditorPlayState.Stopped;

    public event EventHandler? StateChanged;

    private readonly Func<IReadOnlyList<long>?>? _layerMasksProvider;

    public PlayModeController(EditorContext context, ScriptingModule? scripts, Engine.Physics.PhysicsModule? physics = null, Engine.Scene.SceneBehavioursModule? behaviours = null, Func<IReadOnlyList<long>?>? layerMasksProvider = null, Engine.Audio.AudioModule? audio = null, Engine.Rendering.RendererModule? renderer = null)
    {
        _renderer = renderer;
        _layerMasksProvider = layerMasksProvider;
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _scripts = scripts;
        _physics = physics;
        _behaviours = behaviours;
        _audio = audio;
        _context.Document.SceneChanged += OnDocumentSceneChanged;
    }

    public void EnterPlay()
    {
        RequestEnterPlay();
        while (_startup is not null)
            AdvanceStartup();
    }

    public void RequestEnterPlay()
    {
        if (State != EditorPlayState.Stopped || _startup is not null || _context.Document.IsEditingPrefab)
            return;
        _startupTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        _startup = EnterPlayStages().GetEnumerator();
        AdvanceStartup();
    }

    internal void AdvanceStartup()
    {
        if (_startup is null)
        {
            ProcessSceneTransition();
            return;
        }
        try
        {
            if (_startup.MoveNext())
            {
                StartupProgress = _startup.Current;
                return;
            }
            ClearStartup();
        }
        catch (Exception exception)
        {
            ClearStartup();
            ExitAttachedScene();
            _context.Error = $"Play Mode startup failed: {exception.Message}";
        }
    }

    private void ClearStartup()
    {
        StartupProgress = null;
        _startup?.Dispose();
        _startup = null;
    }

    private IEnumerable<(string Label, float Fraction)> EnterPlayStages()
    {
        yield return ("Applying project settings", 0.1f);
        if (_physics is not null && _layerMasksProvider is not null)
        {
            IReadOnlyList<long>? masks = _layerMasksProvider();
            if (masks is not null)
                _physics.SetLayerMasks(masks);
        }
        yield return ("Cloning the scene", 0.3f);
        SceneDocument document = _context.Document;
        _editScene = document.Scene;
        _editTimeScale = Engine.Scripting.Time.TimeScale;
        _editMixerVolumes = _audio?.Mixers.Select(mixer => (mixer, mixer.Volume)).ToArray();
        _editMasterVolume = _audio?.MasterVolume ?? 1f;
        SceneModel playScene = _editScene.Clone(CloneIdPolicy.PreserveIds);
        _playScene = playScene;
        foreach (Engine.Rendering.Terrain terrain in playScene.AllComponents.OfType<Engine.Rendering.Terrain>())
        {
            if (terrain.HeightDataAsset.IsEmpty || terrain.StreamingDistance > 0)
                continue;
            using Stream stream = VirtualFileSystem.OpenRead(_context.Materials.ResolvePath(terrain.HeightDataAsset));
            terrain.LoadData(stream);
        }
        yield return ("Attaching the play scene", 0.55f);
        document.EnterPlayMode(playScene);
        yield return ("Starting scripts and simulation", 0.8f);
        playScene.SceneLoader = RequestSceneTransition;
        playScene.BeginRuntime();
        _scripts?.BeginPlay(playScene);
        if (_physics is not null)
            _physics.SimulationActive = true;
        if (_behaviours is not null)
            _behaviours.SimulationActive = true;
        if (_audio is not null)
            _audio.SimulationActive = true;
        State = EditorPlayState.Playing;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool RequestSceneTransition(SceneLoadRequest request)
    {
        if (State != EditorPlayState.Playing || _sceneTransition is not null || _playScene is null || string.IsNullOrWhiteSpace(request.Path))
            return false;
        string resolved = _context.Materials.ResolvePath(new AssetReference(request.Path));
        if (!File.Exists(resolved))
        {
            request.Failed?.Invoke($"Scene not found: {request.Path}");
            return false;
        }
        _playScene.Loading.Begin();
        _transitionShown = false;
        _sceneTransition = (request, resolved);
        return true;
    }

    private void ProcessSceneTransition()
    {
        if (_sceneTransition is not { } transition || _playScene is null)
            return;
        if (!_transitionShown)
        {
            _transitionShown = true;
            return;
        }
        if (_transitionLoad is null)
        {
            _transitionCancellation = new CancellationTokenSource();
            SceneModel current = _playScene;
            _transitionAssets = new EditorSceneAssetSource(_context.ModelAssets, current, _renderer, _audio);
            _transitionLoad = SceneManager.LoadAsync(transition.Path,
                _transitionAssets, _loadDispatcher,
                current.ComponentRegistry, progress: new LoadProgressRelay(current.Loading),
                cancellationToken: _transitionCancellation.Token);
        }
        _loadDispatcher.Process();
        if (!_transitionLoad.IsCompleted)
            return;
        _sceneTransition = null;
        Task<SceneModel> load = _transitionLoad;
        _transitionLoad = null;
        _transitionCancellation?.Dispose();
        _transitionCancellation = null;
        try
        {
            SceneModel previous = _playScene;
            SceneModel next = load.GetAwaiter().GetResult();
            next.Loading = previous.Loading;
            transition.Request.Prepare?.Invoke(next);
            previous.MoveDontDestroyOnLoadTo(next);
            _scripts?.DetachScene(previous);
            _behaviours?.DetachScene(previous);
            _physics?.DetachScene(previous);
            _audio?.DetachScene(previous);
            previous.SceneLoader = null;
            previous.EndRuntime();
            next.SceneLoader = RequestSceneTransition;
            next.BeginRuntime();
            transition.Request.Completed?.Invoke();
            _playScene = next;
            _suppressSceneWatch = true;
            try
            {
                _context.Document.ReplacePlayScene(next);
            }
            finally
            {
                _suppressSceneWatch = false;
            }
            _scripts?.BeginPlay(next);
            next.Loading.End();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _playScene?.Loading.End();
            transition.Request.Failed?.Invoke(exception.Message);
            _context.Error = $"Scene transition failed: {exception.Message}";
        }
        finally
        {
            _transitionAssets?.Dispose();
            _transitionAssets = null;
        }
    }

    private sealed class LoadProgressRelay(SceneLoadingState state) : IProgress<SceneLoadProgress>
    {
        public void Report(SceneLoadProgress progress) => state.Report(progress);
    }

    public void ExitPlay()
    {
        if (State == EditorPlayState.Stopped && _startup is null)
            return;
        ClearStartup();
        _sceneTransition = null;
        _transitionCancellation?.Cancel();
        _transitionCancellation?.Dispose();
        _transitionCancellation = null;
        _transitionLoad = null;
        _transitionAssets?.Dispose();
        _transitionAssets = null;
        _playScene?.Loading.End();
        ExitAttachedScene();
    }

    private void ExitAttachedScene()
    {
        if (_playScene is null || _editScene is null || !ReferenceEquals(_context.Document.Scene, _playScene))
        {
            _playScene?.EndRuntime();
            Engine.Core.Networking.SteamPlatform.Shutdown();
            RestoreMixerVolumes();
            _playScene = null;
            _editScene = null;
            return;
        }
        _suppressSceneWatch = true;
        try
        {
            _context.Document.Scene.SceneLoader = null;
            _scripts?.EndPlay(_context.Document.Scene);
            _behaviours?.DetachScene(_playScene);
            _physics?.DetachScene(_playScene);
            _audio?.DetachScene(_playScene);
            _playScene.EndRuntime();
            Engine.Core.Networking.SteamPlatform.Shutdown();
            _context.Document.ExitPlayMode(_editScene!);
            if (_physics is not null)
                _physics.SimulationActive = false;
            if (_behaviours is not null)
                _behaviours.SimulationActive = false;
            if (_audio is not null)
            {
                _audio.StopAll();
                _audio.SimulationActive = false;
            }
        }
        finally
        {
            RestoreMixerVolumes();
            _suppressSceneWatch = false;
        }
        _playScene = null;
        _editScene = null;
        if (_scripts is not null)
            Engine.Scripting.Time.TimeScale = _editTimeScale;
        State = EditorPlayState.Stopped;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnDocumentSceneChanged(object? sender, SceneChangedEventArgs args)
    {
        if (_suppressSceneWatch || (State == EditorPlayState.Stopped && _startup is null)
            || (_playScene is not null && ReferenceEquals(args.Current, _playScene)))
            return;
        if (State == EditorPlayState.Stopped && _playScene is null)
        {
            ClearStartup();
            return;
        }
        ClearStartup();
        _scripts?.EndPlay(_playScene!);
        _playScene?.EndRuntime();
        Engine.Core.Networking.SteamPlatform.Shutdown();
        if (_physics is not null)
            _physics.SimulationActive = false;
        if (_behaviours is not null)
            _behaviours.SimulationActive = false;
        if (_audio is not null)
        {
            _audio.StopAll();
            _audio.SimulationActive = false;
        }
        RestoreMixerVolumes();
        _playScene = null;
        _editScene = null;
        if (_scripts is not null)
            Engine.Scripting.Time.TimeScale = _editTimeScale;
        State = EditorPlayState.Stopped;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RestoreMixerVolumes()
    {
        if (_editMixerVolumes is null)
            return;
        foreach (var (mixer, volume) in _editMixerVolumes)
            mixer.Volume = volume;
        if (_audio is not null)
            _audio.MasterVolume = _editMasterVolume;
        _editMixerVolumes = null;
    }

    public void TogglePlay()
    {
        if (State == EditorPlayState.Stopped && _startup is null)
            RequestEnterPlay();
        else
            ExitPlay();
    }

    public void TogglePause()
    {
        if (State == EditorPlayState.Playing)
            Pause();
        else if (State == EditorPlayState.Paused)
            Resume();
    }

    public void Pause()
    {
        if (State != EditorPlayState.Playing)
            return;
        _scripts?.Pause();
        if (_physics is not null)
            _physics.SimulationActive = false;
        if (_behaviours is not null)
            _behaviours.SimulationActive = false;
        if (_audio is not null)
            _audio.SimulationActive = false;
        State = EditorPlayState.Paused;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        if (State != EditorPlayState.Paused)
            return;
        _scripts?.Resume();
        if (_physics is not null)
            _physics.SimulationActive = true;
        if (_behaviours is not null)
            _behaviours.SimulationActive = true;
        if (_audio is not null)
            _audio.SimulationActive = true;
        State = EditorPlayState.Playing;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Step()
    {
        if (State != EditorPlayState.Paused)
            return;
        FrameTime frameTime = _scripts?.LastFrameTime ?? new FrameTime(1f / 60f, 1f / 60f, 0f, 1f / 60f, 0);
        _physics?.SimulateOnce(frameTime);
        _scripts?.Step();
    }

    public void Dispose()
    {
        if (_startup is not null || _sceneTransition is not null)
            ExitPlay();
        _transitionAssets?.Dispose();
        _context.Document.SceneChanged -= OnDocumentSceneChanged;
    }
}
