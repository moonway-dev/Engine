namespace Engine.Core;

public static class ProjectFilePath
{
    public static string Default(string projectRoot)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        return Path.Combine(root, Path.GetFileName(root) + ".project");
    }

    public static string Resolve(string projectRoot)
    {
        string preferred = Default(projectRoot);
        if (VirtualFileSystem.Exists(preferred))
            return preferred;

        string root = Path.GetDirectoryName(preferred)!;
        string legacy = Path.Combine(root, "Project.project");
        IEnumerable<string> files = VirtualFileSystem.IsMounted
            ? VirtualFileSystem.EnumerateFiles().Where(path =>
                string.Equals(Path.GetDirectoryName(path), root, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                && path.EndsWith(".project", StringComparison.OrdinalIgnoreCase))
            : Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.project") : [];
        return files.OrderBy(path => string.Equals(path, legacy, StringComparison.OrdinalIgnoreCase))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .FirstOrDefault() ?? preferred;
    }
}
