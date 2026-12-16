using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Audio;

public sealed partial class AudioModule : IUpdatableModule, IDisposable, Engine.Scripting.IAudioClipLoader, Engine.Scripting.IAudioMixerProvider
{
    public const string LogCategory = "Audio";

    private sealed class Voice
    {
        public AudioSource Source = null!;
        public uint Handle;
        public uint Buffer;
        public string ClipPath = string.Empty;
        public bool Started;
        public bool Woken;
        public bool SimulationPaused;
        public bool UserPaused;
        public bool HasPose;
        public bool Procedural;
        public bool ProceduralSpatial;
        public int ProceduralChannels = 1;
        public int ProceduralSampleRate = 44100;
        public int ProceduralChunkFrames = 512;
        public uint[] ProceduralBuffers = [];
        public float[] ProceduralFloatScratch = [];
        public bool UnderrunReported;
        public bool AwaitingClip;
        public Vector3 PreviousPosition;
    }

    private sealed class ClipEntry
    {
        public AudioClip? Clip;
        public uint Buffer;
        public bool Failed;
        public string? Error;
        public (long Length, long Ticks)? Stamp;
        public int Users;
        public long Bytes;
        public long LastUsed;
        public long NextStampCheck;
        public bool Decoding;
    }

    private sealed class DecodeResult
    {
        public AudioClip? Clip;
        public string? Error;
        public (long Length, long Ticks)? Stamp;
    }

    private sealed class PendingDecode
    {
        public required ClipEntry Entry;
        public required string Path;
        public required Task<DecodeResult> Task;
    }

    internal delegate AudioClip? ClipDecoder(string path, out string? error);

    private string _projectRoot;
    private readonly ClipDecoder _decode;
    private readonly IAudioBackend? _injectedBackend;
    private readonly Dictionary<AudioSource, Voice> _voices = [];
    private readonly Dictionary<string, ClipEntry> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PendingDecode> _decoding = [];
    private readonly SemaphoreSlim _decodeGate = new(2, 2);
    private int _decodeGeneration;
    private IAudioBackend? _backend;
    private ILogger? _log;
    private Scene.Scene? _scene;
    private bool _initialized;
    private bool _disposed;
    private bool _enabled = true;
    private bool _simulationActive;
    private bool _listenerWarningIssued;
    private bool _listenerVelocityValid;
    private float _masterVolume = 1f;
    private long _decodedBytes;
    private Vector3 _listenerPosition;

    public AudioModule(string projectRoot = "")
        : this(projectRoot, null)
    {
    }

    internal AudioModule(string projectRoot, IAudioBackend? backend, ClipDecoder? decoder = null)
    {
        _projectRoot = Path.GetFullPath(projectRoot.Length == 0 ? Directory.GetCurrentDirectory() : projectRoot);
        _injectedBackend = backend;
        _decode = decoder ?? AudioClipLoader.Load;
    }

