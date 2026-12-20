using System.Diagnostics;

namespace Launcher.Services;

public sealed class EngineService
{
    public async Task CloneAsync(string repositoryUrl, string destination, string branch = "main", Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            throw new InvalidOperationException($"Destination is not empty: {destination}");
        await RunAsync("git", ["clone", "--progress", "--branch", branch, repositoryUrl, Path.GetFullPath(destination)], null, onOutput, cancellationToken);
        ValidateRepository(destination);
    }

    public async Task UpdateAsync(string repositoryPath, Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        ValidateRepository(repositoryPath);
        var root = Path.GetFullPath(repositoryPath);
        var status = await RunCaptureAsync("git", ["status", "--porcelain"], root, cancellationToken);
        if (!string.IsNullOrWhiteSpace(status))
            throw new InvalidOperationException("Engine update was stopped because the repository has local changes.");
        await RunAsync("git", ["pull", "--ff-only"], root, onOutput, cancellationToken);
    }

    public async Task BuildAsync(string repositoryPath, Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var project = Path.Combine(Path.GetFullPath(repositoryPath), "Samples", "Editor", "Editor.csproj");
        if (!File.Exists(project))
            throw new FileNotFoundException("Editor project was not found.", project);
        await RunAsync("dotnet", ["build", project, "-c", "Release"], Path.GetDirectoryName(project), onOutput, cancellationToken);
    }

    public void LaunchEditor(string repositoryPath, string projectPath, string backend = "dx12", Action<string>? onOutput = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        if (backend is not ("dx12" or "vulkan" or "dx11"))
            throw new ArgumentOutOfRangeException(nameof(backend), backend, "Backend must be dx12, vulkan, or dx11.");
        cancellationToken.ThrowIfCancellationRequested();
        var root = Path.GetFullPath(repositoryPath);
        var editorProject = Path.Combine(root, "Samples", "Editor", "Editor.csproj");
        if (!File.Exists(editorProject))
            throw new FileNotFoundException("Editor project was not found.", editorProject);
        var outputDirectory = Path.Combine(root, "Samples", "Editor", "bin", "Release", "net10.0");
        var executable = Path.Combine(outputDirectory, OperatingSystem.IsWindows() ? "Editor.exe" : "Editor");
        var assembly = Path.Combine(outputDirectory, "Editor.dll");
        if (!File.Exists(executable) && !File.Exists(assembly))
            throw new InvalidOperationException("Editor Release build was not found. Build the editor before launching it.");
        var startInfo = new ProcessStartInfo(File.Exists(executable) ? executable : "dotnet")
        {
            UseShellExecute = false,
            WorkingDirectory = root,
            CreateNoWindow = OperatingSystem.IsWindows()
        };
        if (!File.Exists(executable))
            startInfo.ArgumentList.Add(assembly);
        foreach (var argument in new[] { "--editor", "--no-console", "--project", Path.GetFullPath(projectPath), "--backend", backend })
            startInfo.ArgumentList.Add(argument);
        if (Process.Start(startInfo) is null)
            throw new InvalidOperationException("Could not start the editor process.");
    }

    public void ValidateRepository(string repositoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var root = Path.GetFullPath(repositoryPath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Engine directory was not found: {root}");
        var marker = Path.Combine(root, ".git");
        if (!Directory.Exists(marker) && !File.Exists(marker))
            throw new InvalidOperationException($"Directory is not a git repository: {root}");
        if (!File.Exists(Path.Combine(root, "Engine.sln")))
            throw new InvalidOperationException($"Engine solution was not found: {root}");
    }

    private static async Task RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, Action<string>? onOutput, CancellationToken cancellationToken)
    {
        using var process = CreateProcess(executable, arguments, workingDirectory);
        process.Start();
        var stdoutTask = PumpAsync(process.StandardOutput, onOutput, cancellationToken);
        var stderrTask = PumpAsync(process.StandardError, onOutput, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        await Task.WhenAll(stdoutTask, stderrTask);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{executable} exited with code {process.ExitCode}.");
    }

    private static async Task<string> RunCaptureAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        using var process = CreateProcess(executable, arguments, workingDirectory);
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{executable} exited with code {process.ExitCode}: {stderr}");
        return stdout;
    }

    private static Process CreateProcess(string executable, IReadOnlyList<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (!string.IsNullOrWhiteSpace(workingDirectory))
            startInfo.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return new Process { StartInfo = startInfo };
    }

    private static async Task PumpAsync(StreamReader reader, Action<string>? onOutput, CancellationToken cancellationToken)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
                return;
            onOutput?.Invoke(line);
        }
    }
}


