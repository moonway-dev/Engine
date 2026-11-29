using System.Buffers.Binary;

namespace Engine.Audio;

internal static class WavDecoder
{
    private const uint Riff = 0x46464952;
    private const uint Wave = 0x45564157;
    private const uint FormatChunk = 0x20746D66;
    private const uint DataChunk = 0x61746164;

    public static AudioClip? Decode(string path, byte[] data, out string? error)
    {
        error = null;
        if (data.Length < 12)
        {
            error = "file is too small to be a WAV file";
            return null;
        }
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != Riff
            || BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)) != Wave)
        {
            error = "missing RIFF/WAVE header";
            return null;
        }

        int channels = 0;
        int sampleRate = 0;
        int bitsPerSample = 0;
        int format = 0;
        int blockAlign = 0;
        int dataOffset = -1;
        int dataLength = 0;

        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            uint chunk = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset + 4));
            int payload = offset + 8;
            if (size < 0 || payload > data.Length)
                break;
            int available = Math.Min(size, data.Length - payload);
            if (chunk == FormatChunk)
            {
                if (available < 16)
                {
                    error = "WAV format chunk is truncated";
                    return null;
                }
                format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(payload));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(payload + 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(payload + 4));
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(payload + 12));
                bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(payload + 14));
                if (format == 0xFFFE && available >= 40)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(payload + 24));
            }
            else if (chunk == DataChunk)
            {
                dataOffset = payload;
                dataLength = available;
            }
            long next = (long)payload + size + (size & 1);
            if (next <= offset || next > data.Length)
                break;
            offset = (int)next;
        }

        if (channels is < 1 or > 2)
        {
            error = $"unsupported channel count {channels}";
            return null;
        }
        if (sampleRate <= 0)
        {
            error = "invalid sample rate";
            return null;
        }
        if (format is not (1 or 3))
        {
            error = $"unsupported WAV encoding {format}";
            return null;
        }
        if (format == 1 && bitsPerSample is not (8 or 16 or 24 or 32))
        {
            error = $"unsupported PCM bit depth {bitsPerSample}";
            return null;
        }
        if (format == 3 && bitsPerSample != 32)
        {
            error = $"unsupported float bit depth {bitsPerSample}";
            return null;
        }
        if (dataOffset < 0 || dataLength <= 0)
        {
            error = "WAV data chunk is missing";
            return null;
        }

        int bytesPerSample = bitsPerSample / 8;
        int frameBytes = channels * bytesPerSample;
        if (frameBytes <= 0)
        {
            error = "invalid WAV block size";
            return null;
        }
        if (blockAlign > 0 && blockAlign != frameBytes)
        {
            error = "WAV block alignment does not match the format";
            return null;
        }

        int frames = dataLength / frameBytes;
        if (frames <= 0)
        {
            error = "WAV data chunk is empty";
            return null;
        }
        short[] samples = new short[frames * channels];
        int source = dataOffset;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = format == 3
                ? FloatToPcm16(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(source)))
                : bitsPerSample switch
                {
                    8 => (short)((data[source] - 128) << 8),
                    16 => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(source)),
                    24 => (short)((data[source] | (data[source + 1] << 8) | (data[source + 2] << 16)) >> 8),
                    _ => (short)(BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(source)) >> 16),
                };
            source += bytesPerSample;
        }
        return new AudioClip(path, sampleRate, channels, samples);
    }

    private static short FloatToPcm16(int bits)
    {
        float value = BitConverter.Int32BitsToSingle(bits);
        if (float.IsNaN(value))
            return 0;
        value = Math.Clamp(value, -1f, 1f);
        return (short)MathF.Round(value * short.MaxValue);
    }
}
