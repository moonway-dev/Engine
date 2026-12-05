using System.Text;
using Engine.Audio;
using Xunit;

namespace Engine.Tests.Audio;

public sealed class AiffDecoderTests
{
    [Fact]
    public void DecodesPcm16MonoAndStereo()
    {
        short[] mono = [-32768, -1, 0, 1, 32767];
        AudioClip? clip = AiffDecoder.Decode("mono.aiff", AiffFixture.Build(mono, 1, 44100, 16), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(1, clip.Channels);
        Assert.Equal(44100, clip.SampleRate);
        Assert.Equal(mono, clip.Samples);

        short[] stereo = [1, 2, 3, 4];
        AudioClip? stereoClip = AiffDecoder.Decode("stereo.aiff", AiffFixture.Build(stereo, 2, 48000, 16), out error);
        Assert.Null(error);
        Assert.NotNull(stereoClip);
        Assert.Equal(2, stereoClip.Channels);
        Assert.Equal(48000, stereoClip.SampleRate);
        Assert.Equal(stereo, stereoClip.Samples);
    }

    [Fact]
    public void DecodesUnsignedEightBit()
    {
        byte[] data = [0, 128, 255];
        AudioClip? clip = AiffDecoder.Decode("eight.aiff", AiffFixture.BuildRaw(data, 1, 8000, 8, "NONE"), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal([-32768, 0, 32512], clip.Samples);
    }

    [Fact]
    public void DecodesTwentyFourBit()
    {
        byte[] data =
        [
            0x7F, 0xFF, 0xFF,
            0x80, 0x00, 0x00,
            0x40, 0x00, 0x00,
        ];
        AudioClip? clip = AiffDecoder.Decode("24.aiff", AiffFixture.BuildRaw(data, 1, 44100, 24, "NONE"), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal([32767, -32768, 16384], clip.Samples);
    }

    [Fact]
    public void DecodesLittleEndianSowtCompression()
    {
        short[] samples = [-32768, -1, 0, 1, 32767];
        AudioClip? clip = AiffDecoder.Decode("sowt.aifc", AiffFixture.Build(samples, 1, 44100, 16, "sowt"), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(samples, clip.Samples);
        Assert.Equal(44100, clip.SampleRate);
    }

    [Fact]
    public void DecodesFloat32Compression()
    {
        byte[] data = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(0), BitConverter.SingleToInt32Bits(1f));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), BitConverter.SingleToInt32Bits(-1f));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), BitConverter.SingleToInt32Bits(0.5f));
        AudioClip? clip = AiffDecoder.Decode("float.aifc", AiffFixture.BuildRaw(data, 1, 44100, 32, "fl32"), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal([32767, -32767, 16384], clip.Samples);
    }

    [Fact]
    public void DecodesUncommonSampleRates()
    {
        short[] samples = [1, 2, 3, 4];
        AudioClip? clip = AiffDecoder.Decode("rate.aiff", AiffFixture.Build(samples, 1, 96000, 16), out string? error);
        Assert.Null(error);
        Assert.NotNull(clip);
        Assert.Equal(96000, clip.SampleRate);
    }

    [Fact]
    public void RejectsMalformedFiles()
    {
        short[] samples = [1, 2, 3, 4];
        Assert.Null(AiffDecoder.Decode("bad.aiff", AiffFixture.Build(samples, 1, 44100, 16, "ulaw"), out string? compressionError));
        Assert.NotNull(compressionError);

        byte[] valid = AiffFixture.Build(samples, 1, 44100, 16);
        Assert.NotNull(AiffDecoder.Decode("ok.aiff", valid, out _));

        byte[] wrongForm = [.. valid];
        wrongForm[3] = (byte)'X';
        Assert.Null(AiffDecoder.Decode("wrong.aiff", wrongForm, out string? formError));
        Assert.NotNull(formError);

        Assert.Null(AiffDecoder.Decode("tiny.aiff", [1, 2, 3], out _));
        Assert.Null(AiffDecoder.Decode("empty.aiff", [], out _));
        Assert.Null(AiffDecoder.Decode("truncated.aiff", valid.AsSpan(0, valid.Length / 2).ToArray(), out _));
    }

