using Engine.Audio;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class OpenAlBackendTests
{
    [Fact]
    public void RealDevicePlaysAndStopsBuffer()
    {
        using OpenAlAudioBackend backend = new();
        if (!backend.IsAvailable)
            return;

        short[] samples = new short[4410];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(MathF.Sin(2f * MathF.PI * 440f * i / 44100f) * 8000f);
        AudioClip clip = new("tone.wav", 44100, 1, samples);

        uint buffer = backend.CreateBuffer();
        uint source = backend.CreateSource();
        try
        {
            backend.UploadBuffer(buffer, clip);
            backend.BindBuffer(source, buffer);
            backend.SetGain(source, 0.05f);
            backend.Play(source);
            Assert.Equal(AudioPlaybackState.Playing, backend.GetState(source));
            Assert.Null(backend.TakeError());
            backend.Pause(source);
            Assert.Equal(AudioPlaybackState.Paused, backend.GetState(source));
            backend.Stop(source);
            Assert.Equal(AudioPlaybackState.Stopped, backend.GetState(source));
        }
        finally
        {
            backend.DeleteSource(source);
            backend.DeleteBuffer(buffer);
        }
    }
}
