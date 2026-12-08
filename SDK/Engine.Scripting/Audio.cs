namespace Engine.Scripting;

public interface IAudioClipLoader
{
    void Preload(string clip);

    bool IsClipReady(string clip);

    float? GetClipDuration(string clip) => null;
}

public sealed class AudioMixer(Guid id, string name, float volume = 1f)
{
    private float _volume = float.IsFinite(volume) ? Math.Clamp(volume, 0f, 1f) : 1f;

    public Guid Id { get; } = id;
    public string Name { get; } = name;

    public float Volume
    {
        get => _volume;
        set
        {
            if (float.IsFinite(value))
                _volume = Math.Clamp(value, 0f, 1f);
        }
    }
}

public interface IAudioMixerProvider
{
    float MasterVolume { get; set; }
    IEnumerable<AudioMixer> Mixers { get; }
    AudioMixer? FindMixer(Guid id);
    AudioMixer? FindMixer(string name);
}

public static class Audio
{
    public static IAudioClipLoader? Loader { get; set; }

    private static IAudioMixerProvider? MixerProvider => Loader as IAudioMixerProvider;

    public static IEnumerable<AudioMixer> Mixers => MixerProvider?.Mixers ?? [];

    public static float MasterVolume
    {
        get => MixerProvider?.MasterVolume ?? 1f;
        set
        {
            if (MixerProvider is { } provider && float.IsFinite(value))
                provider.MasterVolume = value;
        }
    }

    public static AudioMixer? FindMixer(Guid id) => MixerProvider?.FindMixer(id);

    public static AudioMixer? FindMixer(string name) => MixerProvider?.FindMixer(name);

    public static void Preload(string clip)
    {
        if (!string.IsNullOrWhiteSpace(clip))
            Loader?.Preload(clip);
    }

    public static bool IsClipReady(string clip) =>
        !string.IsNullOrWhiteSpace(clip) && Loader?.IsClipReady(clip) == true;

    public static float? GetClipDuration(string clip) =>
        string.IsNullOrWhiteSpace(clip) ? null : Loader?.GetClipDuration(clip);
}
