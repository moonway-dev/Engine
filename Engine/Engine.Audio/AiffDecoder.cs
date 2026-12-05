using System.Buffers.Binary;

namespace Engine.Audio;

internal static class AiffDecoder
{
    private const uint Form = ((uint)'F' << 24) | ((uint)'O' << 16) | ((uint)'R' << 8) | 'M';
    private const uint Aiff = ((uint)'A' << 24) | ((uint)'I' << 16) | ((uint)'F' << 8) | 'F';
    private const uint Aifc = ((uint)'A' << 24) | ((uint)'I' << 16) | ((uint)'F' << 8) | 'C';
    private const uint Common = ((uint)'C' << 24) | ((uint)'O' << 16) | ((uint)'M' << 8) | 'M';
    private const uint Sound = ((uint)'S' << 24) | ((uint)'S' << 16) | ((uint)'N' << 8) | 'D';
    private const uint Sowt = ((uint)'s' << 24) | ((uint)'o' << 16) | ((uint)'w' << 8) | 't';
    private const uint Twos = ((uint)'t' << 24) | ((uint)'w' << 16) | ((uint)'o' << 8) | 's';
    private const uint Raw = ((uint)'r' << 24) | ((uint)'a' << 16) | ((uint)'w' << 8) | ' ';
    private const uint None = ((uint)'N' << 24) | ((uint)'O' << 16) | ((uint)'N' << 8) | 'E';
    private const uint Float32 = ((uint)'f' << 24) | ((uint)'l' << 16) | ((uint)'3' << 8) | '2';
    private const uint Float64 = ((uint)'f' << 24) | ((uint)'l' << 16) | ((uint)'6' << 8) | '4';

