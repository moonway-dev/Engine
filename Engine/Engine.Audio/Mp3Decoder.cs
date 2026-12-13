using NLayer;

namespace Engine.Audio;

internal static class Mp3Decoder
{
    public static AudioClip? Decode(string path, byte[] data, out string? error)
    {
        error = null;
        try
        {
            using MemoryStream stream = new(data, writable: false);
            using MpegFile file = new(stream);
            if (file.Channels is < 1 or > 2)
            {
                error = $"unsupported channel count {file.Channels}";
                return null;
            }
            if (file.SampleRate <= 0)
            {
                error = "invalid sample rate";
                return null;
            }

            long estimated = file.Length > 0 ? file.Length / sizeof(float) : 0;
            int capacity = estimated is > 0 and <= int.MaxValue ? (int)estimated : file.Channels * 8192;
            short[] samples = new short[capacity];
            float[] buffer = new float[file.Channels * 8192];
            int count = 0;
            int read;
            while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                int required = checked(count + read);
                if (required > samples.Length)
                    Array.Resize(ref samples, Math.Max(required, samples.Length <= int.MaxValue / 2 ? samples.Length * 2 : int.MaxValue));
                for (int i = 0; i < read; i++)
                    samples[count + i] = ToPcm16(buffer[i]);
                count = required;
            }
            if (count == 0)
            {
                error = "MP3 stream contains no samples";
                return null;
            }
            int usable = count - count % file.Channels;
            if (samples.Length != usable)
                Array.Resize(ref samples, usable);
            return new AudioClip(path, file.SampleRate, file.Channels, samples);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or EndOfStreamException or IndexOutOfRangeException)
        {
            error = exception.Message;
            return null;
        }
    }

    private static short ToPcm16(float value)
    {
        if (float.IsNaN(value))
            return 0;
        return (short)MathF.Round(Math.Clamp(value, -1f, 1f) * short.MaxValue);
    }
}
