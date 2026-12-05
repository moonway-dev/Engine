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

            long estimated = file.Length > 0 && file.Channels > 0
                ? file.Length / sizeof(float) / file.Channels
                : 0;
            List<short> samples = estimated is > 0 and <= int.MaxValue / 2
                ? new List<short>((int)estimated * file.Channels)
                : [];
            float[] buffer = new float[file.Channels * 8192];
            int read;
            while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                    samples.Add(ToPcm16(buffer[i]));
            }
            if (samples.Count == 0)
            {
                error = "MP3 stream contains no samples";
                return null;
            }
            int usable = samples.Count - samples.Count % file.Channels;
            return new AudioClip(path, file.SampleRate, file.Channels, samples.GetRange(0, usable).ToArray());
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
