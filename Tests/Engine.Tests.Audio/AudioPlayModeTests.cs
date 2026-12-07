using System.Buffers.Binary;
using System.Text;
using Engine.Audio;
using Engine.Core;
using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Editor.Inspection;
using Engine.Scene;
using ImGuiNET;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Audio;

public sealed class AudioPlayModeTests : IDisposable
{
    private readonly string _root;
    private readonly FakeAudioBackend _backend = new();
    private readonly AudioModule _module;
    private readonly SceneModel _scene = new("Audio play mode");
    private readonly FrameTime _frame = new(1f / 60f, 1f / 60f, 0f, 1f / 60f, 1);

    public AudioPlayModeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-audio-play-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "Audio"));
        WriteTone();
        _module = new AudioModule(_root, _backend);
        _module.Initialize(ApplicationBuilder.Create().Build().Context);
        GameObject speaker = _scene.CreateObject("Speaker");
        speaker.AddComponent<AudioSource>().Clip = "Audio/tone.wav";
        _module.AttachScene(_scene);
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

    [Fact]
    public void PlayModeStartsPausesResumesAndStopsAudio()
    {
        using SceneDocument document = new(new StubHost(), _scene);
        using EditorContext context = new(document, _root);
        using PlayModeController controller = new(context, null, null, null, null, _module);
        _module.CreateMixer("Effects");
        var mixer = Assert.Single(Engine.Scripting.Audio.Mixers);
        mixer.Volume = 0.75f;

        controller.EnterPlay();
        mixer.Volume = 0.25f;
        SceneModel playScene = document.Scene;
        _module.AttachScene(playScene);
        _module.Update(_frame);
        AudioSource source = playScene.FindByName("Speaker")!.GetComponent<AudioSource>()!;
        Assert.True(SpinWait.SpinUntil(() =>
        {
            _module.Update(_frame);
            return source.IsPlaying;
        }, TimeSpan.FromSeconds(3)));
        Assert.Equal(AudioPlaybackState.Playing, Assert.Single(_backend.Voices).Value.State);

        controller.Pause();
        Assert.Equal(AudioPlaybackState.Paused, Assert.Single(_backend.Voices).Value.State);
        Assert.True(source.IsPaused);

        controller.Resume();
        Assert.Equal(AudioPlaybackState.Playing, Assert.Single(_backend.Voices).Value.State);

        controller.ExitPlay();
        _module.AttachScene(document.Scene);
        Assert.Empty(_backend.Voices);
        Assert.False(source.IsPlaying);
        Assert.Equal(0.75f, mixer.Volume);
    }

    [Fact]
    public unsafe void InspectorShowsOnlyRelevantSettingsForEachBlendMode()
    {
        AudioSource source = _scene.FindByName("Speaker")!.GetComponent<AudioSource>()!;
        using SceneDocument document = new(new StubHost(), _scene);
        using EditorContext context = new(document, _root);
        IntPtr imgui = ImGui.CreateContext();
        try
        {
            ImGuiIOPtr io = ImGui.GetIO();
            io.NativePtr->IniFilename = null;
            io.DisplaySize = new System.Numerics.Vector2(800f, 800f);
            io.DeltaTime = 1f / 60f;
            io.Fonts.AddFontDefault();
            io.Fonts.GetTexDataAsRGBA32(out IntPtr _, out int _, out int _, out int _);

            string flat = DrawInspector(AudioBlendMode.TwoD);
            string spatial = DrawInspector(AudioBlendMode.ThreeD);
            Assert.Contains("2D", flat);
            Assert.Contains("3D", spatial);
            foreach (string label in new[] { "Clip", "Volume", "Audio Mixer", "Pitch", "Loop", "Play On Awake", "Mute" })
            {
                Assert.Contains(label, flat);
                Assert.Contains(label, spatial);
            }
            foreach (string label in new[] { "Spatial Blend", "Min Distance", "Max Distance", "Rolloff Mode", "Rolloff Factor" })
            {
                Assert.DoesNotContain(label, flat);
                Assert.Contains(label, spatial);
            }
        }
        finally
        {
            ImGui.DestroyContext(imgui);
        }

        string DrawInspector(AudioBlendMode mode)
        {
            source.BlendMode = mode;
            string path = Path.Combine(_root, $"{mode}.log");
            ImGui.NewFrame();
            ImGui.SetNextWindowSize(new System.Numerics.Vector2(600f, 600f));
            ImGui.Begin("Inspector");
            ImGui.LogToFile(4, path);
            ComponentPropertyInspector.Draw(context, source);
            ImGui.LogFinish();
            ImGui.End();
            ImGui.Render();
            return File.ReadAllText(path);
        }
    }

    private void WriteTone()
    {
        const int sampleRate = 44100;
        int count = sampleRate / 4;
        byte[] data = new byte[count * 2];
        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), (short)(MathF.Sin(2f * MathF.PI * 440f * i / sampleRate) * 8000f));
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
        File.WriteAllBytes(Path.Combine(_root, "Audio", "tone.wav"), stream.ToArray());
    }

    private sealed class StubHost : ISceneHost
    {
        public SceneModel? ActiveScene { get; private set; }

        public event EventHandler<SceneChangedEventArgs>? ActiveSceneChanged;

        public void SetActiveScene(SceneModel scene)
        {
            SceneModel? previous = ActiveScene;
            ActiveScene = scene;
            ActiveSceneChanged?.Invoke(this, new SceneChangedEventArgs(previous, scene));
        }
    }
}
