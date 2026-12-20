namespace Launcher.Models;

public sealed record LauncherProject
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public DateTimeOffset LastOpenedAt { get; init; }
    public string EngineVersion { get; init; } = "";
}

public sealed record EngineInstallation
{
    public required string Version { get; init; }
    public required string Path { get; init; }
    public string RepositoryUrl { get; init; } = "";
    public string Branch { get; init; } = "main";
    public DateTimeOffset? InstalledAt { get; init; }
}

public sealed record LauncherSettings
{
    public string ProjectsDirectory { get; init; } = "";
    public string InstallationsDirectory { get; init; } = "";
    public string RepositoryUrl { get; init; } = "";
    public string DefaultBranch { get; init; } = "main";
    public string DefaultBackend { get; init; } = "dx12";
    public List<LauncherProject> Projects { get; init; } = [];
    public List<EngineInstallation> Installations { get; init; } = [];
}

