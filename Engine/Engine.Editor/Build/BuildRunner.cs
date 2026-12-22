using System.Diagnostics;
using System.Security.Cryptography;
using Engine.Core;
using Engine.RHI;
using Engine.Shaders;
using Engine.Scripting;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Engine.Editor.Build;

public sealed class BuildRunner
{
    internal const int ProgressStepCount = 7;

    private static readonly string PlayerCsprojRelative = Path.Combine("Player", "EnginePlayer", "EnginePlayer.csproj");
    private static readonly string ShaderSourceRelative = Path.Combine("Samples", "Editor", "Shaders");
    private static readonly string UiShaderSourceRelative = Path.Combine("Engine", "Engine.UI", "Shaders");

    private readonly BuildRequest _request;
    private readonly List<BuildStepReport> _steps = [];
    private readonly List<string> _warnings = [];
    private readonly List<string> _errors = [];

    public BuildRunner(BuildRequest request)
    {
        _request = request ?? throw new ArgumentNullException(nameof(request));
    }

    public BuildReport Run()
    {
        Stopwatch total = Stopwatch.StartNew();
        Log($"building '{_request.Profile.ProductName}' v{_request.Profile.Version} [{_request.Profile.Platform}/{_request.Profile.Mode}/{_request.Profile.Configuration}]");
        try
        {
            _request.Progress?.Invoke(0, "Validating");
            string enginePlayerCsproj = Validate();
            var plugins = ScriptLoadContext.ClassifyLibraries(Engine.Assets.DllPluginSettings.Find(_request.ProjectRoot,
                _request.Profile.Platform, _request.Profile.OutputDirectory));
            AotScriptAnalysis? scriptAnalysis = null;
            if (IsNativeAot)
            {
                scriptAnalysis = ScriptCompiler.AnalyzeAot(Path.GetFullPath(_request.ProjectRoot), plugins, SanitizeAssemblyName(_request.Profile.ProductName));
                foreach (string error in scriptAnalysis.Errors)
                    RecordError(error);
                if (_errors.Count > 0)
                    return Finish(total, OutputRoot(), string.Empty, success: false);
            }
            _request.Progress?.Invoke(1, "Preparing output");
            string outputRoot = PrepareOutput();
            string uiShaderDirectory = Path.Combine(Path.GetFullPath(_request.EngineRoot), UiShaderSourceRelative);
            _request.Progress?.Invoke(2, "Warming shaders");
            string shaderDirectory = WarmShaders(uiShaderDirectory);
            _request.Progress?.Invoke(3, "Bundling assets");
            Dictionary<string, byte[]> entries = BundleStep(shaderDirectory, uiShaderDirectory, plugins, scriptAnalysis);
            _request.Progress?.Invoke(4, "Packing assets");
            string keyHex = ResolvePackKey();
            byte[] packKey = PackCrypto.ParseKeyHex(keyHex);
            (int entryCount, int chunkCount, long packedBytes) = WritePacks(outputRoot, entries, packKey);
            _request.Progress?.Invoke(5, "Publishing runtime");
            string executable = PublishStep(enginePlayerCsproj, outputRoot, keyHex, entries, plugins, scriptAnalysis);
            if (_errors.Count > 0)
                return Finish(total, outputRoot, string.Empty, success: false);
            _request.Progress?.Invoke(6, "Finalizing build");
            CopyPlugins(outputRoot, plugins);
            FinalizeReport(outputRoot, executable, entryCount, chunkCount, packedBytes, entries);
            BuildReport report = Finish(total, outputRoot, executable, success: true);
            _request.Progress?.Invoke(ProgressStepCount, "Build complete");
            return report;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            RecordError(exception.Message);
            string outputRoot = OutputRoot();
            return Finish(total, outputRoot, string.Empty, success: false);
        }
    }

