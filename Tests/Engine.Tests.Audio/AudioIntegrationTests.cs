using System.Buffers.Binary;
using System.Text;
using Engine.Audio;
using Engine.Core;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class AudioIntegrationTests : IDisposable
{
    private readonly string _root;

    public AudioIntegrationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-audio-integration", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "Audio"));
        byte[] data = new byte[4410 * 2];
        for (int i = 0; i < 4410; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), (short)(MathF.Sin(2f * MathF.PI * 440f * i / 44100f) * 6000f));
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + data.Length);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(44100);
        writer.Write(88200);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data.Length);
        writer.Write(data);
        writer.Flush();
        File.WriteAllBytes(Path.Combine(_root, "Audio", "tone.wav"), stream.ToArray());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ModulePlaysAProjectWavOnRealDevice()
    {
        using AudioModule module = new(_root);
        module.Initialize(ApplicationBuilder.Create().Build().Context);
        if (!module.IsAvailable)
            return;
        Scene.Scene scene = new("Real audio");
        GameObject speaker = scene.CreateObject("Speaker");
        AudioSource source = speaker.AddComponent<AudioSource>();
        source.Clip = "Audio/tone.wav";
        source.Volume = 0.05f;
        module.AttachScene(scene);
        module.SimulationActive = true;
        Assert.True(SpinWait.SpinUntil(() =>
        {
            module.Update(new FrameTime(1f / 60f, 1f / 60f, 0f, 1f / 60f, 1));
            return source.IsPlaying;
        }, TimeSpan.FromSeconds(3)));
        Assert.Equal(1, module.ActiveVoiceCount);
        module.SimulationActive = false;
        Assert.True(source.IsPaused);
        module.SimulationActive = true;
        Assert.True(source.IsPlaying);
        module.StopAll();
        Assert.False(source.IsPlaying);
        Assert.Equal(0, module.ActiveVoiceCount);
    }
}
