using Engine.Core;

namespace Engine.Assets;

public static class PrimitiveMeshAssets
{
    private const string EnginePrefix = "engine:primitives/";
    private const string LegacyPrefix = "Models/Primitives/";
    private const string ResourcePrefix = "Engine.Assets.Models.Primitives.";

    private static readonly HashSet<string> Files = typeof(PrimitiveMeshAssets).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
        .Select(name => name[ResourcePrefix.Length..])
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static string EngineKey(string name) => $"{EnginePrefix}{name.ToLowerInvariant()}.obj";

    internal static bool IsEngineKey(string key) => key.StartsWith(EnginePrefix, StringComparison.OrdinalIgnoreCase);

    internal static string ResolveAlias(string projectRoot, string key)
    {
        if (IsEngineKey(key))
            return key.ToLowerInvariant();
        string normalized = key.Replace('\\', '/');
        if (normalized.StartsWith(LegacyPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string file = normalized[LegacyPrefix.Length..];
            return Files.Contains(file) && !VirtualFileSystem.Exists(Path.Combine(projectRoot, normalized))
                ? EnginePrefix + file.ToLowerInvariant()
                : key;
        }
        if (string.IsNullOrWhiteSpace(key) || !key.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            return key;
        string name = key.ToLowerInvariant();
        string path = $"{LegacyPrefix}{name}.obj";
        if (VirtualFileSystem.Exists(Path.Combine(projectRoot, path)))
            return path;
        return Files.Contains(name + ".obj") ? EngineKey(name) : key;
    }

    internal static Stream OpenRead(string key) =>
        typeof(PrimitiveMeshAssets).Assembly.GetManifestResourceStream(ResourcePrefix + key[EnginePrefix.Length..].ToLowerInvariant())
        ?? throw new FileNotFoundException($"Engine primitive '{key}' was not found.", key);
}
