using Engine.Animation;
using Engine.Core;
using Engine.Scene;

namespace Engine.Assets;

public static class ModelAnimationImporter
{
    public const string ImportFolderName = "Imported";

    public static IReadOnlyList<AssetReference> Import(
        string modelPath,
        ModelData model,
        string projectRoot,
        AnimationClipAssetStore clips,
        Action<string>? diagnostic = null)
    {
        if (model.Clips.Length == 0 || string.IsNullOrWhiteSpace(projectRoot) || VirtualFileSystem.IsMounted)
            return [];
        string stem = SanitizeIdentifier(Path.GetFileNameWithoutExtension(modelPath));
        string folder = Path.Combine(projectRoot, ImportFolderName, stem);
        string relativeFolder = ImportFolderName + "/" + stem;
        Directory.CreateDirectory(folder);
        List<AssetReference> result = [];
        HashSet<string> usedNames = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < model.Clips.Length; index++)
        {
            AnimationClip clip = model.Clips[index];
            string clipName = UniqueName(SanitizeIdentifier(clip.Name), index, usedNames);
            string clipPath = Path.Combine(folder, clipName + ".anim");
            if (File.Exists(clipPath))
            {
                result.Add(clips.Catalog.GetReference(clipPath));
                continue;
            }
            try
            {
                AnimationClipAsset asset = AnimationClipAsset.FromClip(clip, model.Skeleton);
                asset.Name = clip.Name;
                result.Add(clips.Create(clipPath, asset));
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                diagnostic?.Invoke($"Animation clip '{relativeFolder}/{clipName}.anim': {exception.Message}");
            }
        }
        return result;
    }

    private static string UniqueName(string name, int index, HashSet<string> used)
    {
        string candidate = string.IsNullOrEmpty(name) ? "clip" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) : name;
        if (used.Add(candidate))
            return candidate;
        for (int suffix = 1; suffix < 4096; suffix++)
        {
            string next = candidate + "_" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (used.Add(next))
                return next;
        }
        throw new InvalidOperationException($"Cannot build a unique name for '{candidate}'.");
    }

    private static string SanitizeIdentifier(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "clip";
        Span<char> buffer = stackalloc char[value.Length];
        int length = 0;
        foreach (char character in value)
        {
            char sanitized = char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' ? character : '_';
            buffer[length++] = sanitized;
        }
        string result = new(buffer[..length]);
        return result.Length == 0 ? "clip" : result;
    }
}