    [Fact]
    public void RejectsSurroundChannelCounts()
    {
        short[] samples = new short[12];
        Assert.Null(AiffDecoder.Decode("six.aiff", AiffFixture.Build(samples, 6, 44100, 16), out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void LoadsByExtensionThroughTheClipLoader()
    {
        short[] samples = [10, -10, 20, -20, 30, -30];
        string directory = Path.Combine(Path.GetTempPath(), "EngineAiffTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "tone.aiff");
        File.WriteAllBytes(path, AiffFixture.Build(samples, 2, 22050, 16));
        try
        {
            AudioClip? clip = AudioClipLoader.Load(path, out string? error);
            Assert.Null(error);
            Assert.NotNull(clip);
            Assert.Equal(22050, clip.SampleRate);
            Assert.Equal(samples, clip.Samples);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
        Assert.True(AudioFormats.IsSupportedExtension(".AIFF"));
        Assert.True(AudioFormats.IsSupportedExtension(".aif"));
        Assert.True(AudioFormats.IsSupportedExtension(".aifc"));
    }
}

internal static class AiffFixture
{
    public static byte[] Build(short[] samples, int channels, int sampleRate, int bitsPerSample, string compression = "NONE")
    {
        int bytesPerSample = bitsPerSample / 8;
        byte[] data = new byte[samples.Length * bytesPerSample];
        bool littleEndian = compression == "sowt";
        for (int i = 0; i < samples.Length; i++)
        {
            int offset = i * bytesPerSample;
            short value = samples[i];
            switch (bitsPerSample)
            {
                case 8:
                    data[offset] = (byte)((value >> 8) + 128);
                    break;
                case 16:
                    if (littleEndian)
                        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset), value);
                    else
                        System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(offset), value);
                    break;
                case 24:
                    Write24(data, offset, value << 8, littleEndian);
                    break;
                default:
                    if (littleEndian)
                        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value << 16);
                    else
                        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(offset), value << 16);
                    break;
            }
        }
        return BuildRaw(data, channels, sampleRate, bitsPerSample, compression);
    }

    public static byte[] BuildRaw(byte[] data, int channels, int sampleRate, int bitsPerSample, string compression)
    {
        bool compressed = compression != "NONE";
        int frameBytes = Math.Max(1, channels * bitsPerSample / 8);
        List<byte> common = [];
        common.AddRange(BigEndian((ushort)channels));
        common.AddRange(BigEndian((uint)(data.Length / frameBytes)));
        common.AddRange(BigEndian((ushort)bitsPerSample));
        common.AddRange(Extended(sampleRate));
        if (compressed)
        {
            common.AddRange(Encoding.ASCII.GetBytes(compression));
            common.Add((byte)0);
            common.Add((byte)0);
        }
        List<byte> sound = [0, 0, 0, 0, 0, 0, 0, 0];
        sound.AddRange(data);
        List<byte> result = [];
        result.AddRange(Encoding.ASCII.GetBytes(compressed ? "AIFC" : "AIFF"));
        result.AddRange(Chunk("COMM", common));
        result.AddRange(Chunk("SSND", sound));
        List<byte> file = [];
        file.AddRange(Encoding.ASCII.GetBytes("FORM"));
        file.AddRange(BigEndian((uint)result.Count));
        file.AddRange(result);
        return [.. file];
    }

    private static List<byte> Chunk(string id, List<byte> payload)
    {
        List<byte> chunk = [];
        chunk.AddRange(Encoding.ASCII.GetBytes(id));
        chunk.AddRange(BigEndian((uint)payload.Count));
        chunk.AddRange(payload);
        if ((payload.Count & 1) != 0)
            chunk.Add(0);
        return chunk;
    }

    private static byte[] Extended(int value)
    {
        byte[] result = new byte[10];
        ulong mantissa = (ulong)value;
        int position = 63;
        while (position > 0 && (mantissa & (1UL << 63)) == 0)
        {
            mantissa <<= 1;
            position--;
        }
        int exponent = 16383 + position;
        result[0] = (byte)(exponent >> 8);
        result[1] = (byte)(exponent & 0xFF);
        for (int i = 0; i < 8; i++)
            result[2 + i] = (byte)(mantissa >> (56 - (i * 8)));
        return result;
    }

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] BigEndian(ushort value) => [(byte)(value >> 8), (byte)value];

    private static void Write24(byte[] data, int offset, int value, bool littleEndian)
    {
        if (littleEndian)
        {
            data[offset] = (byte)(value & 0xFF);
            data[offset + 1] = (byte)((value >> 8) & 0xFF);
            data[offset + 2] = (byte)((value >> 16) & 0xFF);
        }
        else
        {
            data[offset] = (byte)((value >> 16) & 0xFF);
            data[offset + 1] = (byte)((value >> 8) & 0xFF);
            data[offset + 2] = (byte)(value & 0xFF);
        }
    }
}
