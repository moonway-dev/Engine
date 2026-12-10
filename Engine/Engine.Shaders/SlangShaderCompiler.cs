using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.RHI;

namespace Engine.Shaders;

using Engine.Core;

public sealed record ShaderCompilationOptions
{
    public string Target { get; init; } = "spirv";
    public string Profile { get; init; } = "spirv_1_4";
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<string> IncludeDirectories { get; init; } = [];
    public bool PreserveEntryPointName { get; init; }
    public bool RowMajorMatrices { get; init; } = true;
    public int OptimizationLevel { get; init; } = 1;
}

public sealed record ShaderCompilationRequest
{
    public required string SourcePath { get; init; }
    public required string EntryPoint { get; init; }
    public required ShaderStage Stage { get; init; }
    public IReadOnlyDictionary<string, string?> Defines { get; init; } = new Dictionary<string, string?>();
    public ShaderCompilationOptions Options { get; init; } = new();
}

public sealed record ShaderCompilationResult
{
    public required ShaderStageCode StageCode { get; init; }
    public required PipelineReflection Reflection { get; init; }
    public required bool FromCache { get; init; }
}

public sealed class ShaderCompilationException : Exception
{
    public string CompilerOutput { get; }

    public ShaderCompilationException(string message, string compilerOutput)
        : base($"{message}{Environment.NewLine}{compilerOutput}")
    {
        CompilerOutput = compilerOutput;
    }
}

public sealed class SlangShaderCompiler
{
    public static readonly string DefaultCacheDirectory = Path.Combine("Cache", "Shaders");

    private readonly ILogger? _log;
    private readonly string _cacheDirectory;
    private readonly string? _slangcPathOverride;
    private string? _resolvedSlangcPath;
    private readonly object _identityLock = new();
    private string? _compilerFileState;
    private string? _compilerIdentity;
    private readonly ShaderTargetInfo _target;

    public ShaderTargetInfo Target => _target;

    public static IReadOnlyList<ShaderTargetInfo> SupportedTargets => [ShaderTargetInfo.SpirV, ShaderTargetInfo.Dxil, ShaderTargetInfo.Dxbc];

    public SlangShaderCompiler(ILogger? log = null, string? cacheDirectory = null, string? slangcPath = null, ShaderTargetInfo? target = null)
    {
        _log = log;
        _cacheDirectory = Path.GetFullPath(cacheDirectory ?? DefaultCacheDirectory);
        _slangcPathOverride = slangcPath;
        _target = target ?? ShaderTargetInfo.SpirV;
    }

    private string? ResolveSlangcPath()
    {
        if (_slangcPathOverride is not null)
            return _slangcPathOverride;
        if (_resolvedSlangcPath is not null)
            return _resolvedSlangcPath;
        try
        {
            _resolvedSlangcPath = Path.GetFullPath(LocateSlangCompiler());
        }
        catch (FileNotFoundException)
        {
            _resolvedSlangcPath = null;
        }
        return _resolvedSlangcPath;
    }

