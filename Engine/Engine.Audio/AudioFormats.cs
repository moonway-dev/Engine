namespace Engine.Audio;

public static class AudioFormats
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".ogg", ".mp3", ".flac", ".aiff", ".aif", ".aifc",
    };

    public static IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public static bool IsSupportedExtension(string extension) =>
        !string.IsNullOrEmpty(extension) && Extensions.Contains(extension);
}
