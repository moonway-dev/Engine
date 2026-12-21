using Engine.RHI;

namespace Engine.Editor.Build;

public sealed class EngineBuildProfile
{
    public string ProductName = "Game";
    public string Version = "1.0.0";
    public List<string> Scenes = [];
    public string StartupScene = string.Empty;
    public string Platform = "win-x64";
    public string Mode = "Aot";
    public string Configuration = "Debug";
    public string OutputDirectory = "Builds";
    public string ApplicationIcon = string.Empty;
    public string PackKey = string.Empty;
    // Backend the built player runs on when no --backend argument is given. Empty = the device used by the editor.
    public string TargetRhi = string.Empty;
    // Shader targets packed into the build; the runner fills this so the player can switch backends at runtime.
    public List<string> ShaderTargets = [];
}

public sealed class BuildRequest
{
    public required string ProjectRoot { get; init; }
    public required string EngineRoot { get; init; }
    public required EngineBuildProfile Profile { get; init; }
    // Backend the editor is currently rendering with; used when the profile requests "auto".
    public GraphicsBackend EditorBackend { get; init; } = GraphicsBackend.Null;
    public Action<string>? Log { get; init; }
    internal Action<int, string>? Progress { get; init; }
}

public sealed class BuildStepReport
{
    public required string Name { get; init; }
    public TimeSpan Duration { get; init; }
    public string Details { get; init; } = string.Empty;
}

public sealed class BuildReport
{
    public bool Success { get; init; }
    public TimeSpan Duration { get; init; }
    public string OutputDirectory { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public long TotalBytes { get; init; }
    public List<string> Warnings { get; init; } = [];
    public List<string> Errors { get; init; } = [];
    public List<BuildStepReport> Steps { get; init; } = [];

    public string Serialize()
    {
        System.Text.Json.JsonSerializerOptions options = new()
        {
            WriteIndented = true,
            IncludeFields = true,
        };
        return System.Text.Json.JsonSerializer.Serialize(this, options);
    }
}
