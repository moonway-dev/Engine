using Engine.Core;

namespace Engine.Audio;

internal static class AudioClipLoader
{
    public static AudioClip? Load(string path, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "clip path is empty";
            return null;
        }

        byte[]? data = VirtualFileSystem.TryReadAllBytes(path);
        if (data is null)
        {
            error = $"file '{path}' was not found";
            return null;
        }

        string extension = Path.GetExtension(path);
        try
        {
            AudioClip? clip = extension.ToLowerInvariant() switch
            {
                ".wav" => WavDecoder.Decode(path, data, out error),
                ".ogg" => OggDecoder.Decode(path, data, out error),
                ".mp3" => Mp3Decoder.Decode(path, data, out error),
                ".flac" => FlacDecoder.Decode(path, data, out error),
                ".aiff" or ".aif" or ".aifc" => AiffDecoder.Decode(path, data, out error),
                _ => null,
            };
            if (clip is null && error is null)
                error = $"unsupported audio format '{extension}'";
            return clip;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            error = exception.Message;
            return null;
        }
    }
}