    public static string LocateSlangCompiler()
    {
        string? environmentPath = Environment.GetEnvironmentVariable("ENGINE_SLANGC");
        if (!string.IsNullOrEmpty(environmentPath) && File.Exists(environmentPath))
            return Path.GetFullPath(environmentPath);

        string executableName = OperatingSystem.IsWindows() ? "slangc.exe" : "slangc";
        // Prefer the engine's pinned tool over a potentially incompatible SDK installation.
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? directory = new(start);
            for (int i = 0; i < 10 && directory is not null; i++, directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "Tools", "Slang", executableName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        string? sdkRoot = Environment.GetEnvironmentVariable("VULKAN_SDK");
        if (!string.IsNullOrEmpty(sdkRoot))
        {
            string candidate = Path.Combine(sdkRoot, "Bin", executableName);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        if (OperatingSystem.IsWindows() && Directory.Exists("C:\\VulkanSDK"))
        {
            foreach (string version in Directory.GetDirectories("C:\\VulkanSDK").OrderByDescending(static v => v, StringComparer.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(version, "Bin", executableName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            string candidate = Path.Combine(directory.Trim().Trim('"'), executableName);
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        throw new FileNotFoundException(
            "slangc not found. Set ENGINE_SLANGC, place the compiler under Tools/Slang/, or add it to PATH.");
    }

    public ShaderCompilationResult Compile(ShaderCompilationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ShaderCompilationOptions defaults = new();
        ShaderCompilationOptions options = request.Options;
        bool defaultProfile = options.Profile == defaults.Profile;
        string profile = defaultProfile ? _target.Profile : options.Profile;
        if (defaultProfile && _target.BytecodeKind == ShaderBytecodeKind.Dxil && IsRayTracing(request.Stage))
            profile = _target.RayTracingProfile;
        return CompileCore(request with
        {
            Options = options with
            {
                Target = options.Target == defaults.Target ? _target.Target : options.Target,
                Profile = profile,
            },
        });
    }

    private ShaderCompilationResult CompileCore(ShaderCompilationRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.EntryPoint);
        string sourceFullPath = Path.GetFullPath(request.SourcePath);
        if (!VirtualFileSystem.Exists(sourceFullPath))
            throw new FileNotFoundException($"Shader source '{request.SourcePath}' not found.", sourceFullPath);
        ValidateOptions(request);

        ShaderBytecodeKind kind = KindForTarget(request.Options.Target);
        string cachePath = Path.Combine(_cacheDirectory, ComputeCacheKey(request, sourceFullPath) + ExtensionFor(kind));
        string sidecarPath = Path.ChangeExtension(cachePath, ".reflect.json");
        string? invalidCacheReason = null;
        using (Stream? cachedStream = VirtualFileSystem.TryOpenRead(cachePath))
        {
            if (cachedStream is not null)
            {
                try
                {
                    using MemoryStream contents = new();
                    cachedStream.CopyTo(contents);
                    SlangReflectionData? sidecar = null;
                    if (kind is ShaderBytecodeKind.Dxil or ShaderBytecodeKind.Dxbc)
                    {
                        string? json = VirtualFileSystem.TryReadAllText(sidecarPath);
                        if (json is null)
                            throw new ArgumentException("Missing Direct3D reflection sidecar.");
                        sidecar = SlangReflectionData.Deserialize(json);
                    }
                    return CreateResult(contents.ToArray(), request, fromCache: true, sidecar, null);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
                {
                    invalidCacheReason = exception.Message;
                    _log?.Debug($"Discarding invalid shader cache: {cachePath} ({invalidCacheReason})");
                }
            }
        }

        if (VirtualFileSystem.IsMounted)
        {
            string defines = string.Join(", ", request.Defines.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value is null ? pair.Key : $"{pair.Key}={pair.Value}"));
            string details = invalidCacheReason is null ? string.Empty : $" Cache error: {invalidCacheReason}";
            throw new ShaderCompilationException(
                $"Packaged shader cache is missing or invalid for '{Path.GetFileName(sourceFullPath)}' [{request.Stage} {request.EntryPoint}{(defines.Length > 0 ? $"; {defines}" : string.Empty)}]. Rebuild the player to regenerate the shader pack.{details}", string.Empty);
        }

        (byte[] bytecode, string reflectionJson) = InvokeSlangc(request, sourceFullPath);
        SlangReflectionData? data = kind is ShaderBytecodeKind.Dxil or ShaderBytecodeKind.Dxbc
            ? SlangReflectionData.Parse(reflectionJson, request.Stage) : null;
        // Validate and reflect before publishing. A failed compilation cannot poison the cache.
        ShaderCompilationResult result = CreateResult(bytecode, request, fromCache: false, data, reflectionJson);
        Directory.CreateDirectory(_cacheDirectory);
        string temporaryCache = Path.Combine(_cacheDirectory, $".{Path.GetFileName(cachePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryCache, bytecode);
            PublishCache(temporaryCache, cachePath);
        }
        finally
        {
            if (File.Exists(temporaryCache))
                File.Delete(temporaryCache);
        }
        if (data is not null)
            File.WriteAllText(sidecarPath, data.Serialize());
        return result;
    }

    private static void PublishCache(string temporaryPath, string cachePath)
    {
        // Windows can briefly deny replacing a destination that another publisher just renamed.
        // Every attempt is an atomic rename, never an in-place overwrite of readers' bytes.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporaryPath, cachePath, overwrite: true);
                return;
            }
            catch (Exception exception) when (attempt < 8 && exception is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(10 * (attempt + 1));
            }
        }
    }

    private ShaderCompilationResult CreateResult(byte[] bytecode, ShaderCompilationRequest request, bool fromCache, SlangReflectionData? data, string? reflectionJson)
    {
        ShaderBytecodeKind kind = KindForTarget(request.Options.Target);
        if (kind == ShaderBytecodeKind.SpirV && IsRayTracing(request.Stage) && BitConverter.ToUInt32(bytecode, 4) < 0x00010400)
            throw new ArgumentException("Ray tracing requires emitted SPIR-V 1.4 or newer; select profile spirv_1_4 or higher.");
        PipelineReflection reflection;
        string emittedEntryPoint;
        if (kind == ShaderBytecodeKind.SpirV)
        {
            emittedEntryPoint = SpirVReflectionParser.GetEntryPoint(bytecode, request.Stage, request.EntryPoint);
            reflection = SpirVReflectionParser.Parse(bytecode, request.Stage, emittedEntryPoint);
        }
        else
        {
            emittedEntryPoint = request.EntryPoint;
            SlangReflectionData resolved = data ?? SlangReflectionData.Parse(reflectionJson!, request.Stage);
            reflection = resolved.Merge(ReflectWithSpirV(request));
        }
        return new ShaderCompilationResult
        {
            StageCode = new ShaderStageCode
            {
                Stage = request.Stage,
                Bytecode = bytecode,
                EntryPoint = emittedEntryPoint,
                Kind = kind,
            },
            Reflection = reflection,
            FromCache = fromCache,
        };
    }

    private PipelineReflection ReflectWithSpirV(ShaderCompilationRequest request)
    {
        ShaderCompilationRequest reflectionRequest = request with
        {
            Options = request.Options with
            {
                Target = ShaderTargetInfo.SpirV.Target,
                Profile = ShaderTargetInfo.SpirV.Profile,
            },
        };
        return CompileCore(reflectionRequest).Reflection;
    }

    private static ShaderBytecodeKind KindForTarget(string target) => target.ToLowerInvariant() switch
    {
        "spirv" => ShaderBytecodeKind.SpirV,
        "dxil" => ShaderBytecodeKind.Dxil,
        "hlsl" => ShaderBytecodeKind.Dxbc,
        _ => throw new NotSupportedException($"Unsupported shader target '{target}'; use spirv, dxil or hlsl."),
    };

    private static string ExtensionFor(ShaderBytecodeKind kind) => kind switch
    {
        ShaderBytecodeKind.Dxil => ".dxil",
        ShaderBytecodeKind.Dxbc => ".dxbc",
        _ => ".spv",
    };

    public ShaderProgramDescription CompileProgram(
        string sourcePath,
        IEnumerable<(ShaderStage Stage, string EntryPoint)> entries,
        IReadOnlyDictionary<string, string?>? defines = null,
        string? programName = null,
        ShaderCompilationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        List<ShaderStageCode> stages = [];
        List<PipelineReflection> reflections = [];
        // Do not key this collection by stage: multiple misses/hit shaders have distinct SBT indices.
        foreach ((ShaderStage stage, string entryPoint) in entries)
        {
            ShaderCompilationResult result = Compile(new ShaderCompilationRequest
            {
                SourcePath = sourcePath,
                EntryPoint = entryPoint,
                Stage = stage,
                Defines = defines ?? new Dictionary<string, string?>(),
                Options = options ?? new(),
            });
            stages.Add(result.StageCode);
            reflections.Add(result.Reflection);
        }
        PipelineReflection merged = MergeReflections(reflections);
        return new ShaderProgramDescription
        {
            Name = programName ?? Path.GetFileNameWithoutExtension(sourcePath),
            Stages = stages,
            Reflection = merged,
        };
    }

    public static PipelineReflection MergeReflections(IReadOnlyList<PipelineReflection> reflections)
    {
        Dictionary<uint, Dictionary<uint, DescriptorBinding>> sets = [];
        List<PushConstantRange> pushRanges = [];
        HashSet<uint> vertexInputs = [];
        Dictionary<uint, ShaderVertexInput> inputs = [];
        foreach (PipelineReflection reflection in reflections)
        {
            vertexInputs.UnionWith(reflection.VertexInputs);
            foreach (ShaderVertexInput input in reflection.Inputs)
                inputs.TryAdd(input.Location, input);
            foreach (DescriptorSetLayout set in reflection.DescriptorSets)
            {
                if (!sets.TryGetValue(set.SetIndex, out Dictionary<uint, DescriptorBinding>? bindings))
                    sets[set.SetIndex] = bindings = [];
                foreach (DescriptorBinding binding in set.Bindings)
                {
                    if (binding.ArrayCount == 0)
                        throw new InvalidOperationException($"Descriptor set {set.SetIndex}, binding {binding.Binding} has unsupported runtime/zero array count.");
                    if (bindings.TryGetValue(binding.Binding, out DescriptorBinding? existing))
                    {
                        if (existing.Type != binding.Type || existing.ArrayCount != binding.ArrayCount)
                            throw new InvalidOperationException(
                                $"Incompatible descriptor set {set.SetIndex}, binding {binding.Binding}: " +
                                $"{existing.Type}[{existing.ArrayCount}] versus {binding.Type}[{binding.ArrayCount}].");
                        bindings[binding.Binding] = existing with { Stages = existing.Stages | binding.Stages };
                    }
                    else
                        bindings[binding.Binding] = binding;
                }
            }
            foreach (PushConstantRange range in reflection.PushConstants)
            {
                int index = pushRanges.FindIndex(r => r.Offset == range.Offset);
                if (index >= 0)
                {
                    PushConstantRange existing = pushRanges[index];
                    pushRanges[index] = existing with { Stages = existing.Stages | range.Stages, Size = Math.Max(existing.Size, range.Size) };
                }
                else
                    pushRanges.Add(range);
            }
        }
        return new PipelineReflection
        {
            PushConstants = pushRanges.OrderBy(r => r.Offset).ToList(),
            DescriptorSets = sets.OrderBy(kvp => kvp.Key).Select(kvp => new DescriptorSetLayout
            {
                SetIndex = kvp.Key,
                Bindings = kvp.Value.OrderBy(b => b.Key).Select(b => b.Value).ToList(),
            }).ToList(),
            VertexInputs = vertexInputs.Order().ToList(),
            Inputs = inputs.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList(),
        };
    }

    private (byte[] Bytecode, string ReflectionJson) InvokeSlangc(ShaderCompilationRequest request, string sourceFullPath)
    {
        string slangcPath = ResolveSlangcPath()
            ?? throw new ShaderCompilationException(
                "slangc not found and no cached shader bytecode matched. Set ENGINE_SLANGC or place the compiler under Tools/Slang/.", string.Empty);
        ShaderBytecodeKind kind = KindForTarget(request.Options.Target);
        string extension = ExtensionFor(kind);
        string temporaryOutput = Path.Combine(Path.GetTempPath(), $"engine-shader-{Guid.NewGuid():N}{extension}");
        string temporaryReflection = Path.ChangeExtension(temporaryOutput, ".reflect.json");
        try
        {
            ProcessStartInfo startInfo = new()
            {
                FileName = slangcPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string argument in BuildArguments(request, sourceFullPath))
                startInfo.ArgumentList.Add(argument);
            startInfo.ArgumentList.Add("-reflection-json");
            startInfo.ArgumentList.Add(temporaryReflection);
            startInfo.ArgumentList.Add("-o");
            startInfo.ArgumentList.Add(temporaryOutput);
            using Process process = Process.Start(startInfo) ?? throw new ShaderCompilationException("Failed to start slangc.", string.Empty);
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorsTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                throw new ShaderCompilationException("Shader compilation timed out after 60 seconds.",
                    outputTask.GetAwaiter().GetResult() + errorsTask.GetAwaiter().GetResult());
            }
            string output = outputTask.GetAwaiter().GetResult();
            string errors = errorsTask.GetAwaiter().GetResult();
            string diagnostics = output + errors;
            if (process.ExitCode != 0)
                throw new ShaderCompilationException(
                    $"Shader compilation failed: '{Path.GetFileName(sourceFullPath)}' [{request.Stage} {request.EntryPoint}]", diagnostics);
            if (!File.Exists(temporaryOutput))
                throw new ShaderCompilationException(
                    $"Shader compiler produced no output: '{Path.GetFileName(sourceFullPath)}' [{request.Stage} {request.EntryPoint}]", diagnostics);
            if (!File.Exists(temporaryReflection))
                throw new ShaderCompilationException(
                    $"Shader compiler produced no reflection: '{Path.GetFileName(sourceFullPath)}' [{request.Stage} {request.EntryPoint}]", diagnostics);
            _log?.Debug($"Shader compiled: {Path.GetFileName(sourceFullPath)} [{request.Stage} {request.EntryPoint}]");
            byte[] bytecode = kind == ShaderBytecodeKind.Dxbc
                ? CompileHlsl(HlslClipFlip.Apply(File.ReadAllText(temporaryOutput), request.EntryPoint, request.Stage, _log, sourceFullPath),
                    sourceFullPath, request)
                : File.ReadAllBytes(temporaryOutput);
            return (bytecode, File.ReadAllText(temporaryReflection));
        }
        finally
        {
            if (File.Exists(temporaryOutput))
                File.Delete(temporaryOutput);
            if (File.Exists(temporaryReflection))
                File.Delete(temporaryReflection);
        }
    }

    private static byte[] CompileHlsl(string source, string sourceFullPath, ShaderCompilationRequest request) =>
        HlslCompiler.Compile(source, sourceFullPath, request.Stage, request.EntryPoint, request.Options.Profile,
            request.Options.OptimizationLevel);

    private static void ValidateOptions(ShaderCompilationRequest request)
    {
        ShaderCompilationOptions options = request.Options;
        ShaderBytecodeKind kind = KindForTarget(options.Target);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Profile);
        if (options.OptimizationLevel is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(request), "Optimization level must be between 0 and 3.");
        _ = StageName(request.Stage);
        if (kind == ShaderBytecodeKind.SpirV && IsRayTracing(request.Stage)
            && Regex.Match(options.Profile, @"^(?:glsl_)?spirv_1_(\d+)$") is { Success: true } match
            && int.Parse(match.Groups[1].Value) < 4)
            throw new ArgumentException("Ray tracing requires SPIR-V 1.4 or newer.", nameof(request));
        foreach (string capability in options.Capabilities)
            ArgumentException.ThrowIfNullOrWhiteSpace(capability);
    }

    private static IEnumerable<string> BuildArguments(ShaderCompilationRequest request, string sourceFullPath)
    {
        ShaderCompilationOptions options = request.Options;
        ShaderBytecodeKind kind = KindForTarget(options.Target);
        List<string> arguments =
        [
            sourceFullPath, "-target", options.Target, "-profile", options.Profile,
            "-entry", request.EntryPoint, "-stage", StageName(request.Stage),
            options.RowMajorMatrices ? "-matrix-layout-row-major" : "-matrix-layout-column-major",
            $"-O{options.OptimizationLevel}",
        ];
        if (options.PreserveEntryPointName && kind == ShaderBytecodeKind.SpirV)
            arguments.Add("-fvk-use-entrypoint-name");
        IEnumerable<string> capabilities = options.Capabilities;
        if (kind == ShaderBytecodeKind.SpirV && IsRayTracing(request.Stage))
            capabilities = capabilities.Append("GL_EXT_ray_tracing");
        foreach (string capability in capabilities.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            arguments.Add("-capability");
            arguments.Add(capability);
        }
        foreach ((string key, string? value) in request.Defines.OrderBy(kvp => kvp.Key, StringComparer.Ordinal))
            arguments.Add(value is null ? $"-D{key}" : $"-D{key}={value}");
        foreach (string directory in GetIncludeDirectories(request, sourceFullPath))
        {
            arguments.Add("-I");
            arguments.Add(directory);
        }
        return arguments;
    }

    private string ComputeCacheKey(ShaderCompilationRequest request, string sourceFullPath)
    {
        StringBuilder key = new();
        AppendKey(key, "engine-slang-cache-v7");
        AppendKey(key, GetCompilerIdentity());
        string[] arguments = BuildArguments(request, Path.GetFileName(sourceFullPath)).ToArray();
        for (int index = 0; index < arguments.Length; index++)
        {
            if (arguments[index] == "-I")
            {
                index++;
                continue;
            }
            AppendKey(key, arguments[index]);
        }
        HashSet<string> visited = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        AppendShaderSource(key, sourceFullPath, visited, GetIncludeDirectories(request, sourceFullPath));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString()))).ToLowerInvariant();
    }

    private string GetCompilerIdentity()
    {
        if (VirtualFileSystem.IsMounted)
        {
            string fingerprint = ReadCompilerFingerprint();
            if (fingerprint.Length > 0)
                return fingerprint;
        }
        string? slangcPath = ResolveSlangcPath();
        if (slangcPath is null)
        {
            string fingerprint = ReadCompilerFingerprint();
            if (fingerprint.Length > 0)
                return fingerprint;
            return "compiler-unavailable";
        }
        // The driver version alone is not enough: packaged compiler/backend DLLs can change independently.
        string directory = Path.GetDirectoryName(slangcPath)!;
        string[] files = Directory.EnumerateFiles(directory)
            .Where(path => path == slangcPath || Path.GetFileName(path).StartsWith("slang", StringComparison.OrdinalIgnoreCase)
                && (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || path.Contains(".so", StringComparison.Ordinal) || path.EndsWith(".dylib", StringComparison.Ordinal)))
            .Append(slangcPath).Distinct().Order(StringComparer.Ordinal).ToArray();
        string state = string.Join('|', files.Select(path => { FileInfo file = new(path); return $"{path}:{file.Length}:{file.LastWriteTimeUtc.Ticks}"; }));
        lock (_identityLock)
        {
            if (_compilerFileState == state)
                return _compilerIdentity!;
            StringBuilder identity = new();
            foreach (string path in files)
            {
                AppendKey(identity, path);
                using FileStream stream = File.OpenRead(path);
                AppendKey(identity, Convert.ToHexString(SHA256.HashData(stream)));
            }
            _compilerIdentity = identity.ToString();
            _compilerFileState = state;
            return _compilerIdentity;
        }
    }

    private string ReadCompilerFingerprint()
    {
        try
        {
            string path = Path.Combine(_cacheDirectory, ".compiler-id");
            return VirtualFileSystem.TryReadAllText(path)?.Trim() ?? string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    public string? TryGetCompilerIdentity()
    {
        string? slangcPath = ResolveSlangcPath();
        if (slangcPath is null)
            return null;
        return GetCompilerIdentity();
    }

    private static void AppendKey(StringBuilder key, string value) => key.Append(value.Length).Append(':').Append(value);

    private static string[] GetIncludeDirectories(ShaderCompilationRequest request, string sourceFullPath) =>
        new[] { Path.GetDirectoryName(sourceFullPath)! }.Concat(request.Options.IncludeDirectories.Select(Path.GetFullPath)).Distinct().ToArray();

    private static void AppendShaderSource(StringBuilder key, string path, HashSet<string> visited, IReadOnlyList<string> includeDirectories)
    {
        string fullPath = Path.GetFullPath(path);
        if (!visited.Add(fullPath))
            return;
        string source = VirtualFileSystem.ReadAllText(fullPath);
        AppendKey(key, Path.GetFileName(fullPath));
        AppendKey(key, source);
        string directory = Path.GetDirectoryName(fullPath)!;
        IEnumerable<string> dependencies = Regex.Matches(source, @"(?m)^\s*(?:export\s+)?import\s+([A-Za-z_][A-Za-z0-9_\.]*)\s*;")
            .Select(match => match.Groups[1].Value.Replace('.', Path.DirectorySeparatorChar) + ".slang")
            .Concat(Regex.Matches(source, "(?m)^\\s*#\\s*include\\s*[\"<]([^\">]+)[\">]").Select(match => match.Groups[1].Value));
        foreach (string dependency in dependencies)
        {
            string? resolved = new[] { directory }.Concat(includeDirectories)
                .Select(root => Path.Combine(root, dependency)).FirstOrDefault(VirtualFileSystem.Exists);
            if (resolved is not null)
                AppendShaderSource(key, resolved, visited, includeDirectories);
        }
    }

    private static bool IsRayTracing(ShaderStage stage) => stage is ShaderStage.RayGeneration or ShaderStage.Miss
        or ShaderStage.ClosestHit or ShaderStage.AnyHit or ShaderStage.Intersection or ShaderStage.Callable;

    private static string StageName(ShaderStage stage) => stage switch
    {
        ShaderStage.Vertex => "vertex",
        ShaderStage.Fragment => "fragment",
        ShaderStage.Compute => "compute",
        ShaderStage.Geometry => "geometry",
        ShaderStage.TessellationControl => "hull",
        ShaderStage.TessellationEvaluation => "domain",
        ShaderStage.RayGeneration => "raygeneration",
        ShaderStage.Miss => "miss",
        ShaderStage.ClosestHit => "closesthit",
        ShaderStage.AnyHit => "anyhit",
        ShaderStage.Intersection => "intersection",
        ShaderStage.Callable => "callable",
        _ => throw new NotSupportedException($"Shader stage '{stage}' is not supported by the Slang compiler."),
    };
}
