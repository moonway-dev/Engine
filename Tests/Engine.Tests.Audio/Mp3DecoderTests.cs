using Engine.Audio;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class Mp3DecoderTests
{
    private const int SampleRate = 44100;

    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "tone.mp3");

    [Fact]
    public void DecodesGeneratedToneFixture()
    {
        byte[] data = File.ReadAllBytes(FixturePath);

        AudioClip? clip = Mp3Decoder.Decode("tone.mp3", data, out string? error);

        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(2, clip.Channels);
        Assert.Equal(SampleRate, clip.SampleRate);
        Assert.InRange(clip.Duration.TotalSeconds, 0.95, 1.05);
    }

    [Fact]
    public void LeftAndRightChannelsCarryTheirOwnTone()
    {
        AudioClip? clip = Mp3Decoder.Decode("tone.mp3", File.ReadAllBytes(FixturePath), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);

        double left = BestCorrelation(clip, 0, 440);
        double right = BestCorrelation(clip, 1, 660);
        double leftAgainstRight = BestCorrelation(clip, 0, 660);

        Assert.True(left > 0.99, $"left channel correlation was {left:F4}");
        Assert.True(right > 0.99, $"right channel correlation was {right:F4}");
        Assert.True(leftAgainstRight < 0.5, $"left channel matched the right channel tone at {leftAgainstRight:F4}");
    }

    [Fact]
    public void PreservesLevelWithinTheCodecTolerance()
    {
        AudioClip? clip = Mp3Decoder.Decode("tone.mp3", File.ReadAllBytes(FixturePath), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);

        double expected = 16000d / 32768d / Math.Sqrt(2d);
        for (int channel = 0; channel < clip.Channels; channel++)
        {
            double energy = 0;
            int frames = clip.Samples.Length / clip.Channels;
            for (int frame = 0; frame < frames; frame++)
            {
                double value = clip.Samples[(frame * clip.Channels) + channel] / 32768d;
                energy += value * value;
            }
            double rms = Math.Sqrt(energy / frames);
            Assert.InRange(rms, expected * 0.9, expected * 1.1);
        }
    }

    [Fact]
    public void RejectsUnsupportedInput()
    {
        Assert.Null(Mp3Decoder.Decode("garbage.mp3", FlacFixture.Bytes("this is not an mp3 stream"), out string? error));
        Assert.NotNull(error);
        Assert.Null(Mp3Decoder.Decode("empty.mp3", [], out _));
        Assert.Null(Mp3Decoder.Decode("truncated.mp3", File.ReadAllBytes(FixturePath).AsSpan(0, 4).ToArray(), out _));
    }

    private static double BestCorrelation(AudioClip clip, int channel, double frequency)
    {
        int frames = clip.Samples.Length / clip.Channels;
        int margin = SampleRate / 5;
        int last = frames - margin;
        double best = double.NegativeInfinity;
        int bestDelay = 0;
        for (int delay = -4096; delay <= 4096; delay += 8)
        {
            double value = Correlation(clip, channel, frequency, margin, last, delay, 8);
            if (value > best)
            {
                best = value;
                bestDelay = delay;
            }
        }
        for (int delay = bestDelay - 8; delay <= bestDelay + 8; delay++)
        {
            double value = Correlation(clip, channel, frequency, margin, last, delay, 1);
            if (value > best)
            {
                best = value;
                bestDelay = delay;
            }
        }
        return Correlation(clip, channel, frequency, margin, last, bestDelay, 1);
    }

    private static double Correlation(AudioClip clip, int channel, double frequency, int first, int last, int delay, int stride)
    {
        double product = 0;
        double referenceEnergy = 0;
        double signalEnergy = 0;
        for (int frame = first; frame < last; frame += stride)
        {
            double reference = Math.Sin(2 * Math.PI * frequency * (frame - delay) / SampleRate);
            double actual = clip.Samples[(frame * clip.Channels) + channel] / 32768d;
            product += reference * actual;
            referenceEnergy += reference * reference;
            signalEnergy += actual * actual;
        }
        double denominator = Math.Sqrt(referenceEnergy * signalEnergy);
        return denominator <= 0 ? 0 : product / denominator;
    }
}
