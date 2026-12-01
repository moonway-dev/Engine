using Engine.Core;

namespace Engine.UI;

internal static class ProjectPaths
{
    internal static string Normalize(string relative)
    {
        string normalized = relative.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.TrimStart('/');
    }

    internal static string Resolve(string root, string relative)
    {
        string rootFull = Path.GetFullPath(root);
        string combined = Path.GetFullPath(Path.Combine(rootFull, Normalize(relative)));
        if (IsInside(rootFull, combined))
            return combined;
        string trimmed = Normalize(relative);
        while (trimmed.StartsWith("../", StringComparison.Ordinal))
            trimmed = trimmed[3..];
        return Path.GetFullPath(Path.Combine(rootFull, trimmed));
    }

    internal static byte[]? ReadAllBytes(string root, string relative)
    {
        string path = Resolve(root, relative);
        byte[]? bytes = VirtualFileSystem.TryReadAllBytes(path);
        if (bytes is not null)
            return bytes;
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    private static bool IsInside(string root, string path) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}