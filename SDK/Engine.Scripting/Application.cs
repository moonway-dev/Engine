namespace Engine.Scripting;

public static class Application
{
    internal static Func<bool>? Playing { get; set; }
    internal static Func<bool>? Editor { get; set; }
    internal static Func<string?>? ProjectPath { get; set; }
    private static string? _gameName;
    public static string GameName
    {
        get => string.IsNullOrWhiteSpace(_gameName) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(DataPath)) : _gameName;
        set => _gameName = value;
    }
    internal static Action<int>? QuitRequested { get; set; }

    public static bool IsPlaying => Playing?.Invoke() ?? false;
    public static bool IsEditor => Editor?.Invoke() ?? false;
    public static string EngineVersion => Engine.Core.EngineInfo.EngineVersion;
    public static string DataPath => ProjectPath?.Invoke() ?? AppContext.BaseDirectory;

    public static void Quit(int exitCode = 0) => QuitRequested?.Invoke(exitCode);
}