    public string Name => "Audio";

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;
            _enabled = value;
            if (!value)
                StopAll();
        }
    }

    public bool SimulationActive
    {
        get => _simulationActive;
        set
        {
            if (_simulationActive == value)
                return;
            _simulationActive = value;
            ApplySimulationState();
        }
    }

    public float MasterVolume
    {
        get => _masterVolume;
        set => _masterVolume = Math.Clamp(value, 0f, 1f);
    }

    public long DecodedMemoryBudget { get; set; } = 1L << 30;

    public long DecodedBytes => _decodedBytes;

    public void Preload(string clip)
    {
        string path = ResolveClipPath(clip);
        if (path.Length == 0)
            return;
        EnsureDecoding(path);
    }

    public bool IsClipReady(string clip)
    {
        string path = ResolveClipPath(clip);
        return path.Length > 0
            && _clips.TryGetValue(path, out ClipEntry? entry)
            && entry.Clip is not null;
    }

    public bool IsClipPreloadComplete(string clip)
    {
        if (!_initialized || _disposed || !_enabled || _backend is not { IsAvailable: true })
            return true;
        string path = ResolveClipPath(clip);
        return path.Length == 0 || _clips.TryGetValue(path, out ClipEntry? entry) && (entry.Clip is not null || entry.Failed);
    }

    public bool PrepareClip(string clip)
    {
        if (!_initialized || _disposed || !_enabled || _backend is not { IsAvailable: true })
            return true;
        string path = ResolveClipPath(clip);
        if (path.Length == 0)
            return true;
        ClipEntry entry = GetClipEntry(path);
        if (entry.Failed)
            return true;
        if (entry.Clip is null)
            return false;
        if (entry.Buffer == 0)
        {
            entry.Buffer = _backend.CreateBuffer();
            if (entry.Buffer == 0)
                throw new InvalidOperationException($"Audio buffer for '{clip}' could not be created.");
            try
            {
                _backend.UploadBuffer(entry.Buffer, entry.Clip);
            }
            catch
            {
                DeleteClipBuffer(entry);
                throw;
            }
        }
        return true;
    }

    public float? GetClipDuration(string clip)
    {
        string path = ResolveClipPath(clip);
        if (path.Length == 0)
            return null;
        return GetClipEntry(path).Clip is { } decoded ? (float)decoded.Duration.TotalSeconds : null;
    }

    public bool IsAvailable => _backend is { IsAvailable: true };

    public string? DeviceName => _backend?.DeviceName;

    public int ActiveVoiceCount => _voices.Count;

    public void Initialize(IEngineContext context)
    {
        _log = context.Logging.CreateLogger(LogCategory);
        LoadMixers();
        ComponentRegistry.RegisterGlobal(() => new AudioSource());
        ComponentRegistry.RegisterGlobal(() => new AudioListener());

        if (_injectedBackend is not null)
        {
            _backend = _injectedBackend;
        }
        else if (Environment.GetEnvironmentVariable("ENGINE_NOAUDIO") != "1")
        {
            OpenAlAudioBackend backend = new();
            if (backend.IsAvailable)
            {
                _backend = backend;
            }
            else
            {
                string reason = backend.TakeError() ?? "unknown error";
                _log.Warning($"Audio playback is disabled: {reason}");
                backend.Dispose();
            }
        }

        Engine.Scripting.Audio.Loader = this;
        if (_backend is { IsAvailable: true })
            _log.Information($"Audio initialized ({_backend.DeviceName})");
        else
            _log.Information("Audio playback is disabled");
        _initialized = true;
    }

    public void AttachScene(Scene.Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (ReferenceEquals(_scene, scene))
            return;
        StopSceneVoices();
        _scene = scene;
        _listenerWarningIssued = false;
        _listenerVelocityValid = false;
        int sources = scene.EnumerateHierarchy().Sum(gameObject => gameObject.Components.OfType<AudioSource>().Count());
        _log?.Debug($"Audio attached scene '{scene.Name}' ({sources} source(s))");
    }

    public void DetachScene(Scene.Scene scene)
    {
        if (!ReferenceEquals(_scene, scene))
            return;
        StopAll();
        _scene = null;
    }

    public void StopAll()
    {
        StopSceneVoices();
        Interlocked.Increment(ref _decodeGeneration);
        _decoding.Clear();
        foreach (ClipEntry entry in _clips.Values)
            DeleteClipBuffer(entry);
        _clips.Clear();
        _decodedBytes = 0;
    }

    private void StopSceneVoices()
    {
        foreach (AudioSource source in _voices.Keys.ToArray())
            ReleaseVoice(source, resetWake: true);
        if (_scene is not null)
        {
            foreach (GameObject gameObject in _scene.EnumerateHierarchy())
            {
                foreach (AudioSource source in gameObject.Components.OfType<AudioSource>())
                {
                    source.IsPlaying = false;
                    source.IsPaused = false;
                    source.PlaybackTime = 0f;
                    source.PlayRequested = false;
                    source.Module = null;
                }
            }
        }
    }

    public void Update(in FrameTime frameTime)
    {
        if (!_initialized || _disposed || !_enabled || _backend is not { IsAvailable: true })
            return;
        HarvestDecodes();
        if (_scene is null)
            return;

        float deltaTime = Math.Clamp(frameTime.DeltaTime, 1e-4f, 0.1f);
        SyncSources();
        UpdateListener(deltaTime);
        UpdateVoices(deltaTime);
        string? error = _backend.TakeError();
        if (error is not null)
            _log?.Warning($"OpenAL error: {error}");
    }

    internal void Play(AudioSource source)
    {
        if (!_enabled || _disposed)
            return;
        Voice voice = GetOrCreateVoice(source);
        source.PlayRequested = false;
        if (!_simulationActive || _backend is not { IsAvailable: true })
        {
            source.PlayRequested = true;
            return;
        }
        StopVoice(voice, resetWake: false);
        voice.ClipPath = ResolveClipPath(source.Clip);
        StartVoice(voice, source);
    }

    internal void Stop(AudioSource source)
    {
        Voice voice = GetOrCreateVoice(source);
        voice.Woken = true;
        StopVoice(voice, resetWake: false);
        source.PlayRequested = false;
        source.IsPlaying = false;
        source.IsPaused = false;
        source.PlaybackTime = 0f;
    }

    internal void Seek(AudioSource source)
    {
        if (source.PendingSeek is not { } seconds || !_voices.TryGetValue(source, out Voice? voice)
            || !voice.Started || _backend is not { IsAvailable: true })
            return;
        if (voice.Procedural)
        {
            source.PendingSeek = null;
            throw new NotSupportedException("Procedural audio cannot seek.");
        }
        if (_clips.TryGetValue(voice.ClipPath, out ClipEntry? entry) && entry.Clip is { } clip)
            seconds = MathF.Min(seconds, MathF.Max(0f, (float)clip.Duration.TotalSeconds - 1f / clip.SampleRate));
        _backend.SetPlaybackSeconds(voice.Handle, seconds);
        source.PlaybackTime = seconds;
        source.PendingSeek = null;
    }

    internal void Pause(AudioSource source)
    {
        if (!_voices.TryGetValue(source, out Voice? voice) || !voice.Started)
            return;
        voice.UserPaused = true;
        if (_simulationActive && !voice.SimulationPaused)
            _backend?.Pause(voice.Handle);
        source.IsPaused = true;
    }

    internal void Resume(AudioSource source)
    {
        if (!_voices.TryGetValue(source, out Voice? voice) || !voice.Started)
            return;
        voice.UserPaused = false;
        if (_simulationActive && !voice.SimulationPaused)
        {
            _backend?.Play(voice.Handle);
            source.IsPaused = false;
        }
        else
        {
            source.IsPaused = true;
        }
    }

    private Voice GetOrCreateVoice(AudioSource source)
    {
        if (_voices.TryGetValue(source, out Voice? voice))
            return voice;
        voice = new Voice { Source = source };
        _voices[source] = voice;
        source.Module = this;
        return voice;
    }

    private void SyncSources()
    {
        if (_scene is null)
            return;
        HashSet<AudioSource> active = [];
        foreach (GameObject gameObject in _scene.EnumerateHierarchy())
        {
            foreach (Component component in gameObject.Components)
            {
                if (component is not AudioSource source)
                    continue;
                source.Module = this;
                if (!gameObject.IsActiveInHierarchy || !source.Enabled)
                {
                    ReleaseVoice(source, resetWake: true);
                    continue;
                }

                active.Add(source);
                Voice voice = GetOrCreateVoice(source);
                string clipPath = ResolveClipPath(source.Clip);
                if (source.Preload && clipPath.Length > 0)
                    EnsureDecoding(clipPath);
                source.IsLoading = clipPath.Length > 0 && IsDecoding(clipPath);
                if (!string.Equals(voice.ClipPath, clipPath, StringComparison.OrdinalIgnoreCase))
                {
                    bool wasStarted = voice.Started && !voice.SimulationPaused;
                    StopVoice(voice, resetWake: false);
                    voice.ClipPath = clipPath;
                    if (wasStarted && _simulationActive)
                        StartVoice(voice, source);
                }

                if (!_simulationActive || _backend is not { IsAvailable: true })
                    continue;

                if (source.PlayRequested)
                {
                    source.PlayRequested = false;
                    StartVoice(voice, source);
                }
                else if (voice.AwaitingClip && !IsDecoding(clipPath))
                {
                    voice.AwaitingClip = false;
                    StartVoice(voice, source);
                }
                else if (source.PlayOnAwake && !voice.Woken && !voice.Started)
                {
                    StartVoice(voice, source);
                }
            }
        }

        foreach (AudioSource source in _voices.Keys.ToArray())
        {
            if (!active.Contains(source))
                ReleaseVoice(source, resetWake: true);
        }
    }

    private void StartVoice(Voice voice, AudioSource source)
    {
        if (_backend is not { IsAvailable: true })
            return;
        string clipPath = voice.ClipPath.Length > 0 ? voice.ClipPath : ResolveClipPath(source.Clip);
        bool procedural = clipPath.Length == 0 && source.HasAudioFilterRead;
        if (clipPath.Length == 0 && !procedural)
            return;

        if (procedural)
        {
            if (voice.Handle == 0)
            {
                voice.Handle = _backend.CreateSource();
                if (voice.Handle == 0)
                    return;
            }
            StartProceduralVoice(voice, source);
            return;
        }

        voice.ClipPath = clipPath;
        ClipEntry entry = GetClipEntry(clipPath);
        source.IsLoading = entry.Decoding;
        if (entry.Clip is null)
        {
            voice.Woken = true;
            if (!entry.Failed)
            {
                EnsureDecoding(clipPath);
                voice.AwaitingClip = true;
            }
            return;
        }
        voice.AwaitingClip = false;
        if (voice.Handle == 0)
        {
            voice.Handle = _backend.CreateSource();
            if (voice.Handle == 0)
                return;
        }
        if (entry.Buffer == 0)
        {
            entry.Buffer = _backend.CreateBuffer();
            if (entry.Buffer == 0)
                return;
            _backend.UploadBuffer(entry.Buffer, entry.Clip);
        }
        if (voice.Buffer != entry.Buffer)
        {
            ReleaseBuffer(voice);
            _backend.BindBuffer(voice.Handle, entry.Buffer);
            voice.Buffer = entry.Buffer;
            entry.Users++;
        }

        _backend.SetLooping(voice.Handle, source.Loop);
        _backend.SetPitch(voice.Handle, Math.Clamp(source.Pitch, 0.1f, 4f));
        Vector3 position = source.Owner.Transform.Position;
        bool spatial = IsSpatial(source);
        _backend.SetRelative(voice.Handle, !spatial);
        _backend.SetPosition(voice.Handle, spatial ? position : Vector3.Zero);
        _backend.SetVelocity(voice.Handle, Vector3.Zero);
        _backend.SetGain(voice.Handle, ComputeGain(source, spatial, position));
        _log?.Debug($"Playing '{clipPath}' ({entry.Clip.Duration.TotalSeconds:F2}s, {entry.Clip.SampleRate} Hz)");
        SetVoiceState(voice, source);
        _backend.Play(voice.Handle);
        Seek(source);
    }

    private void StartProceduralVoice(Voice voice, AudioSource source)
    {
        if (_backend is not { IsAvailable: true })
            return;
        voice.Procedural = true;
        voice.ProceduralSpatial = IsSpatial(source);
        voice.ProceduralChannels = Math.Clamp(source.ProceduralChannels, 1, 2);
        voice.ProceduralSampleRate = Math.Clamp(source.ProceduralSampleRate, 1, 192000);
        voice.ProceduralChunkFrames = Math.Clamp(source.ProceduralChunkFrames, 64, 8192);
        voice.ProceduralFloatScratch = new float[voice.ProceduralChunkFrames * voice.ProceduralChannels];
        voice.UnderrunReported = false;
        ReleaseBuffer(voice);
        _backend.ClearQueuedBuffers(voice.Handle);
        _backend.UnbindBuffer(voice.Handle);
        voice.Buffer = 0;
        const int bufferCount = 4;
        uint[] buffers = new uint[bufferCount];
        for (int i = 0; i < buffers.Length; i++)
        {
            buffers[i] = _backend.CreateBuffer();
            if (buffers[i] == 0)
            {
                for (int j = 0; j < i; j++)
                    _backend.DeleteBuffer(buffers[j]);
                voice.Procedural = false;
                voice.ProceduralBuffers = [];
                return;
            }
        }
        voice.ProceduralBuffers = buffers;
        _backend.SetLooping(voice.Handle, false);
        _backend.SetPitch(voice.Handle, Math.Clamp(source.Pitch, 0.1f, 4f));
        Vector3 position = source.Owner.Transform.Position;
        bool spatial = IsSpatial(source);
        _backend.SetRelative(voice.Handle, !spatial);
        _backend.SetPosition(voice.Handle, spatial ? position : Vector3.Zero);
        _backend.SetVelocity(voice.Handle, Vector3.Zero);
        _backend.SetGain(voice.Handle, ComputeGain(source, spatial, position));
        foreach (uint buffer in buffers)
            QueueProceduralChunk(voice, source, buffer);
        SetVoiceState(voice, source);
        _backend.Play(voice.Handle);
    }

    private void SetVoiceState(Voice voice, AudioSource source)
    {
        voice.Started = true;
        voice.Woken = true;
        voice.SimulationPaused = false;
        voice.UserPaused = false;
        voice.HasPose = false;
        source.IsPlaying = true;
        source.IsPaused = false;
        source.PlaybackTime = 0f;
    }

    private void QueueProceduralChunk(Voice voice, AudioSource source, uint buffer)
    {
        if (_backend is not { IsAvailable: true } || buffer == 0)
            return;
        int channels = voice.ProceduralChannels;
        float[] data = voice.ProceduralFloatScratch;
        if (data.Length != voice.ProceduralChunkFrames * channels)
        {
            data = new float[voice.ProceduralChunkFrames * channels];
            voice.ProceduralFloatScratch = data;
        }

        Array.Clear(data);
        foreach (IAudioFilterRead filter in source.AudioFilters)
            filter.OnAudioFilterRead(data, channels);

        bool spatial = voice.ProceduralSpatial;
        int outputChannels = spatial ? 1 : channels;
        short[] samples = new short[voice.ProceduralChunkFrames * outputChannels];
        for (int frame = 0; frame < voice.ProceduralChunkFrames; frame++)
        {
            for (int channel = 0; channel < outputChannels; channel++)
            {
                float sample = spatial && channels == 2
                    ? (data[frame * channels] + data[frame * channels + 1]) * 0.5f
                    : data[frame * channels + channel];
                if (!float.IsFinite(sample))
                    sample = 0f;
                samples[frame * outputChannels + channel] = sample <= -1f ? short.MinValue
                    : sample >= 1f ? short.MaxValue : (short)(sample * 32767f);
            }
        }
        AudioClip clip = new(string.Empty, voice.ProceduralSampleRate, outputChannels, samples);
        _backend.QueueBuffer(voice.Handle, buffer, clip);
    }

    private void UpdateProceduralVoice(Voice voice, AudioSource source)
    {
        if (_backend is not { IsAvailable: true } || !voice.Procedural)
            return;
        if (voice.ProceduralSpatial != IsSpatial(source))
        {
            StopVoice(voice, resetWake: false);
            StartProceduralVoice(voice, source);
            return;
        }
        int processed = _backend.GetProcessedBufferCount(voice.Handle);
        if (processed <= 0)
            return;
        uint[] processedBuffers = _backend.UnqueueProcessed(voice.Handle, processed);
        foreach (uint buffer in processedBuffers)
            QueueProceduralChunk(voice, source, buffer);
    }

    private void StopVoice(Voice voice, bool resetWake)
    {
        if (voice.Handle != 0)
        {
            _backend?.Stop(voice.Handle);
            if (voice.Procedural)
            {
                _backend?.ClearQueuedBuffers(voice.Handle);
                _backend?.UnbindBuffer(voice.Handle);
            }
            else
            {
                _backend?.Rewind(voice.Handle);
                if (voice.Buffer != 0)
                    _backend?.UnbindBuffer(voice.Handle);
            }
        }
        ReleaseBuffer(voice);
        if (_backend is { IsAvailable: true })
        {
            foreach (uint buffer in voice.ProceduralBuffers)
                _backend.DeleteBuffer(buffer);
        }
        voice.ProceduralBuffers = [];
        voice.ProceduralFloatScratch = [];
        voice.UnderrunReported = false;
        voice.Procedural = false;
        voice.Buffer = 0;
        voice.Started = false;
        voice.AwaitingClip = false;
        voice.SimulationPaused = false;
        voice.UserPaused = false;
        if (resetWake)
            voice.Woken = false;
        voice.Source.IsPlaying = false;
        voice.Source.IsPaused = false;
        voice.Source.PlaybackTime = 0f;
    }

    private void ReleaseVoice(AudioSource source, bool resetWake)
    {
        if (!_voices.Remove(source, out Voice? voice))
            return;
        StopVoice(voice, resetWake);
        if (voice.Handle != 0 && _backend is { IsAvailable: true })
            _backend.DeleteSource(voice.Handle);
        voice.Handle = 0;
        source.IsPlaying = false;
        source.IsPaused = false;
        source.PlaybackTime = 0f;
        source.PlayRequested = false;
        source.Module = null;
    }

    private void ReleaseBuffer(Voice voice)
    {
        if (voice.Buffer == 0)
            return;
        if (_clips.TryGetValue(voice.ClipPath, out ClipEntry? entry) && entry.Users > 0)
            entry.Users--;
        voice.Buffer = 0;
    }

    private void UpdateListener(float deltaTime)
    {
        if (_scene is null || _backend is null)
            return;
        AudioListener? listener = null;
        Engine.Scene.Camera? camera = null;
        int listenerCount = 0;
        foreach (GameObject gameObject in _scene.EnumerateHierarchy())
        {
            if (!gameObject.IsActiveInHierarchy)
                continue;
            foreach (Component component in gameObject.Components)
            {
                if (component is AudioListener candidate && candidate.Enabled)
                {
                    listenerCount++;
                    listener ??= candidate;
                }
                else if (component is Engine.Scene.Camera candidateCamera && candidateCamera.Enabled)
                {
                    camera ??= candidateCamera;
                }
            }
        }
        if (listenerCount > 1 && !_listenerWarningIssued)
        {
            _listenerWarningIssued = true;
            _log?.Warning("Multiple active AudioListener components found; only the first one is used.");
        }

        Component? source = listener is not null ? listener : camera;
        Vector3 position = source?.Owner.Transform.Position ?? Vector3.Zero;
        Vector3 forward = source?.Owner.Transform.Forward ?? Vector3.Forward;
        Vector3 up = source?.Owner.Transform.Up ?? Vector3.Up;
        if (forward.LengthSquared < 1e-8f)
            forward = Vector3.Forward;
        else
            forward = forward.Normalized;
        if (up.LengthSquared < 1e-8f)
            up = Vector3.Up;
        else
            up = up.Normalized;

        Vector3 velocity = Vector3.Zero;
        if (_listenerVelocityValid && deltaTime > 0f)
        {
            velocity = (position - _listenerPosition) / deltaTime;
            if (velocity.LengthSquared > 1_000_000f)
                velocity = Vector3.Zero;
        }
        _listenerPosition = position;
        _listenerVelocityValid = true;

        float gain = Math.Clamp(MasterVolume * Math.Clamp(listener?.Volume ?? 1f, 0f, 1f), 0f, 1f);
        _backend.SetListener(position, forward, up, velocity, gain);
    }

    private void UpdateVoices(float deltaTime)
    {
        if (_backend is not { IsAvailable: true })
            return;
        foreach (Voice voice in _voices.Values.ToArray())
        {
            AudioSource source = voice.Source;
            if (!voice.Started || voice.Handle == 0)
                continue;
            Vector3 position = source.Owner.Transform.Position;
            bool spatial = IsSpatial(source);
            Vector3 velocity = Vector3.Zero;
            if (spatial && voice.HasPose && deltaTime > 0f)
            {
                velocity = (position - voice.PreviousPosition) / deltaTime;
                if (velocity.LengthSquared > 1_000_000f)
                    velocity = Vector3.Zero;
            }
            voice.PreviousPosition = position;
            voice.HasPose = spatial;

            _backend.SetRelative(voice.Handle, !spatial);
            _backend.SetPosition(voice.Handle, spatial ? position : Vector3.Zero);
            _backend.SetVelocity(voice.Handle, velocity);
            _backend.SetLooping(voice.Handle, voice.Procedural ? false : source.Loop);
            _backend.SetPitch(voice.Handle, Math.Clamp(source.Pitch, 0.1f, 4f));
            _backend.SetGain(voice.Handle, ComputeGain(source, spatial, position));

            if (!_simulationActive)
                continue;

            UpdateProceduralVoice(voice, source);
            AudioPlaybackState state = _backend.GetState(voice.Handle);
            source.PlaybackTime = _backend.GetPlaybackSeconds(voice.Handle);
            if (voice.Procedural && state == AudioPlaybackState.Stopped)
            {
                if (!voice.UnderrunReported)
                {
                    _log?.Warning("Procedural audio source stopped while active; possible streaming underrun. Increase queue headroom or check frame-time spikes.");
                    voice.UnderrunReported = true;
                }
                _backend.Play(voice.Handle);
            }
            else if (voice.Procedural)
            {
                voice.UnderrunReported = false;
            }
            if (state == AudioPlaybackState.Stopped && !voice.Procedural)
            {
                if (voice.Buffer != 0)
                {
                    _backend.UnbindBuffer(voice.Handle);
                    ReleaseBuffer(voice);
                }
                voice.Started = false;
                voice.HasPose = false;
                source.IsPlaying = false;
                source.IsPaused = false;
                source.PlaybackTime = 0f;
            }
            else
            {
                source.IsPlaying = true;
                source.IsPaused = state == AudioPlaybackState.Paused || voice.UserPaused;
            }
        }
    }

    private static bool IsSpatial(AudioSource source) =>
        source.BlendMode == AudioBlendMode.ThreeD && source.SpatialBlend > 0.001f;

    private float ComputeGain(AudioSource source, bool spatial, Vector3 position)
    {
        if (source.Mute)
            return 0f;
        float volume = Math.Clamp(source.Volume, 0f, 1f) * (FindMixer(source.MixerId)?.Volume ?? 1f);
        if (!spatial)
            return volume;
        float distance = Vector3.Distance(_listenerPosition, position);
        float minDistance = MathF.Max(source.MinDistance, 0.01f);
        float attenuated = AudioAttenuation.Evaluate(
            distance,
            minDistance,
            MathF.Max(source.MaxDistance, minDistance + 0.01f),
            source.RolloffMode,
            MathF.Max(source.RolloffFactor, 0f));
        return volume * AudioAttenuation.Blend(attenuated, Math.Clamp(source.SpatialBlend, 0f, 1f));
    }

    private void ApplySimulationState()
    {
        if (_backend is not { IsAvailable: true })
            return;
        foreach (Voice voice in _voices.Values)
        {
            if (!voice.Started || voice.Handle == 0)
                continue;
            if (!_simulationActive && !voice.SimulationPaused)
            {
                _backend.Pause(voice.Handle);
                voice.SimulationPaused = true;
                voice.Source.IsPaused = true;
            }
            else if (_simulationActive && voice.SimulationPaused)
            {
                voice.SimulationPaused = false;
                if (!voice.UserPaused)
                    _backend.Play(voice.Handle);
                voice.Source.IsPaused = voice.UserPaused;
            }
        }
    }

    private ClipEntry GetClipEntry(string path)
    {
        PendingDecode? pending = FindPending(path);
        if (pending is { Task.IsCompleted: true })
            HarvestOne(pending);
        long now = Environment.TickCount64;
        _clips.TryGetValue(path, out ClipEntry? entry);
        if (entry is not null && (entry.Decoding || entry.Users > 0 || entry.Clip is not null && now < entry.NextStampCheck))
        {
            entry.LastUsed = now;
            return entry;
        }
        (long Length, long Ticks)? stamp = VirtualFileSystem.TryGetStamp(path);
        if (entry is not null)
        {
            if (entry.Stamp == stamp && (entry.Clip is not null || entry.Failed))
            {
                entry.LastUsed = now;
                entry.NextStampCheck = now + 250;
                return entry;
            }
            DeleteClipBuffer(entry);
            _decodedBytes -= entry.Bytes;
            _clips.Remove(path);
        }

        entry = new ClipEntry { Stamp = stamp };
        _clips[path] = entry;
        if (stamp is null)
        {
            entry.Failed = true;
            entry.Error = $"file '{path}' was not found";
            _log?.Warning($"Audio clip '{path}': {entry.Error}");
            return entry;
        }
        EnsureDecoding(path);
        return entry;
    }

    private bool IsDecoding(string path) =>
        _clips.TryGetValue(path, out ClipEntry? entry) && entry.Decoding;

    private void EnsureDecoding(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed)
            return;
        if (_clips.TryGetValue(path, out ClipEntry? entry) && (entry.Clip is not null || entry.Failed || entry.Decoding))
            return;
        entry ??= new ClipEntry();
        entry.Decoding = true;
        entry.Failed = false;
        entry.Error = null;
        _clips[path] = entry;
        int generation = Volatile.Read(ref _decodeGeneration);
        _decoding.Add(new PendingDecode
        {
            Entry = entry,
            Path = path,
            Task = Task.Run(() => DecodeClip(path, generation)),
        });
    }

    private async Task<DecodeResult> DecodeClip(string path, int generation)
    {
        await _decodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (generation != Volatile.Read(ref _decodeGeneration))
                return new DecodeResult();
            (long Length, long Ticks)? stamp = VirtualFileSystem.TryGetStamp(path);
            AudioClip? clip = _decode(path, out string? error);
            return new DecodeResult { Clip = clip, Error = error, Stamp = stamp };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new DecodeResult { Error = exception.Message };
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    private void HarvestDecodes()
    {
        if (_decoding.Count == 0)
            return;
        for (int index = _decoding.Count - 1; index >= 0; index--)
        {
            PendingDecode pending = _decoding[index];
            if (!pending.Task.IsCompleted)
                continue;
            HarvestOne(pending);
        }
        TrimDecodedCache();
    }

    private PendingDecode? FindPending(string path)
    {
        for (int index = 0; index < _decoding.Count; index++)
        {
            if (_decoding[index].Path.Equals(path, StringComparison.OrdinalIgnoreCase))
                return _decoding[index];
        }
        return null;
    }

    private void HarvestOne(PendingDecode pending)
    {
        if (!_decoding.Remove(pending))
            return;
        ClipEntry entry = pending.Entry;
        entry.Decoding = false;
        if (pending.Task.IsFaulted || pending.Task.IsCanceled)
        {
            entry.Failed = true;
            entry.Error = pending.Task.Exception?.GetBaseException().Message ?? "decoding failed";
        }
        else
        {
            DecodeResult result = pending.Task.Result;
            if (result.Clip is null)
            {
                entry.Failed = true;
                entry.Error = result.Error ?? "decoding failed";
            }
            else
            {
                entry.Clip = result.Clip;
                entry.Stamp = result.Stamp;
                entry.Bytes = (long)result.Clip.Samples.Length * sizeof(short);
                entry.Failed = false;
                entry.Error = null;
                entry.LastUsed = Environment.TickCount64;
                if (_clips.TryGetValue(pending.Path, out ClipEntry? current) && ReferenceEquals(current, entry))
                    _decodedBytes += entry.Bytes;
            }
        }
        if (entry.Failed)
            _log?.Warning($"Audio clip '{pending.Path}': {entry.Error}");
    }

    private void TrimDecodedCache()
    {
        if (_decodedBytes <= DecodedMemoryBudget)
            return;
        List<KeyValuePair<string, ClipEntry>> candidates =
            [.. _clips.Where(pair => pair.Value.Users == 0 && !pair.Value.Decoding && pair.Value.Clip is not null)];
        candidates.Sort(static (left, right) => left.Value.LastUsed.CompareTo(right.Value.LastUsed));
        foreach ((string path, ClipEntry entry) in candidates)
        {
            if (_decodedBytes <= DecodedMemoryBudget)
                break;
            DeleteClipBuffer(entry);
            _decodedBytes -= entry.Bytes;
            _clips.Remove(path);
        }
    }

    private void DeleteClipBuffer(ClipEntry entry)
    {
        if (entry.Buffer != 0 && _backend is { IsAvailable: true })
            _backend.DeleteBuffer(entry.Buffer);
        entry.Buffer = 0;
    }

    private string ResolveClipPath(string clip)
    {
        if (string.IsNullOrWhiteSpace(clip))
            return string.Empty;
        string path = clip.Replace('\\', '/');
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(_projectRoot, path));
    }

    public void Shutdown()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (ReferenceEquals(Engine.Scripting.Audio.Loader, this))
            Engine.Scripting.Audio.Loader = null;
        StopAll();
        if (_backend is { IsAvailable: true })
        {
            foreach (ClipEntry entry in _clips.Values)
                DeleteClipBuffer(entry);
        }
        _clips.Clear();
        _decodedBytes = 0;
        _backend?.Dispose();
        _backend = null;
        _initialized = false;
    }

    public void Dispose() => Shutdown();
}
