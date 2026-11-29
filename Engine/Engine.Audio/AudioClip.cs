namespace Engine.Audio;

internal enum AudioClipFormat
{
    Mono16,
    Stereo16,
}

internal sealed class AudioClip
{
    public AudioClip(string path, int sampleRate, int channels, short[] samples)
    {
        Path = path;
        SampleRate = sampleRate;
        Channels = channels;
        Samples = samples;
    }

    public string Path { get; }

    public int SampleRate { get; }

    public int Channels { get; }

    public short[] Samples { get; }

    public AudioClipFormat Format => Channels == 1 ? AudioClipFormat.Mono16 : AudioClipFormat.Stereo16;

    public TimeSpan Duration => SampleRate > 0 && Channels > 0
        ? TimeSpan.FromSeconds((double)Samples.Length / Channels / SampleRate)
        : TimeSpan.Zero;
}
