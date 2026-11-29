using NVorbis;

namespace Engine.Audio;

internal static class OggDecoder
{
    public static AudioClip? Decode(string path, byte[] data, out string? error)
    {
        error = null;
        try
        {
            using MemoryStream stream = new(data, writable: false);
            using VorbisReader reader = new(stream, false);
            if (reader.Channels is < 1 or > 2)
            {
                error = $"unsupported channel count {reader.Channels}";
                return null;
            }
            if (reader.SampleRate <= 0)
            {
                error = "invalid sample rate";
                return null;
            }

            long estimated = reader.TotalSamples > 0
                ? reader.TotalSamples * reader.Channels
                : 0;
            List<short> samples = estimated is > 0 and <= int.MaxValue
                ? new List<short>((int)estimated)
                : [];
            float[] buffer = new float[reader.Channels * 4096];
            int read;
            while ((read = reader.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                for (int i = 0; i < read; i++)
                {
                    float value = buffer[i];
                    samples.Add(float.IsNaN(value)
                        ? (short)0
                        : (short)MathF.Round(Math.Clamp(value, -1f, 1f) * short.MaxValue));
                }
            }
            if (samples.Count == 0)
            {
                error = "Ogg stream contains no samples";
                return null;
            }
            int usable = samples.Count - samples.Count % reader.Channels;
            return new AudioClip(path, reader.SampleRate, reader.Channels, samples.GetRange(0, usable).ToArray());
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or EndOfStreamException)
        {
            error = exception.Message;
            return null;
        }
    }
}