    public static AudioClip? Decode(string path, byte[] data, out string? error)
    {
        error = null;
        if (data.Length < 12)
        {
            error = "file is too small to be an AIFF file";
            return null;
        }
        if (BinaryPrimitives.ReadUInt32BigEndian(data) != Form)
        {
            error = "missing FORM header";
            return null;
        }
        uint formType = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        if (formType is not (Aiff or Aifc))
        {
            error = "FORM type is not AIFF or AIFC";
            return null;
        }

        int channels = 0;
        long frames = 0;
        int bitsPerSample = 0;
        double sampleRate = 0;
        uint compression = formType == Aiff ? None : 0;
        bool hasCompression = formType == Aiff;
        int dataOffset = -1;
        int dataLength = 0;

        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            uint chunk = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            uint declared = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 4));
            if (declared > int.MaxValue)
                break;
            int size = (int)declared;
            int payload = offset + 8;
            if (payload > data.Length)
                break;
            int available = Math.Min(size, data.Length - payload);
            if (chunk == Common)
            {
                if (available < 18)
                {
                    error = "AIFF common chunk is truncated";
                    return null;
                }
                channels = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(payload));
                frames = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 2));
                bitsPerSample = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(payload + 6));
                sampleRate = ReadExtended(data.AsSpan(payload + 8));
                if (formType == Aifc)
                {
                    if (available < 22)
                    {
                        error = "AIFF-C common chunk is truncated";
                        return null;
                    }
                    compression = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload + 18));
                    hasCompression = true;
                }
            }
            else if (chunk == Sound)
            {
                if (available < 8)
                {
                    error = "AIFF sound chunk is truncated";
                    return null;
                }
                uint soundOffset = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(payload));
                if (soundOffset > (uint)available - 8)
                {
                    error = "AIFF sound data offset is out of range";
                    return null;
                }
                dataOffset = payload + 8 + (int)soundOffset;
                dataLength = available - 8 - (int)soundOffset;
            }
            long next = (long)payload + size + (size & 1);
            if (next <= offset || next > data.Length)
                break;
            offset = (int)next;
        }

        if (!hasCompression)
        {
            error = "AIFF-C file has no compression type";
            return null;
        }
        if (channels is < 1 or > 2)
        {
            error = $"unsupported channel count {channels}";
            return null;
        }
        if (sampleRate is < 1 or > 384000 || double.IsNaN(sampleRate))
        {
            error = "invalid sample rate";
            return null;
        }
        if (dataOffset < 0 || dataLength <= 0)
        {
            error = "AIFF sound data is missing";
            return null;
        }

        bool littleEndian = compression == Sowt;
        bool isFloat = compression is Float32 or Float64;
        if (!littleEndian && !isFloat && compression is not (None or Twos or Raw))
        {
            error = $"unsupported AIFF compression '{FourCc(compression)}'";
            return null;
        }
        if (isFloat && bitsPerSample != (compression == Float32 ? 32 : 64))
        {
            error = $"unsupported AIFF float bit depth {bitsPerSample}";
            return null;
        }
        if (!isFloat && bitsPerSample is not (8 or 16 or 24 or 32))
        {
            error = $"unsupported AIFF bit depth {bitsPerSample}";
            return null;
        }

        int bytesPerSample = bitsPerSample / 8;
        int frameBytes = channels * bytesPerSample;
        int availableFrames = dataLength / frameBytes;
        if (availableFrames <= 0)
        {
            error = "AIFF sound data is empty";
            return null;
        }
        if (frames <= 0 || frames > availableFrames)
            frames = availableFrames;

        short[] samples = new short[(int)frames * channels];
        int source = dataOffset;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = isFloat
                ? FloatToPcm16(bitsPerSample, data.AsSpan(source), littleEndian)
                : PcmToPcm16(bitsPerSample, data.AsSpan(source), littleEndian);
            source += bytesPerSample;
        }
        return new AudioClip(path, (int)Math.Round(sampleRate), channels, samples);
    }

    private static short PcmToPcm16(int bitsPerSample, ReadOnlySpan<byte> source, bool littleEndian)
    {
        return bitsPerSample switch
        {
            8 => (short)((source[0] - 128) << 8),
            16 => littleEndian
                ? BinaryPrimitives.ReadInt16LittleEndian(source)
                : BinaryPrimitives.ReadInt16BigEndian(source),
            24 => littleEndian
                ? (short)((source[0] | (source[1] << 8) | (source[2] << 16)) >> 8)
                : (short)(((source[0] << 16) | (source[1] << 8) | source[2]) >> 8),
            _ => littleEndian
                ? (short)(BinaryPrimitives.ReadInt32LittleEndian(source) >> 16)
                : (short)(BinaryPrimitives.ReadInt32BigEndian(source) >> 16),
        };
    }

    private static short FloatToPcm16(int bitsPerSample, ReadOnlySpan<byte> source, bool littleEndian)
    {
        double value = bitsPerSample == 32
            ? (littleEndian ? BinaryPrimitives.ReadSingleLittleEndian(source) : BinaryPrimitives.ReadSingleBigEndian(source))
            : (littleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(source) : BinaryPrimitives.ReadDoubleBigEndian(source));
        if (double.IsNaN(value))
            return 0;
        return (short)Math.Round(Math.Clamp(value, -1d, 1d) * short.MaxValue);
    }

    private static double ReadExtended(ReadOnlySpan<byte> source)
    {
        ushort exponent = (ushort)(((source[0] & 0x7F) << 8) | source[1]);
        ulong mantissa = BinaryPrimitives.ReadUInt64BigEndian(source[2..]);
        double value;
        if (exponent == 0 && mantissa == 0)
            value = 0;
        else if (exponent == 0x7FFF)
            value = 0;
        else
            value = mantissa * Math.Pow(2d, exponent - 16383d - 63d);
        return (source[0] & 0x80) != 0 ? -value : value;
    }

    private static string FourCc(uint value)
    {
        Span<char> chars = stackalloc char[4];
        chars[0] = (char)((value >> 24) & 0xFF);
        chars[1] = (char)((value >> 16) & 0xFF);
        chars[2] = (char)((value >> 8) & 0xFF);
        chars[3] = (char)(value & 0xFF);
        return new string(chars);
    }
}
