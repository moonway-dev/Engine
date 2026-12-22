using Engine.Core;
using Engine.Scripting;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Editor;

public sealed class ProjectSwitchPreparation : IDisposable
{
    private ProjectSwitchPreparation(string path, string root, ProjectSettings settings, string? scenePath,
        SceneModel scene, ScriptingModule.ProjectChange scripts)
    {
        ProjectPath = path;
        Root = root;
        Settings = settings;
        ScenePath = scenePath;
        Scene = scene;
        Scripts = scripts;
    }

    public string ProjectPath { get; }

    public string Root { get; }

    public ProjectSettings Settings { get; }

    public string? ScenePath { get; }

    public SceneModel Scene { get; }

    internal ScriptingModule.ProjectChange Scripts { get; }

    public static ProjectSwitchPreparation Prepare(string projectFilePath, ScriptingModule scripting)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectFilePath);
        ArgumentNullException.ThrowIfNull(scripting);
        string path = Path.GetFullPath(projectFilePath);
        if (!Path.GetExtension(path).Equals(".project", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a .project file.", nameof(projectFilePath));
        if (!File.Exists(path))
            throw new FileNotFoundException("Project file was not found.", path);
        string root = Path.GetDirectoryName(path)!;
        ProjectSettings settings = ProjectSettings.Load(path);
        settings.NormalizeLayers();
        settings.AudioMixers ??= [];
        string? scenePath = string.IsNullOrWhiteSpace(settings.LastScene) ? null : Path.GetFullPath(settings.LastScene, root);
        if (scenePath is not null && ProjectFiles.IsServicePath(root, scenePath))
            scenePath = null;
        if (!File.Exists(scenePath))
            scenePath = ProjectFiles.EnumerateFiles(root)
                .Where(candidate => Path.GetExtension(candidate).Equals(".scene", StringComparison.OrdinalIgnoreCase))
                .OrderBy(candidate => candidate, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (scenePath is not null)
            settings.LastScene = Path.GetRelativePath(root, scenePath).Replace(Path.DirectorySeparatorChar, '/');

        ScriptingModule.ProjectChange scripts = scripting.PrepareProject(root);
        try
        {
            SceneModel scene = scripts.LoadScene(scenePath);
            return new ProjectSwitchPreparation(path, root, settings, scenePath, scene, scripts);
        }
        catch
        {
            scripts.Dispose();
            throw;
        }
    }

    public void Dispose() => Scripts.Dispose();
}
