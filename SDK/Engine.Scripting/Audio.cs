namespace Engine.Scripting;

public interface IAudioClipLoader
{
    void Preload(string clip);

    bool IsClipReady(string clip);
}

public static class Audio
{
    public static IAudioClipLoader? Loader { get; set; }

    public static void Preload(string clip)
    {
        if (!string.IsNullOrWhiteSpace(clip))
            Loader?.Preload(clip);
    }

    public static bool IsClipReady(string clip) =>
        !string.IsNullOrWhiteSpace(clip) && Loader?.IsClipReady(clip) == true;
}