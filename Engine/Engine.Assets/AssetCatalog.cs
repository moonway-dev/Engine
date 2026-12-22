using System.Text.Json;
using Engine.Core;
using Engine.Scene;

namespace Engine.Assets;

public sealed class AssetCatalog
{
    private readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _diagnostics = [];
    private readonly string? _excludedDirectory;
    private DateTime _nextMissingGuidRefresh;

    public AssetCatalog(string rootDirectory, string? excludedDirectory = null)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        _excludedDirectory = excludedDirectory;
        Directory.CreateDirectory(RootDirectory);
        Refresh();
    }

    public string RootDirectory { get; }
    public IReadOnlyList<string> Diagnostics => _diagnostics;
    public event Action<string>? Diagnostic;

    public AssetReference GetReference(string path)
    {
        string fullPath = Contain(ResolvePathForLookup(new AssetReference(path)));
        if (!_ids.TryGetValue(fullPath, out string? id))
        {
            if (!VirtualFileSystem.Exists(fullPath))
                throw new FileNotFoundException("Asset does not exist.", fullPath);
            id = ReadOrCreateId(fullPath, allowCreate: !VirtualFileSystem.IsMounted);
            if (_paths.TryGetValue(id, out string? existing) && !existing.Equals(fullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Duplicate asset GUID '{id}' at '{fullPath}' and '{existing}'.");
            _ids[fullPath] = id;
            _paths[id] = fullPath;
        }
        return new AssetReference("guid:" + id);
    }

    public string ResolvePath(AssetReference reference) => CheckReparsePoints(ResolvePathForLookup(reference));

    internal string ResolvePathForLookup(AssetReference reference)
    {
        if (reference.IsEmpty)
            throw new ArgumentException("Asset reference is empty.", nameof(reference));
        if (!reference.Key.StartsWith("guid:", StringComparison.OrdinalIgnoreCase))
            return ResolveLegacyPath(NormalizePath(reference.Key), reference.Key);
        string id = ParseId(reference.Key[5..]);
        if (!_paths.TryGetValue(id, out string? path))
        {
            RefreshForMissingAsset();
            if (!_paths.TryGetValue(id, out path))
                throw new FileNotFoundException($"Unknown asset GUID '{id}'.");
        }
        return NormalizePath(path);
    }

    internal void RefreshForMissingAsset()
    {
        if (VirtualFileSystem.IsMounted || DateTime.UtcNow < _nextMissingGuidRefresh)
            return;
        Refresh();
        _nextMissingGuidRefresh = DateTime.UtcNow.AddSeconds(1);
    }

    public void Rename(AssetReference reference, string newPath)
    {
        string source = ResolvePath(reference);
        GetReference(source);
        string destination = Contain(newPath);
        if (File.Exists(destination) || File.Exists(destination + ".meta"))
            throw new IOException("An asset or metadata already exists at the destination.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Move(source, destination);
        try
        {
            File.Move(source + ".meta", destination + ".meta");
        }
        catch
        {
            File.Move(destination, source);
            throw;
        }
        Refresh();
    }

    public void Refresh()
    {
        _diagnostics.Clear();
        Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> ids = new(StringComparer.OrdinalIgnoreCase);
        bool mounted = VirtualFileSystem.IsMounted;
        IEnumerable<string> files = mounted
            ? VirtualFileSystem.EnumerateFiles()
                .Where(path => path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                .Select(path => path[..^5]).Where(VirtualFileSystem.Exists)
            : EnumerateProjectFiles(RootDirectory, _excludedDirectory);
        foreach (string path in files.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                string id = ReadOrCreateId(path, allowCreate: !mounted);
                if (paths.TryGetValue(id, out string? duplicate))
                {
                    Report($"Duplicate asset GUID '{id}' at '{duplicate}' and '{path}'.");
                    continue;
                }
                paths[id] = path;
                ids[path] = id;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                if (mounted && exception is FileNotFoundException)
                    continue;
                Report($"Asset metadata '{path}': {exception.Message}");
                if (_ids.TryGetValue(path, out string? oldId) && !paths.ContainsKey(oldId))
                {
                    paths[oldId] = path;
                    ids[path] = oldId;
                }
            }
        }
        _paths.Clear();
        _ids.Clear();
        foreach (var pair in paths)
            _paths.Add(pair.Key, pair.Value);
        foreach (var pair in ids)
            _ids.Add(pair.Key, pair.Value);
    }

    public static IEnumerable<string> EnumerateProjectFiles(string rootDirectory, string? excludedDirectory = null) =>
        ProjectFiles.EnumerateFiles(rootDirectory, excludedDirectory);

    internal string Contain(string path) => CheckReparsePoints(NormalizePath(path));

    private string ResolveLegacyPath(string normalized, string requested)
    {
        if (Path.IsPathRooted(requested) || ProjectFiles.IsServicePath(RootDirectory, normalized))
            return normalized;
        if (Exists(normalized))
            return normalized;
        string relative = Path.GetRelativePath(RootDirectory, normalized);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return normalized;
        string firstSegment = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        if (firstSegment.Equals("Ui", StringComparison.OrdinalIgnoreCase))
        {
            string alternate = firstSegment.Equals("Ui", StringComparison.Ordinal) ? "UI" : "Ui";
            string alias = NormalizePath(Path.Combine(alternate, relative[firstSegment.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            if (Exists(alias))
                return alias;
        }
        string legacyDirectory = LegacyDirectoryFor(relative);
        if (legacyDirectory.Length > 0)
        {
            string candidate = NormalizePath(Path.Combine(legacyDirectory, relative));
            if (Exists(candidate))
                return candidate;
            string prefix = legacyDirectory + Path.DirectorySeparatorChar;
            if (relative.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string stripped = NormalizePath(relative[prefix.Length..]);
                if (Exists(stripped))
                    return stripped;
            }
        }
        return normalized;
    }

    private static string LegacyDirectoryFor(string relative)
    {
        string extension = Path.GetExtension(relative);
        if (extension.Length == 0)
            return string.Empty;
        return extension.ToLowerInvariant() switch
        {
            ".scene" => "Scenes",
            ".prefab" => "Prefabs",
            ".mat" or ".material" => "Materials",
            ".xaml" or ".panel" => "Ui",
            ".terrain" => "Terrain",
            ".anim" or ".animlib" => "Animation",
            ".slang" or ".hlsl" or ".glsl" => "Shaders",
            ".dll" => "Plugins",
            ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp" or ".hdr" or ".psd" or ".gif" or ".exr" => "Textures",
            ".wav" or ".ogg" or ".mp3" or ".flac" or ".aiff" or ".aif" or ".aifc" => "Audio",
            _ when ModelImporter.IsSupportedExtension(extension) => "Models",
            _ => string.Empty,
        };
    }

    private static bool Exists(string path) => VirtualFileSystem.Exists(path) || File.Exists(path) || Directory.Exists(path);

    private string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string relative = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == ".."))
            throw new ArgumentException("Asset paths cannot contain parent traversal.", nameof(path));
        string fullPath = Path.GetFullPath(Path.Combine(RootDirectory, path));
        string prefix = Path.TrimEndingDirectorySeparator(RootDirectory) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Asset path must be inside the asset root.", nameof(path));
        if (ProjectFiles.IsServicePath(RootDirectory, fullPath))
            throw new ArgumentException("Asset paths cannot use service directories.", nameof(path));
        return fullPath;
    }

    private string CheckReparsePoints(string path)
    {
        for (string? current = path; current is not null && !current.Equals(RootDirectory, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Asset paths cannot traverse symbolic links or junctions.", nameof(path));
        }
        return path;
    }

    private static string ReadOrCreateId(string path, bool allowCreate)
    {
        string metadataPath = path + ".meta";
        if (Engine.Core.VirtualFileSystem.IsMounted && Engine.Core.VirtualFileSystem.Exists(metadataPath))
        {
            string text = Engine.Core.VirtualFileSystem.ReadAllText(metadataPath);
            using JsonDocument document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("Guid", out JsonElement value) && !document.RootElement.TryGetProperty("guid", out value))
                throw new InvalidDataException("Metadata has no GUID.");
            return ParseId(value.GetString() ?? string.Empty);
        }
        if (File.Exists(metadataPath))
        {
            if ((File.GetAttributes(metadataPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Asset metadata cannot be a symbolic link.");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(metadataPath));
            if (!document.RootElement.TryGetProperty("Guid", out JsonElement value) && !document.RootElement.TryGetProperty("guid", out value))
                throw new InvalidDataException("Metadata has no GUID.");
            return ParseId(value.GetString() ?? string.Empty);
        }
        if (!allowCreate)
            throw new FileNotFoundException("Asset metadata not found.", metadataPath);
        string id = Guid.NewGuid().ToString("N");
        using FileStream stream = new(metadataPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, new AssetMetadata { Guid = id }, AssetMetadataJsonContext.Default.AssetMetadata);
        return id;
    }

    private static string ParseId(string id) => Guid.TryParse(id, out Guid guid) && guid != Guid.Empty
        ? guid.ToString("N")
        : throw new InvalidDataException($"Invalid asset GUID '{id}'.");

    private void Report(string message)
    {
        _diagnostics.Add(message);
        Diagnostic?.Invoke(message);
    }
}
[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.Unspecified)]
[System.Text.Json.Serialization.JsonSerializable(typeof(AssetMetadata))]
internal partial class AssetMetadataJsonContext : System.Text.Json.Serialization.JsonSerializerContext
{
}
internal sealed record AssetMetadata
{
    public int Version { get; init; } = 1;
    public required string Guid { get; init; }
}
