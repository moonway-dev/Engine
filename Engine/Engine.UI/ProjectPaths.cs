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
        string normalized = Normalize(relative);
        if (normalized.Split('/').Any(segment => segment == "..") || Path.IsPathRooted(normalized))
            throw new ArgumentException("UI asset paths must be project-relative and cannot contain parent traversal.", nameof(relative));
        string rootFull = Path.GetFullPath(root);
        string combined = Path.GetFullPath(Path.Combine(rootFull, normalized));
        if (!IsInside(rootFull, combined) || ProjectFiles.IsServicePath(rootFull, combined))
            throw new ArgumentException("UI asset paths must stay inside the project and cannot use service directories.", nameof(relative));
        if (!File.Exists(combined) && !Directory.Exists(combined))
        {
            string alternate = AlternateUiPath(rootFull, normalized);
            if (alternate.Length > 0 && (File.Exists(alternate) || Directory.Exists(alternate)))
                return alternate;
        }
        return combined;
    }

    private static string AlternateUiPath(string root, string relative)
    {
        int separator = relative.IndexOf('/');
        string first = separator < 0 ? relative : relative[..separator];
        if (!first.Equals("Ui", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        string alternate = first.Equals("Ui", StringComparison.Ordinal) ? "UI" : "Ui";
        string path = separator < 0 ? alternate : alternate + relative[separator..];
        return Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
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