using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Engine.Editor.Build;

internal static class NativeAotBuildTools
{
    internal static bool CanTarget(string runtimeIdentifier) => runtimeIdentifier switch
    {
        "win-x64" => OperatingSystem.IsWindows(),
        "linux-x64" => OperatingSystem.IsLinux(),
        "osx-arm64" => OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64,
        _ => false,
    };

    internal static bool TryConfigure(ProcessStartInfo startInfo, string runtimeIdentifier)
    {
        if (!OperatingSystem.IsWindows() || !runtimeIdentifier.Equals("win-x64", StringComparison.OrdinalIgnoreCase))
            return false;
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string vswhere = Path.Combine(programs, "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (!File.Exists(vswhere))
            return false;
        ProcessStartInfo finder = new(vswhere) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        foreach (string argument in new[] { "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath" })
            finder.ArgumentList.Add(argument);
        using Process? process = Process.Start(finder);
        if (process is null)
            return false;
        string installation = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        if (process.ExitCode != 0 || installation.Length == 0)
            return false;
        string tools = Path.Combine(installation, "VC", "Tools", "MSVC");
        string kits = Path.Combine(programs, "Windows Kits", "10");
        string? compiler = Versions(tools).FirstOrDefault(path => File.Exists(Path.Combine(path, "bin", "Hostx64", "x64", "link.exe")));
        string? sdk = Versions(Path.Combine(kits, "Lib")).FirstOrDefault(path =>
            File.Exists(Path.Combine(path, "um", "x64", "kernel32.lib")) && File.Exists(Path.Combine(path, "ucrt", "x64", "ucrt.lib")));
        if (compiler is null || sdk is null)
            return false;
        string bin = Path.Combine(compiler, "bin", "Hostx64", "x64");
        string sdkBin = Path.Combine(kits, "bin", Path.GetFileName(sdk), "x64");
        Prepend(startInfo, "PATH", bin, sdkBin);
        Prepend(startInfo, "LIB", Path.Combine(compiler, "lib", "x64"), Path.Combine(sdk, "um", "x64"), Path.Combine(sdk, "ucrt", "x64"));
        startInfo.ArgumentList.Add("-p:IlcUseEnvironmentalTools=true");
        return true;
    }

    private static IEnumerable<string> Versions(string path) => Directory.Exists(path)
        ? Directory.EnumerateDirectories(path).OrderByDescending(directory => Version.TryParse(Path.GetFileName(directory), out Version? version) ? version : new Version())
        : [];

    private static void Prepend(ProcessStartInfo startInfo, string key, params string[] paths)
    {
        startInfo.Environment.TryGetValue(key, out string? previous);
        startInfo.Environment[key] = string.Join(Path.PathSeparator, paths.Append(previous ?? string.Empty));
    }
}
