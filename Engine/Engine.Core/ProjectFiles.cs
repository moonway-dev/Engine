namespace Engine.Core;

public static class ProjectFiles
{
    public static bool IsServiceDirectoryName(string name) =>
        name.StartsWith('.')
        || name.Equals("Builds", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Cache", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Logs", StringComparison.OrdinalIgnoreCase)
        || name.Equals("bin", StringComparison.OrdinalIgnoreCase)
        || name.Equals("obj", StringComparison.OrdinalIgnoreCase);

    public static bool IsServiceDirectory(string path) =>
        IsServiceDirectoryName(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)))
        || File.Exists(Path.Combine(path, "Data", "manifest.bin"));

    public static bool IsServicePath(string rootDirectory, string path)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        string full = Path.GetFullPath(path);
        string relative = Path.GetRelativePath(root, full);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return true;
        string[] segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index < segments.Length - 1; index++)
            if (IsServiceDirectoryName(segments[index]))
                return true;
        return false;
    }

    public static IEnumerable<string> EnumerateFiles(string rootDirectory, string? excludedDirectory = null)
    {
        string root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(root))
            yield break;
        string? excluded = string.IsNullOrWhiteSpace(excludedDirectory)
            ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludedDirectory, root));
        EnumerationOptions options = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        Stack<string> pending = new();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            foreach (string path in Directory.EnumerateFiles(directory, "*", options))
                yield return path;
            foreach (string child in Directory.EnumerateDirectories(directory, "*", options))
            {
                if (IsServiceDirectory(child)
                    || string.Equals(child, excluded, StringComparison.OrdinalIgnoreCase))
                    continue;
                pending.Push(child);
            }
        }
    }
}