    private string ResolvePackKey()
    {
        string stored = _request.Profile.PackKey?.Trim() ?? string.Empty;
        if (stored.Length == PackCrypto.KeySizeBytes * 2)
        {
            try
            {
                PackCrypto.ParseKeyHex(stored);
                return stored;
            }
            catch (Exception exception) when (exception is InvalidDataException or FormatException or ArgumentException)
            {
                Log("pack: stored pack key is invalid, generating a new one");
            }
        }
        string generated = Convert.ToHexString(RandomNumberGenerator.GetBytes(PackCrypto.KeySizeBytes));
        _request.Profile.PackKey = generated;
        Log("pack: generated a new project pack key (persist it in project settings for launcher increments)");
        return generated;
    }

    private bool IsNativeAot => _request.Profile.Mode.Equals("Aot", StringComparison.OrdinalIgnoreCase);

    private void CopyPlugins(string outputRoot, IReadOnlyList<ScriptLibrary> plugins)
    {
        foreach (ScriptLibrary plugin in plugins)
        {
            bool native = plugin.AssemblyName is null;
            if (!native && IsNativeAot)
                continue;
            string directory = native ? outputRoot : Path.Combine(outputRoot, "Data", "Plugins");
            Directory.CreateDirectory(directory);
            File.Copy(plugin.Path, Path.Combine(directory, Path.GetFileName(plugin.Path)));
            Log($"plugin: {Path.GetFileName(plugin.Path)}");
        }
    }

    private BuildReport Finish(Stopwatch total, string outputRoot, string executable, bool success)
    {
        total.Stop();
        Log(success
            ? $"build succeeded in {total.Elapsed.TotalSeconds:F1}s → {outputRoot}"
            : "build failed");
        return new BuildReport
        {
            Success = success,
            Duration = total.Elapsed,
            OutputDirectory = outputRoot,
            ExecutablePath = executable,
            FileCount = success ? CountFiles(outputRoot) : 0,
            TotalBytes = success ? MeasureBytes(outputRoot) : 0,
            Warnings = _warnings,
            Errors = _errors,
            Steps = _steps,
        };
    }

    private string OutputRoot() => Path.Combine(
        Path.GetFullPath(_request.ProjectRoot),
        _request.Profile.OutputDirectory,
        $"{_request.Profile.Platform}-{_request.Profile.Mode.ToLowerInvariant()}-{_request.Profile.Configuration.ToLowerInvariant()}",
        SanitizeAssemblyName(_request.Profile.ProductName));

    private bool IsShippingBuild => _request.Profile.Configuration.Equals("Release", StringComparison.OrdinalIgnoreCase);

    private string ReportPath(string outputRoot) => IsShippingBuild
        ? Path.Combine(Path.GetDirectoryName(outputRoot.TrimEnd(Path.DirectorySeparatorChar))!, $"{SanitizeAssemblyName(_request.Profile.ProductName)}.build-report.json")
        : Path.Combine(outputRoot, "build-report.json");

