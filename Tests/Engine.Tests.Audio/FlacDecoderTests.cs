using Engine.Audio;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class FlacDecoderTests
{
    private static short[][] Tone(int channels, int samples)
    {
        short[][] result = new short[channels][];
        for (int channel = 0; channel < channels; channel++)
        {
            result[channel] = new short[samples];
            int seed = 12345 + channel;
            for (int i = 0; i < samples; i++)
            {
                seed = (seed * 1103515245 + 12345) & 0x7FFFFFFF;
                result[channel][i] = (short)((seed % 16000) - 8000);
            }
            result[channel][0] = 0;
            result[channel][1] = 100;
            result[channel][2] = -100;
        }
        return result;
    }

    [Fact]
    public void CrcMatchesPublishedCheckValues()
    {
        byte[] check = FlacFixture.Bytes("123456789");
        Assert.Equal((byte)0xF4, FlacDecoder.Crc8(check, 0, check.Length));
        Assert.Equal((ushort)0xFEE8, FlacDecoder.Crc16(check, 0, check.Length));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void DecodesConstantSubframes(int channels)
    {
        short[][] pcm = Tone(channels, FlacFixture.BlockSize);
        for (int channel = 0; channel < channels; channel++)
            Array.Fill(pcm[channel], channels == 1 ? (short)-1234 : (short)(channel == 0 ? 4321 : -4321));

        AudioClip? clip = FlacDecoder.Decode("tone.flac", FlacFixture.Build(pcm, FlacSubframeKind.Constant), out string? error);

        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(channels, clip.Channels);
        Assert.Equal(44100, clip.SampleRate);
        Assert.Equal(FlacFixture.BlockSize * channels, clip.Samples.Length);
        for (int i = 0; i < FlacFixture.BlockSize; i++)
        {
            for (int channel = 0; channel < channels; channel++)
                Assert.Equal(pcm[channel][i], clip.Samples[(i * channels) + channel]);
        }
    }

    [Fact]
    public void DecodesVerbatimSubframes()
    {
        short[][] pcm = Tone(2, FlacFixture.BlockSize);

        AudioClip? clip = FlacDecoder.Decode("verbatim.flac", FlacFixture.Build(pcm, FlacSubframeKind.Verbatim), out string? error);

        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(FlacFixture.BlockSize * 2, clip.Samples.Length);
        for (int i = 0; i < FlacFixture.BlockSize; i++)
        {
            Assert.Equal(pcm[0][i], clip.Samples[i * 2]);
            Assert.Equal(pcm[1][i], clip.Samples[(i * 2) + 1]);
        }
    }

    [Theory]
    [InlineData(FlacSubframeKind.Fixed0)]
    [InlineData(FlacSubframeKind.Fixed1)]
    [InlineData(FlacSubframeKind.Fixed2)]
    [InlineData(FlacSubframeKind.Fixed3)]
    [InlineData(FlacSubframeKind.Fixed4)]
    [InlineData(FlacSubframeKind.FixedEscape)]
    [InlineData(FlacSubframeKind.Lpc2)]
    public void DecodesPredictiveSubframes(FlacSubframeKind kind)
    {
        short[][] pcm = Tone(1, FlacFixture.BlockSize);
        for (int i = 0; i < FlacFixture.BlockSize; i++)
            pcm[0][i] = (short)Math.Clamp((pcm[0][i] >> 2) + (i * 3), -2000, 2000);

        AudioClip? clip = FlacDecoder.Decode("predictive.flac", FlacFixture.Build(pcm, kind), out string? error);

        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(pcm[0], clip.Samples);
    }

    [Theory]
    [InlineData(FlacStereoMode.LeftSide)]
    [InlineData(FlacStereoMode.MidSide)]
    public void DecodesStereoDecorrelation(FlacStereoMode stereo)
    {
        short[][] pcm = Tone(2, FlacFixture.BlockSize);

        AudioClip? clip = FlacDecoder.Decode("stereo.flac", FlacFixture.Build(pcm, FlacSubframeKind.Verbatim, 48000, stereo), out string? error);

        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(48000, clip.SampleRate);
        for (int i = 0; i < FlacFixture.BlockSize; i++)
        {
            Assert.Equal(pcm[0][i], clip.Samples[i * 2]);
            Assert.Equal(pcm[1][i], clip.Samples[(i * 2) + 1]);
        }
    }

    [Fact]
    public void DecodesPredictiveStereoWithDecorrelatedSideChannel()
    {
        short[][] pcm = Tone(2, FlacFixture.BlockSize);
        for (int i = 0; i < FlacFixture.BlockSize; i++)
        {
            pcm[0][i] = (short)(i * 7);
            pcm[1][i] = (short)(pcm[0][i] - (i / 4));
        }

        AudioClip? clip = FlacDecoder.Decode(
            "mid.flac",
            FlacFixture.Build(pcm, FlacSubframeKind.Fixed2, 22050, FlacStereoMode.MidSide),
            out string? error);

        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(22050, clip.SampleRate);
        for (int i = 0; i < FlacFixture.BlockSize; i++)
        {
            Assert.Equal(pcm[0][i], clip.Samples[i * 2]);
            Assert.Equal(pcm[1][i], clip.Samples[(i * 2) + 1]);
        }
    }

    [Fact]
    public void RejectsCorruptedStreams()
    {
        short[][] pcm = Tone(1, FlacFixture.BlockSize);
        byte[] valid = FlacFixture.Build(pcm, FlacSubframeKind.Verbatim);

        Assert.NotNull(FlacDecoder.Decode("ok.flac", valid, out _));

        byte[] brokenCrc = [.. valid];
        brokenCrc[^1] ^= 0xFF;
        Assert.Null(FlacDecoder.Decode("crc.flac", brokenCrc, out string? crcError));
        Assert.NotNull(crcError);

        byte[] brokenPayload = [.. valid];
        brokenPayload[FlacFixture.FrameStart + 20] ^= 0x40;
        Assert.Null(FlacDecoder.Decode("payload.flac", brokenPayload, out string? payloadError));
        Assert.NotNull(payloadError);

        Assert.Null(FlacDecoder.Decode("missing.flac", FlacFixture.Bytes("not a flac file at all"), out string? markerError));
        Assert.NotNull(markerError);
        Assert.Null(FlacDecoder.Decode("empty.flac", [], out _));
    }

    [Fact]
    public void LoadsByExtensionThroughTheClipLoader()
    {
        short[][] pcm = Tone(1, FlacFixture.BlockSize);
        string directory = Path.Combine(Path.GetTempPath(), "EngineFlacTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "tone.flac");
        File.WriteAllBytes(path, FlacFixture.Build(pcm, FlacSubframeKind.Verbatim));
        try
        {
            AudioClip? clip = AudioClipLoader.Load(path, out string? error);
            Assert.Null(error);
            Assert.NotNull(clip);
            Assert.Equal(pcm[0], clip.Samples);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
        Assert.True(AudioFormats.IsSupportedExtension(".flac"));
        Assert.True(AudioFormats.IsSupportedExtension(".FLAC"));
        Assert.True(AudioFormats.IsSupportedExtension(".aiff"));
        Assert.True(AudioFormats.IsSupportedExtension(".aif"));
        Assert.True(AudioFormats.IsSupportedExtension(".mp3"));
        Assert.False(AudioFormats.IsSupportedExtension(".m4a"));
    }
}
