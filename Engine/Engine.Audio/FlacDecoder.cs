namespace Engine.Audio;

internal static class FlacDecoder
{
    private const uint Marker = ((uint)'f' << 24) | ((uint)'L' << 16) | ((uint)'a' << 8) | 'C';
    private const int MaxBlockSize = 65536;
    private const int MaxChannels = 8;

    public static AudioClip? Decode(string path, byte[] data, out string? error)
    {
        error = null;
        try
        {
            return DecodeCore(path, data);
        }
        catch (InvalidDataException exception)
        {
            error = exception.Message;
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or IndexOutOfRangeException or OverflowException or EndOfStreamException)
        {
            error = exception.Message;
            return null;
        }
    }

    private static AudioClip? DecodeCore(string path, byte[] data)
    {
        if (data.Length < 8 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data) != Marker)
            throw new InvalidDataException("missing fLaC marker");

        int sampleRate = 0;
        int channels = 0;
        int bitsPerSample = 0;
        long totalSamples = 0;
        int offset = 4;
        bool last = false;
        while (!last)
        {
            if (offset + 4 > data.Length)
                throw new InvalidDataException("FLAC metadata block is truncated");
            byte header = data[offset];
            last = (header & 0x80) != 0;
            int type = header & 0x7F;
            int length = (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
            offset += 4;
            if (length < 0 || offset + length > data.Length)
                throw new InvalidDataException("FLAC metadata block is truncated");
            if (type == 0)
            {
                if (length < 34)
                    throw new InvalidDataException("FLAC STREAMINFO block is truncated");
                ulong packed = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 10));
                sampleRate = (int)(packed >> 44);
                channels = (int)((packed >> 41) & 0x7) + 1;
                bitsPerSample = (int)((packed >> 36) & 0x1F) + 1;
                totalSamples = (long)(packed & 0xFFFFFFFFF);
            }
            offset += length;
        }

        if (channels is < 1 or > MaxChannels)
            throw new InvalidDataException($"unsupported channel count {channels}");
        if (channels > 2)
            throw new InvalidDataException($"unsupported channel count {channels}");
        if (sampleRate <= 0)
            throw new InvalidDataException("invalid sample rate");
        if (bitsPerSample is < 4 or > 32)
            throw new InvalidDataException($"unsupported bit depth {bitsPerSample}");

        List<short> output = totalSamples is > 0 and <= int.MaxValue / 2
            ? new List<short>((int)totalSamples * channels)
            : [];
        BitReader reader = new(data, offset);
        int[][] subframes = new int[channels][];
        while (reader.BytesRemaining >= 2)
        {
            if (!DecodeFrame(reader, subframes, data, sampleRate, bitsPerSample, out int frameSamples, out _))
                break;
            for (int i = 0; i < frameSamples; i++)
            {
                for (int channel = 0; channel < channels; channel++)
                    output.Add(ToPcm16(subframes[channel][i], bitsPerSample));
            }
        }

        if (output.Count == 0)
            throw new InvalidDataException("FLAC stream contains no samples");
        int usable = output.Count - output.Count % channels;
        if (totalSamples > 0 && usable > totalSamples * channels)
            usable = (int)totalSamples * channels;
        List<short> result = usable == output.Count ? output : output.GetRange(0, usable);
        return new AudioClip(path, sampleRate, channels, result.ToArray());
    }

    private static bool DecodeFrame(
        BitReader reader,
        int[][] subframes,
        byte[] data,
        int streamSampleRate,
        int streamBits,
        out int blockSize,
        out int frameSampleRate)
    {
        blockSize = 0;
        frameSampleRate = streamSampleRate;
        if (reader.BytesRemaining < 2)
            return false;
        int frameStart = reader.PositionInBytes;
        if (reader.ReadBits(15) != 0b111111111111100)
            return false;
        reader.ReadBits(1);
        int blockSizeCode = (int)reader.ReadBits(4);
        int sampleRateCode = (int)reader.ReadBits(4);
        int channelCode = (int)reader.ReadBits(4);
        int bitsCode = (int)reader.ReadBits(3);
        if (reader.ReadBits(1) != 0)
            throw new InvalidDataException("FLAC frame reserved bit is set");
        ReadCodedNumber(reader);
        blockSize = ResolveBlockSize(blockSizeCode, reader);
        frameSampleRate = ResolveSampleRate(sampleRateCode, reader, streamSampleRate);
        int bitsPerSample = ResolveBitsPerSample(bitsCode, streamBits);
        int channels = channelCode <= 7 ? channelCode + 1 : 2;
        if (channels > subframes.Length)
            throw new InvalidDataException("FLAC frame channel count does not match the stream");
        if (blockSize is < 1 or > MaxBlockSize)
            throw new InvalidDataException($"unsupported FLAC block size {blockSize}");
        if (bitsPerSample is < 4 or > 32)
            throw new InvalidDataException($"unsupported FLAC bit depth {bitsPerSample}");

        int headerCrcPosition = reader.PositionInBytes;
        byte headerCrc = data[headerCrcPosition];
        reader.SkipBytes(1);
        if (Crc8(data, frameStart, headerCrcPosition - frameStart) != headerCrc)
            throw new InvalidDataException("FLAC frame header CRC mismatch");

        for (int channel = 0; channel < channels; channel++)
        {
            bool side = channelCode switch
            {
                8 or 10 => channel == 1,
                9 => channel == 0,
                _ => false,
            };
            int channelBits = side ? bitsPerSample + 1 : bitsPerSample;
            int[] samples = subframes[channel];
            if (samples is null || samples.Length < blockSize)
                subframes[channel] = samples = new int[blockSize];
            DecodeSubframe(reader, samples, blockSize, channelBits);
        }
        DecorateChannels(subframes, channelCode, blockSize);

        reader.AlignToByte();
        int frameCrcPosition = reader.PositionInBytes;
        if (frameCrcPosition + 2 > data.Length)
            throw new InvalidDataException("FLAC frame is truncated");
        ushort frameCrc = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(frameCrcPosition));
        reader.SkipBytes(2);
        if (Crc16(data, frameStart, frameCrcPosition - frameStart) != frameCrc)
            throw new InvalidDataException("FLAC frame CRC mismatch");
        return true;
    }

    private static void DecorateChannels(int[][] subframes, int channelCode, int blockSize)
    {
        if (channelCode < 8)
            return;
        int[] first = subframes[0];
        int[] second = subframes[1];
        switch (channelCode)
        {
            case 8:
                for (int i = 0; i < blockSize; i++)
                    second[i] = first[i] - second[i];
                break;
            case 9:
                for (int i = 0; i < blockSize; i++)
                    first[i] = second[i] + first[i];
                break;
            case 10:
                for (int i = 0; i < blockSize; i++)
                {
                    int side = second[i];
                    int mid = (first[i] << 1) | (side & 1);
                    first[i] = (mid + side) >> 1;
                    second[i] = (mid - side) >> 1;
                }
                break;
            default:
                throw new InvalidDataException("FLAC frame uses a reserved channel assignment");
        }
    }

    private static void DecodeSubframe(BitReader reader, int[] samples, int blockSize, int bitsPerSample)
    {
        if (reader.ReadBits(1) != 0)
            throw new InvalidDataException("FLAC subframe padding bit is set");
        int type = (int)reader.ReadBits(6);
        int wasted = reader.ReadBits(1) == 1 ? reader.ReadUnary() + 1 : 0;
        int effectiveBits = bitsPerSample - wasted;
        if (effectiveBits <= 0)
            throw new InvalidDataException("FLAC subframe discards every bit");
        switch (type)
        {
            case 0:
            {
                int value = reader.ReadSigned(effectiveBits);
                for (int i = 0; i < blockSize; i++)
                    samples[i] = value;
                break;
            }
            case 1:
                for (int i = 0; i < blockSize; i++)
                    samples[i] = reader.ReadSigned(effectiveBits);
                break;
            case >= 8 and <= 12:
                DecodeFixed(reader, samples, blockSize, effectiveBits, type - 8);
                break;
            case >= 32:
                DecodeLpc(reader, samples, blockSize, effectiveBits, type - 31);
                break;
            default:
                throw new InvalidDataException($"unsupported FLAC subframe type {type}");
        }
        if (wasted > 0)
        {
            for (int i = 0; i < blockSize; i++)
                samples[i] <<= wasted;
        }
    }

    private static void DecodeFixed(BitReader reader, int[] samples, int blockSize, int bitsPerSample, int order)
    {
        for (int i = 0; i < order; i++)
            samples[i] = reader.ReadSigned(bitsPerSample);
        DecodeResidual(reader, samples, blockSize, order);
        for (int i = order; i < blockSize; i++)
        {
            int prediction = order switch
            {
                0 => 0,
                1 => samples[i - 1],
                2 => (2 * samples[i - 1]) - samples[i - 2],
                3 => (3 * samples[i - 1]) - (3 * samples[i - 2]) + samples[i - 3],
                _ => (4 * samples[i - 1]) - (6 * samples[i - 2]) + (4 * samples[i - 3]) - samples[i - 4],
            };
            samples[i] += prediction;
        }
    }

    private static void DecodeLpc(BitReader reader, int[] samples, int blockSize, int bitsPerSample, int order)
    {
        if (order > blockSize)
            throw new InvalidDataException("FLAC LPC order exceeds the block size");
        for (int i = 0; i < order; i++)
            samples[i] = reader.ReadSigned(bitsPerSample);
        int precision = (int)reader.ReadBits(4) + 1;
        int shift = reader.ReadSigned(5);
        if (shift < 0)
            throw new InvalidDataException("FLAC LPC shift is negative");
        int[] coefficients = new int[order];
        for (int i = 0; i < order; i++)
            coefficients[i] = reader.ReadSigned(precision);
        DecodeResidual(reader, samples, blockSize, order);
        for (int i = order; i < blockSize; i++)
        {
            long sum = 0;
            for (int j = 0; j < order; j++)
                sum += (long)coefficients[j] * samples[i - 1 - j];
            samples[i] += (int)(sum >> shift);
        }
    }

    private static void DecodeResidual(BitReader reader, int[] samples, int blockSize, int predictorOrder)
    {
        int method = (int)reader.ReadBits(2);
        int parameterBits = method switch
        {
            0 => 4,
            1 => 5,
            _ => throw new InvalidDataException("unsupported FLAC residual coding method"),
        };
        int escape = (1 << parameterBits) - 1;
        int partitionOrder = (int)reader.ReadBits(4);
        int partitions = 1 << partitionOrder;
        int partitionSamples = blockSize >> partitionOrder;
        if (partitionSamples << partitionOrder != blockSize || partitionSamples <= predictorOrder)
            throw new InvalidDataException("invalid FLAC residual partitioning");
        int index = predictorOrder;
        for (int partition = 0; partition < partitions; partition++)
        {
            int count = partition == 0 ? partitionSamples - predictorOrder : partitionSamples;
            int parameter = (int)reader.ReadBits(parameterBits);
            if (parameter == escape)
            {
                int rawBits = (int)reader.ReadBits(5);
                for (int i = 0; i < count; i++)
                    samples[index++] = rawBits == 0 ? 0 : reader.ReadSigned(rawBits);
                continue;
            }
            for (int i = 0; i < count; i++)
            {
                int quotient = reader.ReadUnary();
                uint remainder = reader.ReadBits(parameter);
                uint folded = ((uint)quotient << parameter) | remainder;
                samples[index++] = (int)(folded >> 1) ^ -(int)(folded & 1);
            }
        }
    }

    private static int ResolveBlockSize(int code, BitReader reader) => code switch
    {
        0 => throw new InvalidDataException("FLAC frame uses a reserved block size code"),
        1 => 192,
        >= 2 and <= 5 => 576 << (code - 2),
        6 => (int)reader.ReadBits(8) + 1,
        7 => (int)reader.ReadBits(16) + 1,
        _ => 1 << code,
    };

    private static int ResolveSampleRate(int code, BitReader reader, int streamSampleRate) => code switch
    {
        0 => streamSampleRate,
        1 => 88200,
        2 => 176400,
        3 => 192000,
        4 => 8000,
        5 => 16000,
        6 => 22050,
        7 => 24000,
        8 => 32000,
        9 => 44100,
        10 => 48000,
        11 => 96000,
        12 => (int)reader.ReadBits(8) * 1000,
        13 => (int)reader.ReadBits(16),
        14 => (int)reader.ReadBits(16) * 10,
        _ => throw new InvalidDataException("FLAC frame uses a forbidden sample rate code"),
    };

    private static int ResolveBitsPerSample(int code, int streamBits) => code switch
    {
        0 => streamBits,
        1 => 8,
        2 => 12,
        4 => 16,
        5 => 20,
        6 => 24,
        7 => 32,
        _ => throw new InvalidDataException("FLAC frame uses a reserved bit depth code"),
    };

    private static void ReadCodedNumber(BitReader reader)
    {
        uint first = reader.ReadBits(8);
        if ((first & 0x80) == 0)
            return;
        int length = 0;
        for (uint mask = 0x80; (first & mask) != 0; mask >>= 1)
            length++;
        if (length < 2 || length > 7)
            throw new InvalidDataException("invalid FLAC frame number encoding");
        for (int i = 1; i < length; i++)
        {
            uint continuation = reader.ReadBits(8);
            if ((continuation & 0xC0) != 0x80)
                throw new InvalidDataException("invalid FLAC frame number continuation byte");
        }
    }

    private static short ToPcm16(int value, int bitsPerSample) => bitsPerSample switch
    {
        >= 16 => (short)(value >> (bitsPerSample - 16)),
        _ => (short)(value << (16 - bitsPerSample)),
    };

    internal static byte Crc8(byte[] data, int offset, int length)
    {
        byte crc = 0;
        for (int i = 0; i < length; i++)
        {
            crc ^= data[offset + i];
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
        }
        return crc;
    }

    internal static ushort Crc16(byte[] data, int offset, int length)
    {
        ushort crc = 0;
        for (int i = 0; i < length; i++)
        {
            crc ^= (ushort)(data[offset + i] << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x8005) : (ushort)(crc << 1);
        }
        return crc;
    }

    private sealed class BitReader(byte[] data, int offset)
    {
        private readonly byte[] _data = data;
        private int _position = offset * 8;

        public int Position => _position;

        public int PositionInBytes => _position >> 3;

        public int BytesRemaining => _data.Length - PositionInBytes;

        public uint ReadBits(int count)
        {
            if (count < 0 || count > 32)
                throw new InvalidDataException("invalid FLAC bit count");
            uint result = 0;
            for (int i = 0; i < count; i++)
            {
                int bitPosition = _position + i;
                if ((bitPosition >> 3) >= _data.Length)
                    throw new EndOfStreamException();
                int bit = (_data[bitPosition >> 3] >> (7 - (bitPosition & 7))) & 1;
                result = (result << 1) | (uint)bit;
            }
            _position += count;
            return result;
        }

        public int ReadSigned(int count)
        {
            if (count <= 0)
                return 0;
            uint value = ReadBits(count);
            if (count == 32)
                return (int)value;
            uint sign = 1u << (count - 1);
            return (int)((value ^ sign) - sign);
        }

        public int ReadUnary()
        {
            int count = 0;
            while (ReadBits(1) == 0)
            {
                count++;
                if (count > 1 << 20)
                    throw new InvalidDataException("invalid FLAC unary code");
            }
            return count;
        }

        public void AlignToByte() => _position = (_position + 7) & ~7;

        public void SkipBytes(int count) => _position += count * 8;
    }
}
