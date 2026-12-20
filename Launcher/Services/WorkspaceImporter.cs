using Launcher.Models;

namespace Launcher.Services;

public sealed class WorkspaceImporter
{
    public static bool SameProject(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            if (string.Equals(NormalizePath(left), NormalizePath(right), comparison)) return true;
            return string.Equals(Path.GetFileName(left), Path.GetFileName(right), comparison);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    public static List<LauncherProject> Deduplicate(IEnumerable<LauncherProject> entries)
    {
        var result = new List<LauncherProject>();
        foreach (var project in entries.OrderByDescending(x => x.LastOpenedAt))
            if (!result.Any(existing => SameProject(existing.Path, project.Path))) result.Add(project);
        return result;
    }
    public LauncherSettings Import(LauncherSettings settings, string root)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var engineRoot = Path.GetFullPath(root);
        if (!Directory.Exists(engineRoot))
            throw new DirectoryNotFoundException($"Engine directory was not found: {engineRoot}");
        if (!File.Exists(Path.Combine(engineRoot, "Engine.sln")) || !File.Exists(Path.Combine(engineRoot, "Samples", "Editor", "Editor.csproj")))
            throw new InvalidOperationException($"The selected directory is not a valid engine workspace: {engineRoot}");

        var installations = settings.Installations.ToList();
        if (!installations.Any(x => PathsEqual(x.Path, engineRoot)))
        {
            installations.Add(new EngineInstallation
            {
                Version = EngineVersion.Read(engineRoot),
                Path = engineRoot,
                InstalledAt = DateTimeOffset.UtcNow
            });
        }

        var projects = Deduplicate(settings.Projects);
        var projectsRoot = Path.Combine(engineRoot, "Projects");
        if (Directory.Exists(projectsRoot))
        {
            var knownPaths = projects.Select(x => NormalizePath(x.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var projectPath in Directory.EnumerateFiles(projectsRoot, "*.project", SearchOption.AllDirectories)
                         .Select(Path.GetFullPath)
                         .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var normalized = NormalizePath(projectPath);
                if (!knownPaths.Add(normalized) || projects.Any(x => SameProject(x.Path, projectPath)))
                    continue;
                projects.Add(new LauncherProject
                {
                    Name = Path.GetFileNameWithoutExtension(projectPath),
                    Path = projectPath,
                    EngineVersion = EngineVersion.Read(engineRoot)
                });
            }
        }

        return settings with { Installations = installations, Projects = projects };
    }

    private static bool PathsEqual(string left, string right) => StringComparer.OrdinalIgnoreCase.Equals(NormalizePath(left), NormalizePath(right));

    private static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
