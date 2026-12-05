using System.Buffers.Binary;
using System.Text;
using Engine.Audio;

namespace Engine.Tests.Audio;

public enum FlacSubframeKind
{
    Constant,
    Verbatim,
    Fixed0,
    Fixed1,
    Fixed2,
    Fixed3,
    Fixed4,
    FixedEscape,
    Lpc2,
}

public enum FlacStereoMode
{
    Independent,
    LeftSide,
    MidSide,
}

internal static class FlacFixture
{
    public const int BlockSize = 256;

    public const int FrameStart = 4 + 4 + 34;

    public static byte[] Build(
        short[][] pcm,
        FlacSubframeKind kind,
        int sampleRate = 44100,
        FlacStereoMode stereo = FlacStereoMode.Independent)
    {
        int channels = pcm.Length;
        int samples = pcm[0].Length;
        int[][] coded;
        int channelCode;
        int[] bitDepths;
        switch (stereo)
        {
            case FlacStereoMode.LeftSide:
                coded =
                [
                    [.. pcm[0].Select(value => (int)value)],
                    [.. pcm[0].Select((value, index) => value - pcm[1][index])],
                ];
                channelCode = 8;
                bitDepths = [16, 17];
                break;
            case FlacStereoMode.MidSide:
                coded =
                [
                    [.. pcm[0].Select((value, index) => (value + pcm[1][index]) >> 1)],
                    [.. pcm[0].Select((value, index) => value - pcm[1][index])],
                ];
                channelCode = 10;
                bitDepths = [16, 17];
                break;
            default:
                coded = [.. pcm.Select(channel => channel.Select(value => (int)value).ToArray())];
                channelCode = channels - 1;
                bitDepths = [.. Enumerable.Repeat(16, channels)];
                break;
        }

        BitWriter writer = new();
        writer.WriteBits(0x664C6143, 32);
        writer.WriteBits(0x80, 8);
        writer.WriteBits(34, 24);
        writer.WriteBits((uint)samples, 16);
        writer.WriteBits((uint)samples, 16);
        writer.WriteBits(0, 24);
        writer.WriteBits(0, 24);
        writer.WriteBits((uint)sampleRate, 20);
        writer.WriteBits((uint)(channels - 1), 3);
        writer.WriteBits(15, 5);
        writer.WriteBits((ulong)(samples * channels), 36);
        writer.WriteBits(0, 64);
        writer.WriteBits(0, 64);
        writer.AlignToByte();

        int frameStart = writer.PositionInBytes;
        writer.WriteBits(0b111111111111100, 15);
        writer.WriteBits(0, 1);
        writer.WriteBits(8, 4);
        writer.WriteBits(SampleRateCode(sampleRate), 4);
        writer.WriteBits((uint)channelCode, 4);
        writer.WriteBits(4, 3);
        writer.WriteBits(0, 1);
        writer.WriteBits(0, 8);
        int headerEnd = writer.PositionInBytes;
        writer.WriteBits(FlacDecoder.Crc8(writer.Written, frameStart, headerEnd - frameStart), 8);
        for (int channel = 0; channel < channels; channel++)
            WriteSubframe(writer, coded[channel], bitDepths[channel], kind);
        writer.AlignToByte();
        int frameEnd = writer.PositionInBytes;
        writer.WriteBits(FlacDecoder.Crc16(writer.Written, frameStart, frameEnd - frameStart), 16);
        writer.AlignToByte();
        return writer.ToArray();
    }

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public static ushort ReadUInt16(byte[] data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static void WriteSubframe(BitWriter writer, int[] samples, int bits, FlacSubframeKind kind)
    {
        writer.WriteBits(0, 1);
        switch (kind)
        {
            case FlacSubframeKind.Constant:
                writer.WriteBits(0, 6);
                writer.WriteBits(0, 1);
                writer.WriteSigned(samples[0], bits);
                return;
            case FlacSubframeKind.Verbatim:
                writer.WriteBits(1, 6);
                writer.WriteBits(0, 1);
                foreach (int sample in samples)
                    writer.WriteSigned(sample, bits);
                return;
            case FlacSubframeKind.Lpc2:
                writer.WriteBits(33, 6);
                writer.WriteBits(0, 1);
                WriteLpc(writer, samples, bits);
                return;
            default:
                int order = kind switch
                {
                    FlacSubframeKind.Fixed0 => 0,
                    FlacSubframeKind.Fixed1 => 1,
                    FlacSubframeKind.Fixed2 => 2,
                    FlacSubframeKind.Fixed3 => 3,
                    FlacSubframeKind.FixedEscape => 2,
                    _ => 4,
                };
                writer.WriteBits((uint)(8 + order), 6);
                writer.WriteBits(0, 1);
                for (int i = 0; i < order; i++)
                    writer.WriteSigned(samples[i], bits);
                int[] residuals = ComputeFixedResiduals(samples, order);
                if (kind == FlacSubframeKind.FixedEscape)
                    WriteRawResiduals(writer, residuals);
                else
                    WriteRiceResiduals(writer, residuals);
                return;
        }
    }

    private static int[] ComputeFixedResiduals(int[] samples, int order)
    {
        int[] residuals = new int[samples.Length - order];
        for (int i = order; i < samples.Length; i++)
        {
            int prediction = order switch
            {
                0 => 0,
                1 => samples[i - 1],
                2 => (2 * samples[i - 1]) - samples[i - 2],
                3 => (3 * samples[i - 1]) - (3 * samples[i - 2]) + samples[i - 3],
                _ => (4 * samples[i - 1]) - (6 * samples[i - 2]) + (4 * samples[i - 3]) - samples[i - 4],
            };
            residuals[i - order] = samples[i] - prediction;
        }
        return residuals;
    }

    private static void WriteLpc(BitWriter writer, int[] samples, int bits)
    {
        const int order = 2;
        int[] coefficients = [1, 0];
        for (int i = 0; i < order; i++)
            writer.WriteSigned(samples[i], bits);
        writer.WriteBits((uint)(4 - 1), 4);
        writer.WriteSigned(0, 5);
        foreach (int coefficient in coefficients)
            writer.WriteSigned(coefficient, 4);
        int[] residuals = new int[samples.Length - order];
        for (int i = order; i < samples.Length; i++)
        {
            long sum = 0;
            for (int j = 0; j < order; j++)
                sum += (long)coefficients[j] * samples[i - 1 - j];
            residuals[i - order] = samples[i] - (int)(sum >> 0);
        }
        WriteRiceResiduals(writer, residuals);
    }

    private static void WriteRiceResiduals(BitWriter writer, int[] residuals)
    {
        int parameter = 0;
        long maximum = residuals.Max(value => Math.Abs((long)value));
        while (parameter < 14 && (maximum >> parameter) > 4)
            parameter++;
        writer.WriteBits(0, 2);
        writer.WriteBits(0, 4);
        writer.WriteBits((uint)parameter, 4);
        foreach (int residual in residuals)
        {
            long folded = residual >= 0 ? 2L * residual : (-2L * residual) - 1;
            long quotient = folded >> parameter;
            for (int i = 0; i < quotient; i++)
                writer.WriteBits(0, 1);
            writer.WriteBits(1, 1);
            writer.WriteBits((uint)(folded & ((1L << parameter) - 1)), parameter);
        }
    }

    private static void WriteRawResiduals(BitWriter writer, int[] residuals)
    {
        int rawBits = 0;
        foreach (int residual in residuals)
        {
            int bits = 1;
            long value = Math.Abs((long)residual);
            while ((value >> (bits - 1)) > 0)
                bits++;
            rawBits = Math.Max(rawBits, Math.Min(bits, 31));
        }
        writer.WriteBits(0, 2);
        writer.WriteBits(0, 4);
        writer.WriteBits(0b1111, 4);
        writer.WriteBits((uint)rawBits, 5);
        foreach (int residual in residuals)
            writer.WriteSigned(residual, rawBits);
    }

    private static uint SampleRateCode(int sampleRate) => sampleRate switch
    {
        88200 => 1,
        176400 => 2,
        192000 => 3,
        8000 => 4,
        16000 => 5,
        22050 => 6,
        24000 => 7,
        32000 => 8,
        44100 => 9,
        48000 => 10,
        96000 => 11,
        _ => 0,
    };

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private ulong _bits;
        private int _bitCount;

        public byte[] Written => [.. _bytes];

        public int PositionInBytes => _bitCount == 0
            ? _bytes.Count
            : throw new InvalidOperationException("The writer is not byte aligned.");

        public void WriteBits(ulong value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _bits = (_bits << 1) | ((value >> i) & 1UL);
                if (++_bitCount == 8)
                {
                    _bytes.Add((byte)_bits);
                    _bits = 0;
                    _bitCount = 0;
                }
            }
        }

        public void WriteSigned(long value, int count)
        {
            ulong mask = count >= 64 ? ulong.MaxValue : (1UL << count) - 1;
            WriteBits((ulong)value & mask, count);
        }

        public void AlignToByte()
        {
            if (_bitCount == 0)
                return;
            _bits <<= 8 - _bitCount;
            _bytes.Add((byte)_bits);
            _bits = 0;
            _bitCount = 0;
        }

        public byte[] ToArray()
        {
            AlignToByte();
            return [.. _bytes];
        }
    }
}
