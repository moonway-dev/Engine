using System.Buffers.Binary;
using System.Text;
using Engine.Audio;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class WavDecoderTests
{
    [Fact]
    public void DecodesPcm16MonoAndStereo()
    {
        short[] mono = [-32768, -1, 0, 1, 32767];
        AudioClip? clip = WavDecoder.Decode("test.wav", BuildWav(1, 44100, 16, 1, Pcm16(mono)), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(1, clip.Channels);
        Assert.Equal(44100, clip.SampleRate);
        Assert.Equal(mono, clip.Samples);

        short[] stereo = [1, 2, 3, 4];
        AudioClip? stereoClip = WavDecoder.Decode("stereo.wav", BuildWav(2, 48000, 16, 1, Pcm16(stereo)), out error);
        Assert.Null(error);
        Assert.NotNull(stereoClip);
        Assert.Equal(2, stereoClip.Channels);
        Assert.Equal(stereo, stereoClip.Samples);
    }

    [Fact]
    public void ConvertsUnsigned8Bit()
    {
        byte[] data = [0, 128, 255];
        AudioClip? clip = WavDecoder.Decode("eight.wav", BuildWav(1, 8000, 8, 1, data), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal([-32768, 0, 32512], clip.Samples);
    }

    [Fact]
    public void Converts24BitSamples()
    {
        byte[] data =
        [
            0xFF, 0xFF, 0x7F,
            0x00, 0x00, 0x80,
            0x00, 0x00, 0x40,
        ];
        AudioClip? clip = WavDecoder.Decode("24.wav", BuildWav(1, 44100, 24, 1, data), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal([32767, -32768, 16384], clip.Samples);
    }

    [Fact]
    public void ConvertsFloat32Samples()
    {
        byte[] data = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(0), BitConverter.SingleToInt32Bits(1f));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), BitConverter.SingleToInt32Bits(-1f));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), BitConverter.SingleToInt32Bits(0.5f));
        AudioClip? clip = WavDecoder.Decode("float.wav", BuildWav(1, 44100, 32, 3, data), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal([32767, -32767, 16384], clip.Samples);
    }

    [Theory]
    [InlineData(0, 44100, 16, 1)]
    [InlineData(3, 44100, 16, 1)]
    [InlineData(1, 0, 16, 1)]
    [InlineData(1, 44100, 12, 1)]
    public void RejectsUnsupportedFormats(short channels, int rate, short bits, short format)
    {
        AudioClip? clip = WavDecoder.Decode("bad.wav", BuildWav(channels, rate, bits, format, new byte[8]), out string? error);
        Assert.Null(clip);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void RejectsMalformedFile()
    {
        AudioClip? clip = WavDecoder.Decode("bad.wav", Encoding.ASCII.GetBytes("not a wav file"), out string? error);
        Assert.Null(clip);
        Assert.NotNull(error);
    }

    private static byte[] Pcm16(params short[] samples)
    {
        byte[] data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2), samples[i]);
        return data;
    }

    private static byte[] BuildWav(short channels, int sampleRate, short bits, short format, byte[] data)
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + data.Length);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write(format);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bits / 8);
        writer.Write((short)(channels * bits / 8));
        writer.Write(bits);
        writer.Write("data"u8);
        writer.Write(data.Length);
        writer.Write(data);
        writer.Flush();
        return stream.ToArray();
    }
}