    private string Validate()
    {
        Stopwatch step = Stopwatch.StartNew();
        string engineRoot = Path.GetFullPath(_request.EngineRoot);
        string playerCsproj = Path.Combine(engineRoot, PlayerCsprojRelative);
        if (!File.Exists(playerCsproj))
            throw new InvalidOperationException($"Player runtime project not found: {playerCsproj}");
        if (!Directory.Exists(_request.ProjectRoot))
            throw new InvalidOperationException($"Project root not found: {_request.ProjectRoot}");
        if (_request.Profile.Platform is not ("win-x64" or "linux-x64" or "osx-arm64"))
            throw new InvalidOperationException($"Unsupported platform '{_request.Profile.Platform}'.");
        if (!IsNativeAot && !_request.Profile.Mode.Equals("Managed", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unsupported build mode '{_request.Profile.Mode}'. Use 'Managed' or 'Aot'.");
        if (IsNativeAot && !NativeAotBuildTools.CanTarget(_request.Profile.Platform))
            throw new InvalidOperationException($"Native AOT cannot publish for '{_request.Profile.Platform}' on this host OS. Use a host running the target OS or select Managed mode.");
        if (_request.Profile.Configuration is not ("Debug" or "Release"))
            throw new InvalidOperationException($"Unsupported build configuration '{_request.Profile.Configuration}'. Use 'Debug' or 'Release'.");
        if (!Directory.Exists(Path.Combine(engineRoot, ShaderSourceRelative)))
            throw new InvalidOperationException($"Shader sources not found: {Path.Combine(engineRoot, ShaderSourceRelative)}");
        if (!string.IsNullOrWhiteSpace(_request.Profile.ApplicationIcon))
        {
            string icon = Path.GetFullPath(_request.Profile.ApplicationIcon, Path.GetFullPath(_request.ProjectRoot));
            if (!File.Exists(icon))
                throw new InvalidOperationException($"Application icon texture not found: {icon}");
            _ = LoadIconTexture(icon);
        }
        AddStep("Validate", step, $"engine={engineRoot}");
        return playerCsproj;
    }

    private string PrepareOutput()
    {
        Stopwatch step = Stopwatch.StartNew();
        string outputRoot = OutputRoot();
        string publishDirectory = Path.Combine(
            Path.GetFullPath(_request.ProjectRoot),
            _request.Profile.OutputDirectory,
            ".publish");
        DeleteDirectory(publishDirectory);
        try
        {
            DeleteDirectory(outputRoot);
            Directory.CreateDirectory(outputRoot);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string alternate = $"{outputRoot}-{DateTime.UtcNow:HHmmss}";
            _warnings.Add($"Output directory '{outputRoot}' is locked ({exception.Message}); building to '{alternate}'.");
            Log($"warning: output directory is locked, building to {alternate}");
            DeleteDirectory(alternate);
            Directory.CreateDirectory(alternate);
            outputRoot = alternate;
        }
        AddStep("Prepare output", step, outputRoot);
        return outputRoot;
    }

    private string WarmShaders(string uiShaderDirectory)
    {
        Stopwatch step = Stopwatch.StartNew();
        string shaderDirectory = Path.Combine(Path.GetFullPath(_request.EngineRoot), ShaderSourceRelative);
        string? pinnedCompiler = Path.Combine(Path.GetFullPath(_request.EngineRoot), "Tools", "Slang", OperatingSystem.IsWindows() ? "slangc.exe" : "slangc");
        string cacheDirectory = Path.Combine(Path.GetFullPath(_request.ProjectRoot), "Cache", "Shaders");
        if (!File.Exists(pinnedCompiler))
            _warnings.Add($"Repository slang compiler not found at '{pinnedCompiler}'; the shader cache may not match the player's compiler.");
        List<string> targets = ResolveShaderTargets();
        int compiled = 0;
        int failed = 0;
        List<string> failures = [];
        SlangShaderCompiler? identityCompiler = null;
        foreach (string target in targets)
        {
            ShaderTargetInfo? match = null;
            foreach (ShaderTargetInfo candidate in SlangShaderCompiler.SupportedTargets)
            {
                if (candidate.BytecodeKind.ToString().Equals(target, StringComparison.OrdinalIgnoreCase) ||
                    candidate.Target.Equals(target, StringComparison.OrdinalIgnoreCase))
                {
                    match = candidate;
                    break;
                }
            }
            if (match is not { } resolved)
            {
                _warnings.Add($"Unknown shader target '{target}'; skipping it.");
                continue;
            }
            SlangShaderCompiler compiler = File.Exists(pinnedCompiler)
                ? new SlangShaderCompiler(cacheDirectory: cacheDirectory, slangcPath: pinnedCompiler, target: resolved)
                : new SlangShaderCompiler(cacheDirectory: cacheDirectory, target: resolved);
            identityCompiler ??= compiler;
            Log($"shaders: warming '{resolved.Target}' ({resolved.Profile})");
            ShaderWarmup.WarmupResult result = ShaderWarmup.CompileAll(compiler, shaderDirectory, uiShaderDirectory, Log);
            if (result.Compiled == 0)
                throw new InvalidOperationException($"Shader warmup compiled no variants for '{resolved.Target}'; check slangc availability.");
            ShaderWarmup.WarmupResult projectShaders = ShaderWarmup.CompileProjectShaders(compiler, Path.GetFullPath(_request.ProjectRoot), shaderDirectory, Log);
            compiled += result.Compiled + projectShaders.Compiled;
            failed += result.Failed + projectShaders.Failed;
            failures.AddRange(result.Failures);
            failures.AddRange(projectShaders.Failures);
        }
        _request.Profile.ShaderTargets = targets;
        _request.Profile.TargetRhi = ResolveDefaultRhi();
        string? identity = identityCompiler?.TryGetCompilerIdentity();
        if (identity is not null)
            File.WriteAllText(Path.Combine(cacheDirectory, ".compiler-id"), identity);
        else
            _warnings.Add("Could not capture a compiler fingerprint; players without slangc will fail to match the shader cache.");
        AddStep("Warm shaders", step, $"{compiled} program variants compiled for {string.Join("+", targets)}, {failed} failed, default RHI '{DescribeDefaultRhi()}'");
        return shaderDirectory;
    }

    private List<string> ResolveShaderTargets()
    {
        List<string> targets = [];
        foreach (string target in _request.Profile.ShaderTargets)
        {
            if (string.IsNullOrWhiteSpace(target))
                continue;
            if (!targets.Contains(target, StringComparer.OrdinalIgnoreCase))
                targets.Add(target.ToLowerInvariant());
        }
        if (targets.Count == 0)
            targets.AddRange(SlangShaderCompiler.SupportedTargets
                .Where(target => target.BytecodeKind != ShaderBytecodeKind.Dxbc || OperatingSystem.IsWindows())
                .Select(target => target.BytecodeKind.ToString().ToLowerInvariant()));
        return targets;
    }

    private string ResolveDefaultRhi()
    {
        string requested = _request.Profile.TargetRhi.Trim();
        if (requested.Length > 0)
        {
            if (RhiBackendRegistry.TryParse(requested, out GraphicsBackend backend))
                return RhiBackendRegistry.NameOf(backend);
            _warnings.Add($"Unknown target RHI '{requested}'; the player will pick the backend automatically.");
            return string.Empty;
        }
        if (_request.EditorBackend is GraphicsBackend.Null)
            return string.Empty;
        return RhiBackendRegistry.NameOf(_request.EditorBackend);
    }

    private string DescribeDefaultRhi()
    {
        string resolved = ResolveDefaultRhi();
        return resolved.Length > 0 ? resolved : "auto";
    }

    private Dictionary<string, byte[]> BundleStep(string shaderDirectory, string uiShaderDirectory, IReadOnlyList<ScriptLibrary> plugins,
        AotScriptAnalysis? scriptAnalysis)
    {
        Stopwatch step = Stopwatch.StartNew();
        AssetBundler.BundleResult result = AssetBundler.Collect(_request, shaderDirectory, includeScriptAssembly: !IsNativeAot,
            Log, plugins.Select(plugin => plugin.Path).ToArray(), [uiShaderDirectory], RecordWarning, RecordError);
        if (result.Scenes.Count == 0)
            _warnings.Add("No scenes were bundled; the player will start with an empty scene.");
        AddStep("Bundle assets", step, $"{result.Entries.Count} files, {scriptAnalysis?.Scripts.Count ?? result.ScriptCount} script(s)");
        return result.Entries;
    }

    private (int EntryCount, int ChunkCount, long PackedBytes) WritePacks(string outputRoot, Dictionary<string, byte[]> entries, byte[] packKey)
    {
        Stopwatch step = Stopwatch.StartNew();
        AssetPackWriter.PackResult result = AssetPackWriter.Write(Path.Combine(outputRoot, "Data"), entries, packKey, Log);
        AddStep("Pack assets", step, $"{result.EntryCount} entries → {result.ChunkCount} chunks, {result.TotalBytes / (1024.0 * 1024.0):F1} MB, AES-256-GCM");
        return (result.EntryCount, result.ChunkCount, result.TotalBytes);
    }

    private string PublishStep(string enginePlayerCsproj, string outputRoot, string keyHex, IReadOnlyDictionary<string, byte[]> entries,
        IReadOnlyList<ScriptLibrary> plugins, AotScriptAnalysis? scriptAnalysis)
    {
        Stopwatch step = Stopwatch.StartNew();
        string publishDirectory = Path.Combine(
            Path.GetFullPath(_request.ProjectRoot),
            _request.Profile.OutputDirectory,
            ".publish");
        Directory.CreateDirectory(publishDirectory);
        string assemblyName = SanitizeAssemblyName(_request.Profile.ProductName);
        List<string> arguments =
        [
            "publish", enginePlayerCsproj,
            "-c", "Release",
            "-r", _request.Profile.Platform,
            "--nologo",
            "-v", "q",
            $"-p:GameAssemblyName={assemblyName}",
            $"-p:GamePackKey={keyHex}",
            "-p:EnginePlayerPublish=true",
            "-o", publishDirectory,
        ];
        string? iconFile = null;
        if (!string.IsNullOrWhiteSpace(_request.Profile.ApplicationIcon) && _request.Profile.Platform.StartsWith("win-", StringComparison.OrdinalIgnoreCase))
        {
            string texturePath = Path.GetFullPath(_request.Profile.ApplicationIcon, Path.GetFullPath(_request.ProjectRoot));
            iconFile = Path.Combine(publishDirectory, "application-icon.ico");
            WriteApplicationIcon(LoadIconTexture(texturePath), iconFile);
            arguments.Add($"-p:ApplicationIcon={iconFile}");
        }
        try
        {
            if (scriptAnalysis is { } aot)
            {
                arguments.Add("-p:PublishAot=true");
                arguments.Add("-p:InvariantGlobalization=true");
                string generatedRoot = Path.Combine(Path.GetTempPath(), $"engine-build-{Guid.NewGuid():N}");
                Directory.CreateDirectory(generatedRoot);
                try
                {
                    if (aot.SourceFiles.Count > 0)
                    {
                        File.WriteAllText(Path.Combine(generatedRoot, "GameUsings.g.cs"), ScriptCompiler.GenerateGlobalUsings());
                        File.WriteAllText(Path.Combine(generatedRoot, "GameScripts.g.cs"), AssetBundler.GenerateScriptComponents(aot.Scripts));
                        Log($"aot: {aot.Scripts.Count} script class(es) selected for the native executable");
                    }
                    if (aot.NetworkTypes.Count > 0)
                    {
                        File.WriteAllText(Path.Combine(generatedRoot, "GameNetworkJsonContext.g.cs"), AssetBundler.GenerateNetworkJsonContext(aot.NetworkTypes));
                        Log($"aot: {aot.NetworkTypes.Count} network type(s) registered for JSON");
                    }
                    if (aot.SceneTypes.Count > 0)
                    {
                        File.WriteAllText(Path.Combine(generatedRoot, "GameSceneJsonContext.g.cs"), AssetBundler.GenerateGameJsonContext(aot.SceneTypes, network: false));
                        Log($"aot: {aot.SceneTypes.Count} script scene type(s) registered for JSON");
                    }
                    if (aot.ConfigurationTypes.Count > 0)
                    {
                        File.WriteAllText(Path.Combine(generatedRoot, "GameConfigurationJsonContext.g.cs"), AssetBundler.GenerateConfigurationJsonContext(aot.ConfigurationTypes));
                        Log($"aot: {aot.ConfigurationTypes.Count} configuration section type(s) registered for JSON");
                    }
                    int uiCount = NativeAotUiDocuments.Generate(entries, generatedRoot);
                    if (uiCount > 0)
                        Log($"aot: {uiCount} UI document(s) compiled into the native executable");
                    string inputs = Path.Combine(generatedRoot, "GameInputs.props");
                    CreateAotInputs(aot.SourceFiles, plugins).Save(inputs);
                    arguments.Add($"-p:GameBuildInputs={inputs}");
                    arguments.Add($"-p:GameGeneratedRoot={generatedRoot}{Path.DirectorySeparatorChar}");
                    RunDotNet(arguments, "publish (Native AOT)", nativeAot: true);
                }
                finally
                {
                    DeleteDirectory(generatedRoot);
                }
            }
            else
            {
                arguments.Add("--self-contained");
                arguments.Add("true");
                arguments.Add("-p:PublishSingleFile=true");
                arguments.Add("-p:IncludeNativeLibrariesForSelfExtract=false");
                arguments.Add("-p:EnableCompressionInSingleFile=true");
                RunDotNet(arguments, "publish (managed single-file)");
            }
        }
        finally
        {
            if (iconFile is not null && File.Exists(iconFile))
                File.Delete(iconFile);
        }
        string executable = Organize(publishDirectory, outputRoot, assemblyName);
        AddStep("Publish runtime", step, $"{_request.Profile.Mode} → {Path.GetFileName(executable)}");
        return executable;
    }

    private static Engine.Assets.ImageData LoadIconTexture(string path)
    {
        try
        {
            return Engine.Assets.ImageLoader.Load(File.ReadAllBytes(path));
        }
        catch (Exception exception) when (exception is not IOException and not UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Could not decode application icon texture '{path}': {exception.Message}", exception);
        }
    }

    internal static void WriteApplicationIcon(Engine.Assets.ImageData image, string path)
    {
        int[] sizes = [256, 48, 32, 16];
        using FileStream stream = File.Create(path);
        using BinaryWriter writer = new(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        int offset = 6 + sizes.Length * 16;
        foreach (int size in sizes)
        {
            int maskStride = ((size + 31) / 32) * 4;
            int bytes = 40 + size * size * 4 + maskStride * size;
            writer.Write((byte)(size == 256 ? 0 : size));
            writer.Write((byte)(size == 256 ? 0 : size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(bytes);
            writer.Write(offset);
            offset += bytes;
        }
        foreach (int size in sizes)
        {
            int maskStride = ((size + 31) / 32) * 4;
            writer.Write(40);
            writer.Write(size);
            writer.Write(size * 2);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(size * size * 4 + maskStride * size);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            for (int y = size - 1; y >= 0; y--)
            {
                int sourceY = (int)((long)y * image.Height / size);
                for (int x = 0; x < size; x++)
                {
                    int sourceX = (int)((long)x * image.Width / size);
                    int source = (sourceY * image.Width + sourceX) * 4;
                    writer.Write(image.Pixels[source + 2]);
                    writer.Write(image.Pixels[source + 1]);
                    writer.Write(image.Pixels[source]);
                    writer.Write(image.Pixels[source + 3]);
                }
            }
            writer.Write(new byte[maskStride * size]);
        }
    }

    internal static string Organize(string publishDirectory, string outputRoot, string assemblyName)
    {
        string? executable = null;
        string temporalPrefix = "Data" + Path.DirectorySeparatorChar + "ThirdParty" + Path.DirectorySeparatorChar;
        foreach (string file in Directory.GetFiles(publishDirectory, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(publishDirectory, file);
            string name = Path.GetFileName(relative);
            string extension = Path.GetExtension(name).ToLowerInvariant();
            int versionStart = name.LastIndexOf(".so.", StringComparison.OrdinalIgnoreCase);
            bool isLibrary = extension is ".dll" or ".so" or ".dylib"
                || (versionStart >= 0 && name[(versionStart + 4)..].Split('.').All(part => part.Length > 0 && part.All(char.IsAsciiDigit)));
            bool isExecutable = relative.Equals($"{assemblyName}.exe", StringComparison.OrdinalIgnoreCase)
                || relative.Equals(assemblyName, StringComparison.OrdinalIgnoreCase);
            if (!isLibrary && !isExecutable && !relative.StartsWith(temporalPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            string destination = Path.Combine(outputRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Move(file, destination, overwrite: true);
            if (isExecutable)
                executable = destination;
        }
        DeleteDirectory(publishDirectory);
        if (executable is null)
            throw new InvalidOperationException($"Published output did not contain an executable named '{assemblyName}'.");
        return executable;
    }

    private void RunDotNet(List<string> arguments, string stepName, bool nativeAot = false)
    {
        Log($"dotnet {stepName}…");
        ProcessStartInfo startInfo = new()
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetFullPath(_request.EngineRoot),
        };
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        if (nativeAot)
            NativeAotBuildTools.TryConfigure(startInfo, _request.Profile.Platform);
        using Process process = StartDotNet(startInfo);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(1_800_000))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"{stepName} timed out after 30 minutes.");
        }
        string output = stdout.GetAwaiter().GetResult();
        string error = stderr.GetAwaiter().GetResult();
        foreach (var (severity, line) in ReadProcessDiagnostics(output, error))
        {
            if (severity == "warning")
                RecordWarning(line);
            else if (process.ExitCode != 0)
                RecordError(line);
            else
                Log(line);
        }
        if (process.ExitCode != 0)
        {
            string combined = error + "\n" + output;
            string tail = string.Join(Environment.NewLine, combined
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .TakeLast(30));
            Log(tail);
            if (nativeAot && OperatingSystem.IsWindows() && (combined.Contains("Platform linker not found", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("LNK1104", StringComparison.OrdinalIgnoreCase) && combined.Contains("kernel32.lib", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Native AOT requires an x64 MSVC linker and Windows SDK. Install Visual Studio Build Tools with the Desktop development with C++ workload and Windows SDK.");
            if (combined.Contains("compatible .NET SDK", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("NETSDK1045", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A compatible .NET SDK is required. Install the SDK version specified by the engine's global.json.");
            throw new InvalidOperationException($"{stepName} failed with exit code {process.ExitCode}.");
        }
    }

    private static Process StartDotNet(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start the dotnet CLI. Is the .NET SDK installed?");
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException($"Failed to start the dotnet CLI. Check the installed SDK and PATH: {exception.Message}", exception);
        }
    }

    private static readonly Regex ProcessDiagnostic = new(@"(?:^|:\s+|\s+)\b(?<severity>warning|error)(?:\s+[A-Z][A-Z0-9]*\d+)?:",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static IEnumerable<(string Severity, string Line)> ReadProcessDiagnostics(params string[] streams)
    {
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string stream in streams)
        foreach (string line in stream.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = ProcessDiagnostic.Match(line);
            if (match.Success && seen.Add(line))
                yield return (match.Groups["severity"].Value.ToLowerInvariant(), line);
        }
    }

    private void FinalizeReport(string outputRoot, string executable, int entryCount, int chunkCount, long packedBytes, Dictionary<string, byte[]> entries)
    {
        Stopwatch step = Stopwatch.StartNew();
        string reportPath = ReportPath(outputRoot);
        bool aot = IsNativeAot;
        BuildReport report = new()
        {
            Success = true,
            Duration = TimeSpan.Zero,
            OutputDirectory = outputRoot,
            ExecutablePath = executable,
            FileCount = CountFiles(outputRoot),
            TotalBytes = MeasureBytes(outputRoot),
            Warnings = _warnings,
            Errors = _errors,
            Steps = _steps,
        };
        File.WriteAllText(reportPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            report.Success,
            report.Duration,
            report.OutputDirectory,
            report.ExecutablePath,
            report.FileCount,
            report.TotalBytes,
            report.Warnings,
            report.Errors,
            report.Steps,
            packaging = new
            {
                entryCount,
                chunkCount,
                packedBytes,
                encrypted = true,
                encryption = "AES-256-GCM, key embedded in the executable",
                protection = aot
                    ? "NativeAOT (no managed IL) + encrypted asset packs"
                    : "managed single-file IL + encrypted asset packs; use Native AOT mode for decompilation resistance",
            },
            chunks = System.IO.Directory.GetFiles(Path.Combine(outputRoot, "Data"), "*.pack", SearchOption.TopDirectoryOnly)
                .Select(path => new
                {
                    name = Path.GetRelativePath(outputRoot, path).Replace('\\', '/'),
                    bytes = new FileInfo(path).Length,
                    sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(),
                })
                .OrderBy(chunk => chunk.name)
                .ToList(),
        }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Log($"report: {reportPath}");
        AddStep("Write report", step, Path.GetFileName(reportPath));
    }

    private static int CountFiles(string directory)
    {
        int count = 0;
        try
        {
            foreach (string _ in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                count++;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return count;
    }

    private static long MeasureBytes(string directory)
    {
        long bytes = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                bytes += new FileInfo(file).Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        return bytes;
    }

    private void AddStep(string name, Stopwatch stopwatch, string details)
    {
        stopwatch.Stop();
        _steps.Add(new BuildStepReport { Name = name, Duration = stopwatch.Elapsed, Details = details });
        Log($"{name}: {stopwatch.Elapsed.TotalSeconds:F1}s {details}");
    }

    private void RecordWarning(string message)
    {
        _warnings.Add(message);
        Log($"warning: {message}");
    }

    private void RecordError(string message)
    {
        _errors.Add(message);
        Log($"error: {message}");
    }

    private static XElement CreateAotInputs(IReadOnlyList<string> sourceFiles, IReadOnlyList<ScriptLibrary> plugins)
    {
        XElement project = new("Project");
        XElement items = new("ItemGroup");
        foreach (string source in sourceFiles)
            items.Add(new XElement("Compile", new XAttribute("Include", EscapeMsBuild(source))));
        foreach (ScriptLibrary plugin in plugins.Where(plugin => plugin.AssemblyName is not null))
        {
            string name = EscapeMsBuild(plugin.AssemblyName!);
            items.Add(new XElement("Reference", new XAttribute("Include", name), new XElement("HintPath", EscapeMsBuild(plugin.Path))));
            items.Add(new XElement("TrimmerRootAssembly", new XAttribute("Include", name)));
        }
        project.Add(items);
        return project;
    }

    private static string EscapeMsBuild(string value) => string.Concat(value.Select(character =>
        "%$@();'?*".Contains(character) ? $"%{(int)character:X2}" : character.ToString()));

    private void Log(string message) => _request.Log?.Invoke(message);

    private static void DeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
            return;
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                TryDelete(file);
            foreach (string subDirectory in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories).OrderByDescending(value => value.Length))
                TryDelete(subDirectory);
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception retryException) when (retryException is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not clear build directory '{directory}': {retryException.Message}", retryException);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            else if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static string SanitizeAssemblyName(string name)
    {
        string sanitized = new(name.Trim().Select(character =>
            char.IsLetterOrDigit(character) || character is '.' or '_' ? character : '_').ToArray());
        sanitized = sanitized.TrimEnd('.', '_');
        if (sanitized.Length == 0)
            sanitized = "Game";
        if (char.IsDigit(sanitized[0]))
            sanitized = "Game" + sanitized;
        return sanitized;
    }
}
