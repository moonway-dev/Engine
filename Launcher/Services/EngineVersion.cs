using System.Text.RegularExpressions;

namespace Launcher.Services;

public static class EngineVersion
{
    public static string Read(string root)
    {
        try
        {
            var file = Path.Combine(root, "Engine.sln");
            if (!File.Exists(file)) return "Version unavailable";
            var solution = File.ReadAllText(file);
            var match = Regex.Match(solution, @"(?m)^\s*GlobalSection\(EngineVersion\)\s*=\s*preSolution\s*\r?\n\s*Version\s*=\s*([^\r\n]+)\s*\r?\n\s*EndGlobalSection\s*$");
            return match.Success ? match.Groups[1].Value.Trim() : "Version unavailable";
        }
        catch (IOException) { return "Version unavailable"; }
        catch (UnauthorizedAccessException) { return "Version unavailable"; }
    }
}
