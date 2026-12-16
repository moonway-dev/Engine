using System.Buffers.Binary;
using System.Text;
using Engine.Audio;
using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class AudioModuleTests : IDisposable
{
    private readonly string _root;
    private readonly FakeAudioBackend _backend = new();
    private readonly AudioModule _module;
    private readonly Scene.Scene _scene = new("Audio");
    private readonly FrameTime _frame = new(1f / 60f, 1f / 60f, 0f, 1f / 60f, 1);

    public AudioModuleTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-audio-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "Audio"));
        WriteTone("Audio/tone.wav", 440f, 0.25f);
        WriteTone("Audio/other.wav", 220f, 0.25f);
        _module = new AudioModule(_root, _backend);
        _module.Initialize(ApplicationBuilder.Create().Build().Context);
        _module.AttachScene(_scene);
        _module.Preload("Audio/tone.wav");
        Assert.True(WaitForClipReady("Audio/tone.wav"));
    }

    public void Dispose()
    {
        _module.Dispose();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private AudioSource AddSource(string clip = "Audio/tone.wav")
    {
        GameObject gameObject = _scene.CreateObject("Speaker");
        AudioSource source = gameObject.AddComponent<AudioSource>();
        source.Clip = clip;
        return source;
    }

    private FakeVoice SingleVoice() => Assert.Single(_backend.Voices).Value;

    [Fact]
    public void ClipDurationIsAvailableAfterDeferredDecode()
    {
        using ManualResetEventSlim release = new();
        using AudioModule module = new(_root, new FakeAudioBackend(), Decode);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        module.AttachScene(new Scene.Scene("Duration"));
        module.SimulationActive = true;
        var previous = Engine.Scripting.Audio.Loader;
        Engine.Scripting.Audio.Loader = module;
        try
        {
            module.Preload("Audio/other.wav");
            Assert.Null(module.GetClipDuration("Audio/other.wav"));
            Assert.Null(Engine.Scripting.Audio.GetClipDuration("Audio/other.wav"));
            Assert.Null(module.GetClipDuration("Audio/missing.wav"));
            release.Set();
            Assert.True(SpinWait.SpinUntil(() =>
            {
                module.Update(_frame);
                return module.IsClipReady("Audio/other.wav");
            }, TimeSpan.FromSeconds(3)));
            Assert.Equal(0.25f, module.GetClipDuration("Audio/other.wav")!.Value, 3);
            Assert.Equal(0.25f, Engine.Scripting.Audio.GetClipDuration("Audio/other.wav")!.Value, 3);
            Assert.Null(Engine.Scripting.Audio.GetClipDuration("Audio/missing.wav"));
        }
        finally
        {
            release.Set();
            Engine.Scripting.Audio.Loader = previous;
        }

        AudioClip? Decode(string path, out string? error)
        {
            if (release.Wait(TimeSpan.FromSeconds(3)))
                return AudioClipLoader.Load(path, out error);
            error = "Decode gate timed out";
            return null;
        }
    }

    [Fact]
    public void PreparationWaitsForDecodeWithoutPlaybackAndReusesUploadedBuffer()
    {
        using ManualResetEventSlim release = new();
        FakeAudioBackend backend = new();
        using AudioModule module = new(_root, backend, Decode);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        try
        {
            Assert.False(module.PrepareClip("Audio/other.wav"));
            Assert.Empty(backend.Uploads);
            Assert.Empty(backend.Voices);
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => module.PrepareClip("Audio/other.wav"), TimeSpan.FromSeconds(3)));
            uint buffer = Assert.Single(backend.Uploads).Buffer;
            Assert.Empty(backend.Voices);
            Assert.True(module.PrepareClip("Audio/other.wav"));
            Assert.Single(backend.Uploads);
            Scene.Scene scene = new("Prepared sound");
            AudioSource source = scene.CreateObject("Emitter").AddComponent<AudioSource>();
            source.Clip = "Audio/other.wav";
            module.AttachScene(scene);
            module.SimulationActive = true;
            module.Update(_frame);
            Assert.True(source.IsPlaying);
            Assert.Equal(buffer, Assert.Single(backend.Voices).Value.Buffer);
            Assert.Single(backend.Uploads);
        }
        finally
        {
            release.Set();
        }

        AudioClip? Decode(string path, out string? error)
        {
            if (release.Wait(TimeSpan.FromSeconds(3)))
                return AudioClipLoader.Load(path, out error);
            error = "Decode gate timed out";
            return null;
        }
    }

    [Fact]
    public void PreparationCompletesForMissingOrInvalidClipsWithoutCreatingBuffers()
    {
        File.WriteAllText(Path.Combine(_root, "Audio", "invalid.wav"), "invalid audio");
        Assert.True(_module.PrepareClip("Audio/missing.wav"));
        Assert.True(SpinWait.SpinUntil(() => _module.PrepareClip("Audio/invalid.wav"), TimeSpan.FromSeconds(3)));
        Assert.Empty(_backend.Buffers);
        Assert.Empty(_backend.Voices);
        Assert.Empty(_backend.Uploads);
    }

    [Fact]
    public void DisabledAudioPreparationDoesNotDecodeOrUpload()
    {
        _module.Enabled = false;
        Assert.True(_module.PrepareClip("Audio/other.wav"));
        Assert.Empty(_backend.Uploads);
        Assert.Empty(_backend.Voices);
        Assert.False(_module.IsClipReady("Audio/other.wav"));
    }

    [Fact]
    public void UnavailableBackendDoesNotBlockPreparation()
    {
        FakeAudioBackend backend = new() { IsAvailable = false };
        using AudioModule module = new(_root, backend);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        Assert.True(module.PrepareClip("Audio/other.wav"));
        Assert.Empty(backend.Buffers);
        Assert.Empty(backend.Uploads);
        Assert.Empty(backend.Voices);
    }

    [Fact]
    public void ClipDurationDefaultsToNullForBasicLoader()
    {
        Engine.Scripting.IAudioClipLoader loader = new BasicClipLoader();
        Assert.Null(loader.GetClipDuration("Audio/tone.wav"));
    }

    private sealed class BasicClipLoader : Engine.Scripting.IAudioClipLoader
    {
        public void Preload(string clip) { }
        public bool IsClipReady(string clip) => false;
    }

    [Fact]
    public void PlayThenSeekAfterClipChangeTargetsNewClipAfterDeferredLoad()
    {
        using ManualResetEventSlim release = new();
        FakeAudioBackend backend = new();
        using AudioModule module = new(_root, backend, Decode);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        Scene.Scene scene = new("Changing clip");
        AudioSource source = scene.CreateObject("Emitter").AddComponent<AudioSource>();
        source.Clip = "Audio/tone.wav";
        module.AttachScene(scene);
        module.SimulationActive = true;
        try
        {
            Assert.True(SpinWait.SpinUntil(() =>
            {
                module.Update(_frame);
                return source.IsPlaying;
            }, TimeSpan.FromSeconds(3)));
            uint firstBuffer = Assert.Single(backend.Voices).Value.Buffer;
            source.Clip = "Audio/other.wav";
            source.Play();
            source.Seek(0.1f);
            Assert.False(source.IsPlaying);
            release.Set();
            Assert.True(SpinWait.SpinUntil(() =>
            {
                module.Update(_frame);
                return source.IsPlaying;
            }, TimeSpan.FromSeconds(3)));
            FakeVoice voice = Assert.Single(backend.Voices).Value;
            Assert.NotEqual(firstBuffer, voice.Buffer);
            Assert.Equal(0.1f, voice.Seconds, 3);
            Assert.Equal(0.1f, source.PlaybackTime, 3);
            Assert.Equal(AudioPlaybackState.Playing, voice.State);
        }
        finally
        {
            release.Set();
        }

        AudioClip? Decode(string path, out string? error)
        {
            if (!path.EndsWith("other.wav", StringComparison.OrdinalIgnoreCase) || release.Wait(TimeSpan.FromSeconds(3)))
                return AudioClipLoader.Load(path, out error);
            error = "Decode gate timed out";
            return null;
        }
    }

    [Fact]
    public void SeekUpdatesPlayingAndPausedVoiceAndClampsToClipDuration()
    {
        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        FakeVoice voice = SingleVoice();
        source.Seek(0.1f);
        Assert.Equal(0.1f, voice.Seconds, 3);
        Assert.True(source.IsPlaying);
        Assert.Equal(AudioPlaybackState.Playing, voice.State);
        source.Pause();
        source.Seek(1f);
        Assert.Equal(0.25f, voice.Seconds, 3);
        Assert.True(source.IsPaused);
        Assert.Equal(AudioPlaybackState.Paused, voice.State);
    }

    [Theory]
    [InlineData(-1f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void SeekRejectsInvalidTimeWithoutChangingPosition(float seconds)
    {
        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        source.Seek(0.1f);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Seek(seconds));
        Assert.Equal(0.1f, SingleVoice().Seconds, 3);
        Assert.Equal(AudioPlaybackState.Playing, SingleVoice().State);
    }

    [Fact]
    public void SeekDuringAsyncLoadIsAppliedWhenPlaybackStarts()
    {
        using ManualResetEventSlim release = new();
        FakeAudioBackend backend = new();
        using AudioModule module = new(_root, backend, Decode);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        Scene.Scene scene = new("Deferred seek");
        AudioSource source = scene.CreateObject("Emitter").AddComponent<AudioSource>();
        source.Clip = "Audio/other.wav";
        source.PlayOnAwake = false;
        module.AttachScene(scene);
        module.SimulationActive = true;
        try
        {
            module.Update(_frame);
            source.Play();
            source.Seek(0.1f);
            Assert.Empty(backend.Voices);
        }
        finally
        {
            release.Set();
        }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            module.Update(_frame);
            return source.IsPlaying;
        }, TimeSpan.FromSeconds(3)));
        Assert.Equal(0.1f, Assert.Single(backend.Voices).Value.Seconds, 3);

        AudioClip? Decode(string path, out string? error)
        {
            if (release.Wait(TimeSpan.FromSeconds(3)))
                return AudioClipLoader.Load(path, out error);
            error = "Decode gate timed out";
            return null;
        }
    }

    [Fact]
    public void RegistersComponentsAndStartsPlayOnAwakeOnce()
    {
        Assert.True(_scene.ComponentRegistry.Contains("AudioSource"));
        Assert.True(_scene.ComponentRegistry.Contains("AudioListener"));

        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        _module.Update(_frame);

        FakeVoice voice = SingleVoice();
        Assert.Equal(AudioPlaybackState.Playing, voice.State);
        Assert.True(source.IsPlaying);
        Assert.Single(_backend.Uploads);
    }

    [Fact]
    public void AppliesVolumePitchAndLoop()
    {
        AudioSource source = AddSource();
        source.Volume = 0.5f;
        source.Pitch = 0.75f;
        source.Loop = true;
        _module.SimulationActive = true;
        _module.Update(_frame);

        FakeVoice voice = SingleVoice();
        Assert.Equal(0.5f, voice.Gain, 3);
        Assert.Equal(0.75f, voice.Pitch, 3);
        Assert.True(voice.Loop);
    }

    [Fact]
    public void PauseAndResumeFollowSimulationState()
    {
        AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        FakeVoice voice = SingleVoice();

        _module.SimulationActive = false;
        Assert.Equal(AudioPlaybackState.Paused, voice.State);

        _module.SimulationActive = true;
        Assert.Equal(AudioPlaybackState.Playing, voice.State);
    }

    [Fact]
    public void StopAllRemovesVoicesAndState()
    {
        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        Assert.True(source.IsPlaying);

        _module.StopAll();
        Assert.Empty(_backend.Voices);
        Assert.False(source.IsPlaying);
        Assert.False(source.IsPaused);
        Assert.Null(source.Module);
    }

    [Fact]
    public void StopDoesNotRestartPlayOnAwake()
    {
        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        source.Stop();
        _module.Update(_frame);
        Assert.Equal(AudioPlaybackState.Stopped, SingleVoice().State);
        Assert.False(source.IsPlaying);
    }

    [Fact]
    public void ExplicitPlayIgnoresPlayOnAwakeSetting()
    {
        AudioSource source = AddSource();
        source.PlayOnAwake = false;
        _module.SimulationActive = true;
        _module.Update(_frame);
        Assert.Empty(_backend.Voices);

        source.Play();
        Assert.Equal(AudioPlaybackState.Playing, SingleVoice().State);
        Assert.True(source.IsPlaying);
    }

    [Fact]
    public void DisableReleasesVoiceAndEnableStartsAgain()
    {
        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        Assert.Single(_backend.Voices);

        source.Enabled = false;
        _module.Update(_frame);
        Assert.Empty(_backend.Voices);
        Assert.False(source.IsPlaying);

        source.Enabled = true;
        _module.Update(_frame);
        Assert.Equal(AudioPlaybackState.Playing, SingleVoice().State);
    }

    [Fact]
    public void ChangingClipRebindsAndRestartsPlayingSource()
    {
        AudioSource source = AddSource();
        _module.SimulationActive = true;
        _module.Update(_frame);
        uint firstBuffer = SingleVoice().Buffer;

        source.Clip = "Audio/other.wav";
        _module.Update(_frame);
        Assert.True(WaitForClipReady(source.Clip));
        _module.Update(_frame);

        FakeVoice voice = SingleVoice();
        Assert.NotEqual(firstBuffer, voice.Buffer);
        Assert.Equal(AudioPlaybackState.Playing, voice.State);
        Assert.Equal(2, _backend.Uploads.Count);
    }

    [Fact]
    public void MissingClipDoesNotThrow()
    {
        AudioSource source = AddSource("Audio/missing.wav");
        _module.SimulationActive = true;
        _module.Update(_frame);
        Assert.Empty(_backend.Voices);
        source.Play();
        Assert.Empty(_backend.Voices);
    }

    [Fact]
    public void ListenerFallsBackToCameraAndExplicitListenerWins()
    {
        AudioSource source = AddSource();
        source.Owner.Transform.Position = new Vector3(10f, 0f, 0f);
        _module.SimulationActive = true;
        _module.Update(_frame);
        FakeVoice voice = SingleVoice();
        Assert.True(voice.Gain < 0.2f);

        GameObject listenerObject = _scene.CreateObject("Listener");
        listenerObject.Transform.Position = new Vector3(10f, 0f, 0f);
        listenerObject.AddComponent<AudioListener>();
        _module.Update(_frame);
        Assert.Equal(1f, SingleVoice().Gain, 3);

        GameObject cameraObject = _scene.CreateObject("Camera");
        cameraObject.Transform.Position = new Vector3(10f, 0f, 0f);
        cameraObject.AddComponent<Engine.Scene.Camera>();
        _module.Update(_frame);
        Assert.Equal(1f, SingleVoice().Gain, 3);
    }

    [Fact]
    public void ListenerAndMasterVolumeScaleListenerGain()
    {
        GameObject listenerObject = _scene.CreateObject("Listener");
        AudioListener listener = listenerObject.AddComponent<AudioListener>();
        listener.Volume = 0.5f;
        _module.MasterVolume = 0.25f;
        _module.SimulationActive = true;
        _module.Update(_frame);
        Assert.Equal(0.125f, _backend.ListenerGain, 3);
    }

    [Fact]
    public void SwitchingBlendModeUpdatesSpatialPlaybackWithoutRestarting()
    {
        AudioSource source = AddSource();
        source.Volume = 0.6f;
        source.MaxDistance = 5f;
        source.Owner.Transform.Position = new Vector3(8f, 0f, 0f);
        source.BlendMode = AudioBlendMode.TwoD;
        _module.SimulationActive = true;
        _module.Update(_frame);
        FakeVoice voice = SingleVoice();
        uint buffer = voice.Buffer;
        voice.Seconds = 0.1f;
        Assert.True(voice.Relative);
        Assert.Equal(Vector3.Zero, voice.Position);
        Assert.Equal(0.6f, voice.Gain);

        source.BlendMode = AudioBlendMode.ThreeD;
        _module.Update(_frame);
        Assert.False(voice.Relative);
        Assert.Equal(source.Owner.Transform.Position, voice.Position);
        Assert.Equal(0f, voice.Gain);

        source.Owner.Transform.Position = new Vector3(1f, 0f, 0f);
        _module.Update(_frame);
        Assert.Equal(0.6f, voice.Gain);

        source.BlendMode = AudioBlendMode.TwoD;
        source.Owner.Transform.Position = new Vector3(9f, 0f, 0f);
        _module.Update(_frame);
        Assert.True(voice.Relative);
        Assert.Equal(Vector3.Zero, voice.Position);
        Assert.Equal(Vector3.Zero, voice.Velocity);
        Assert.Equal(0.6f, voice.Gain);
        Assert.Same(voice, SingleVoice());
        Assert.Equal(buffer, voice.Buffer);
        Assert.True(source.IsPlaying);
        Assert.Equal(0.1f, source.PlaybackTime);
    }

    [Fact]
    public void MixerVolumeUpdatesPlayingVoiceAndPersistsAcrossProjectSwitch()
    {
        string projectPath = ProjectFilePath.Resolve(_root);
        File.WriteAllText(projectPath, """{ "Exposure": 1.5, "LastScene": "Scenes/Main.scene" }""");
        _module.CreateMixer("Music");
        var mixer = Assert.IsType<Engine.Scripting.AudioMixer>(Engine.Scripting.Audio.FindMixer("music"));
        Assert.Same(mixer, Engine.Scripting.Audio.FindMixer(mixer.Id));

        AudioSource source = AddSource();
        source.BlendMode = AudioBlendMode.TwoD;
        source.Volume = 0.5f;
        source.MixerId = mixer.Id;
        mixer.Volume = 0.4f;
        _module.SaveMixers();
        var settings = Engine.Editor.ProjectSettings.Load(projectPath);
        Assert.Equal(1.5f, settings.Exposure);
        Assert.Equal("Scenes/Main.scene", settings.LastScene);
        Assert.Equal(mixer.Id, Assert.Single(settings.AudioMixers).Id);
        settings.Save(projectPath);
        _module.SimulationActive = true;
        _module.Update(_frame);
        FakeVoice voice = SingleVoice();
        Assert.Equal(0.2f, voice.Gain, 3);

        mixer.Volume = 0f;
        _module.Update(_frame);
        Assert.Same(voice, SingleVoice());
        Assert.Equal(0f, voice.Gain);
        Assert.True(source.IsPlaying);

        source.MixerId = Guid.NewGuid();
        _module.Update(_frame);
        Assert.Equal(0.5f, voice.Gain, 3);

        _module.SetProjectRoot(Path.Combine(_root, "Audio"));
        Assert.Empty(Engine.Scripting.Audio.Mixers);
        _module.SetProjectRoot(_root);
        Assert.Equal(0.4f, Engine.Scripting.Audio.FindMixer(mixer.Id)!.Volume, 3);
    }

    [Fact]
    public void SceneRoundTripKeepsSettingsAndDropsRuntimeState()
    {
        AudioSource source = AddSource();
        source.MixerId = Guid.NewGuid();
        source.Volume = 0.4f;
        source.Pitch = 1.5f;
        source.Loop = true;
        source.PlayOnAwake = false;
        source.BlendMode = AudioBlendMode.TwoD;
        source.SpatialBlend = 0.75f;
        source.MinDistance = 2f;
        source.MaxDistance = 80f;
        source.RolloffMode = AudioRolloffMode.Exponential;
        source.RolloffFactor = 2f;
        GameObject listenerObject = _scene.CreateObject("Listener");
        listenerObject.AddComponent<AudioListener>().Volume = 0.6f;

        string json = _scene.ToJson();
        Scene.Scene restored = SceneManager.FromJson(json, _scene.ComponentRegistry);
        AudioSource restoredSource = restored.EnumerateHierarchy().Single(gameObject => gameObject.Name == "Speaker").GetComponent<AudioSource>()!;
        AudioListener restoredListener = restored.EnumerateHierarchy().Single(gameObject => gameObject.Name == "Listener").GetComponent<AudioListener>()!;

        Assert.Equal("Audio/tone.wav", restoredSource.Clip);
        Assert.Equal(source.MixerId, restoredSource.MixerId);
        Assert.Equal(0.4f, restoredSource.Volume, 3);
        Assert.Equal(1.5f, restoredSource.Pitch, 3);
        Assert.True(restoredSource.Loop);
        Assert.False(restoredSource.PlayOnAwake);
        Assert.Equal(AudioBlendMode.TwoD, restoredSource.BlendMode);
        Assert.Equal(0.75f, restoredSource.SpatialBlend, 3);
        Assert.Equal(2f, restoredSource.MinDistance, 3);
        Assert.Equal(80f, restoredSource.MaxDistance, 3);
        Assert.Equal(AudioRolloffMode.Exponential, restoredSource.RolloffMode);
        Assert.Equal(2f, restoredSource.RolloffFactor, 3);
        Assert.Equal(0.6f, restoredListener.Volume, 3);
        Assert.False(restoredSource.IsPlaying);
    }

    [Fact]
    public void PreloadsClipsInTheBackgroundSoPlaybackDoesNotStall()
    {
        _module.SimulationActive = true;
        Assert.False(_module.IsClipReady("Audio/other.wav"));

        _module.Preload("Audio/other.wav");
        Assert.True(WaitForClipReady("Audio/other.wav"));
        Assert.True(_module.DecodedBytes > 0);

        AudioSource source = AddSource("Audio/other.wav");
        _module.Update(_frame);

        Assert.Equal(AudioPlaybackState.Playing, SingleVoice().State);
        Assert.True(source.IsPlaying);
        Assert.False(source.IsLoading);
        Assert.Single(_backend.Uploads);
    }

    [Fact]
    public void ClipThatIsStillDecodingReportsLoadingAndStartsWhenReady()
    {
        _module.SimulationActive = true;
        AudioSource source = AddSource("Audio/other.wav");
        source.Preload = false;

        _module.Update(_frame);
        Assert.False(source.IsPlaying);

        for (int frame = 0; frame < 400 && !source.IsPlaying; frame++)
        {
            _module.Update(_frame);
            Thread.Sleep(2);
        }

        Assert.Equal(AudioPlaybackState.Playing, SingleVoice().State);
        Assert.True(source.IsPlaying);
        Assert.False(source.IsLoading);
    }

    [Fact]
    public void PlayOnAwakeDoesNotWaitForAnAlreadyPendingPreload()
    {
        using ManualResetEventSlim release = new();
        FakeAudioBackend backend = new();
        using AudioModule module = new(_root, backend, Decode);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        Scene.Scene scene = new("Deferred audio");
        AudioSource source = scene.CreateObject("Emitter").AddComponent<AudioSource>();
        source.Clip = "Audio/other.wav";
        module.AttachScene(scene);
        module.Preload(source.Clip);
        module.SimulationActive = true;
        try
        {
            module.Update(_frame);
            Assert.True(source.IsLoading);
            Assert.False(source.IsPlaying);
            Assert.Empty(backend.Voices);
            source.Stop();
        }
        finally
        {
            release.Set();
        }

        Assert.True(SpinWait.SpinUntil(() =>
        {
            module.Update(_frame);
            return module.IsClipReady(source.Clip);
        }, TimeSpan.FromSeconds(3)));
        Assert.False(source.IsPlaying);
        source.Play();
        Assert.True(source.IsPlaying);

        AudioClip? Decode(string path, out string? error)
        {
            if (release.Wait(TimeSpan.FromSeconds(3)))
                return AudioClipLoader.Load(path, out error);
            error = "Decode gate timed out";
            return null;
        }
    }

    private bool WaitForClipReady(string clip)
    {
        for (int attempt = 0; attempt < 400; attempt++)
        {
            if (_module.IsClipReady(clip))
                return true;
            _module.Update(_frame);
            Thread.Sleep(2);
        }
        return _module.IsClipReady(clip);
    }

    private void WriteTone(string relativePath, float frequency, float seconds)
    {
        const int sampleRate = 44100;
        int count = (int)(sampleRate * seconds);
        short[] samples = new short[count];
        for (int i = 0; i < count; i++)
            samples[i] = (short)(MathF.Sin(2f * MathF.PI * frequency * i / sampleRate) * 12000f);
        byte[] data = new byte[count * 2];
        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), samples[i]);

        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + data.Length);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data.Length);
        writer.Write(data);
        writer.Flush();
        File.WriteAllBytes(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)), stream.ToArray());
    }
}
