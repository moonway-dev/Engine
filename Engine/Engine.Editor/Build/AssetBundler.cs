using Engine.Core;
﻿using System.Security.Cryptography;
using System.Text.Json;
using Engine.Assets;
using Engine.Audio;
using Engine.Scene;
using Engine.Scripting;
using Engine.Rendering;

namespace Engine.Editor.Build;

public static class AssetBundler
{
    private static readonly string[] SkippedExtensions =
    [
        ".cs", ".csproj", ".sln", ".user", ".tmp", ".log", ".pdb", ".exe", ".dll", ".cache", ".pack",
    ];

    public sealed record BundleResult(Dictionary<string, byte[]> Entries, List<string> Scenes, List<string> ReferencedAssets, int ScriptCount);

    public static BundleResult Collect(BuildRequest request, string shaderDirectory, bool includeScriptAssembly, Action<string>? log = null, params string[] additionalShaderDirectories) =>
        Collect(request, shaderDirectory, includeScriptAssembly, log, libraries: null, additionalShaderDirectories: additionalShaderDirectories);

    internal static BundleResult Collect(BuildRequest request, string shaderDirectory, bool includeScriptAssembly, Action<string>? log,
        IReadOnlyList<string>? libraries, string[] additionalShaderDirectories, Action<string>? scriptWarning = null, Action<string>? scriptError = null)
    {
        string projectRoot = Path.GetFullPath(request.ProjectRoot);
        Dictionary<string, byte[]> entries = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> pendingScenes = new(StringComparer.OrdinalIgnoreCase);

        foreach (string scene in request.Profile.Scenes)
            pendingScenes.Add(scene);
        if (pendingScenes.Count == 0)
        {
            foreach (string file in ProjectFiles.EnumerateFiles(projectRoot, request.Profile.OutputDirectory))
                if (Path.GetExtension(file).Equals(".scene", StringComparison.OrdinalIgnoreCase))
                    pendingScenes.Add(Path.GetRelativePath(projectRoot, file).Replace(Path.DirectorySeparatorChar, '/'));
        }

        AssetCatalog catalog = new(projectRoot, request.Profile.OutputDirectory);
        Queue<string> toScan = new();
        List<string> referenced = [];
        List<string> bundledScenes = [];

        foreach (string scene in pendingScenes.Order(StringComparer.OrdinalIgnoreCase))
        {
            string source = Path.Combine(projectRoot, scene);
            if (!File.Exists(source))
            {
                log?.Invoke($"warning: scene '{scene}' does not exist, skipped");
                continue;
            }
            AddFile(entries, projectRoot, source);
            toScan.Enqueue(scene);
            bundledScenes.Add(scene);
        }

        string startup = request.Profile.StartupScene;
        string projectFile = ProjectFilePath.Resolve(projectRoot);
        if (File.Exists(projectFile))
        {
            entries[Path.GetFileName(projectFile)] = string.IsNullOrWhiteSpace(startup)
                ? File.ReadAllBytes(projectFile)
                : RewriteStartupScene(projectFile, startup);
        }
        entries["build.json"] = JsonSerializer.SerializeToUtf8Bytes(new BuildInfoPayload(
            string.IsNullOrWhiteSpace(request.Profile.ProductName) ? "Game" : request.Profile.ProductName,
            request.Profile.Version,
            request.Profile.Platform,
            request.Profile.Mode,
            startup,
            request.Profile.TargetRhi,
            request.Profile.ShaderTargets), BuildInfoJsonOptions);

        while (toScan.TryDequeue(out string? relative))
        {
            string fullPath = Path.Combine(projectRoot, relative);
            if (!File.Exists(fullPath))
                continue;
            foreach (string reference in CollectReferences(fullPath))
            {
                string? resolvedPath = ResolveReference(catalog, projectRoot, reference, log);
                if (resolvedPath is null)
                    continue;
                string resolvedRelative = Path.GetRelativePath(projectRoot, resolvedPath).Replace(Path.DirectorySeparatorChar, '/');
                if (entries.ContainsKey(resolvedRelative))
                    continue;
                AddFile(entries, projectRoot, resolvedPath);
                referenced.Add(resolvedRelative);
                if (resolvedPath.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)
                    || resolvedPath.EndsWith(".animlib", StringComparison.OrdinalIgnoreCase)
                    || resolvedPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                    || resolvedPath.EndsWith(".terrain", StringComparison.OrdinalIgnoreCase)
                    || resolvedPath.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                    toScan.Enqueue(resolvedRelative);
            }
        }

        int scriptCount = 0;
        if (includeScriptAssembly)
        {
            ScriptCompiler compiler = new();
            using MemoryStream assemblyOutput = new();
            ScriptCompilationResult result = compiler.Compile(projectRoot, assemblyOutput, libraries ?? DllPluginSettings.Find(projectRoot, request.Profile.Platform, request.Profile.OutputDirectory));
            try
            {
                if (!result.Success)
                {
                    foreach (string error in result.Errors)
                        (scriptError ?? log)?.Invoke(error);
                    throw new InvalidOperationException("Script compilation failed; the build cannot continue.");
                }
                foreach (string warning in result.Errors)
                    (scriptWarning ?? log)?.Invoke(warning);
                scriptCount = result.Scripts.Count;
                entries["Scripts/Scripts.dll"] = assemblyOutput.ToArray();
                log?.Invoke($"scripts: {scriptCount} script(s) compiled to assembly ({assemblyOutput.Length / 1024.0:F0} KB)");
            }
            finally
            {
                result.LoadContext?.Unload();
            }
        }

        AddShaderSources(entries, shaderDirectory, log);
        foreach (string additionalDirectory in additionalShaderDirectories)
            AddShaderSources(entries, additionalDirectory, log);
        string logoPath = Path.Combine(request.EngineRoot, "Engine", "Engine.Editor", "Icons", "logo.png");
        if (File.Exists(logoPath))
            entries["Branding/logo.png"] = File.ReadAllBytes(logoPath);
        AddProjectSources(entries, projectRoot, request.Profile.OutputDirectory, log);
        AddShaderCache(entries, projectRoot);

        return new BundleResult(entries, bundledScenes, referenced, scriptCount);
    }

    public static List<string> ListScriptClassNames(string scriptsRoot)
    {
        if (!Directory.Exists(scriptsRoot))
            return [];
        string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(scriptsRoot));
        string projectRoot = Path.GetFileName(fullRoot).Equals("Scripts", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(fullRoot) ?? fullRoot : fullRoot;
        var libraries = ScriptLoadContext.ClassifyLibraries(DllPluginSettings.Find(projectRoot, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier));
        var analysis = ScriptCompiler.AnalyzeAot(projectRoot, libraries, ScriptCompiler.ScriptAssemblyName);
        if (analysis.Errors.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, analysis.Errors));
        return analysis.Scripts.Select(script => script.Key).ToList();
    }

    public static string GenerateScriptComponents(IEnumerable<ScriptClass> scripts) => ScriptCompiler.GenerateComponentSource(scripts);

    public static string GenerateScriptComponents(List<string> classNames) =>
        GenerateScriptComponents(classNames.Select(name => new ScriptClass(name, $"global::@{name}")));

    public static string GenerateNetworkJsonContext(List<string> typeNames) => GenerateGameJsonContext(typeNames, network: true);

    public static string GenerateConfigurationJsonContext(IReadOnlyList<string> typeNames)
    {
        System.Text.StringBuilder builder = new();
        builder.AppendLine("using System.Runtime.CompilerServices;");
        builder.AppendLine("using System.Text.Json.Serialization;");
        builder.AppendLine("namespace EngineGenerated;");
        for (int i = 0; i < typeNames.Count; i++)
            builder.AppendLine($"[JsonSerializable(typeof({typeNames[i]}), TypeInfoPropertyName = \"RegisteredType{i}\")]");
        builder.AppendLine("[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true, UseStringEnumConverter = true, GenerationMode = JsonSourceGenerationMode.Metadata)]");
        builder.AppendLine("internal partial class GameConfigurationJsonContext : JsonSerializerContext");
        builder.AppendLine("{");
        builder.AppendLine("    [ModuleInitializer]");
        builder.AppendLine("    internal static void Register()");
        builder.AppendLine("    {");
        for (int i = 0; i < typeNames.Count; i++)
            builder.AppendLine($"        global::Engine.Core.EngineConfiguration.RegisterSectionType(Default.RegisteredType{i});");
        builder.AppendLine("    }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    public static string GenerateGameJsonContext(IReadOnlyList<string> typeNames, bool network)
    {
        System.Text.StringBuilder builder = new();
        builder.AppendLine("using System.Runtime.CompilerServices;");
        builder.AppendLine("using System.Text.Json.Serialization;");
        builder.AppendLine("namespace EngineGenerated;");
        for (int i = 0; i < typeNames.Count; i++)
            builder.AppendLine($"[JsonSerializable(typeof({typeNames[i]}), TypeInfoPropertyName = \"RegisteredType{i}\")]");
        builder.AppendLine(network
            ? "[JsonSourceGenerationOptions(IncludeFields = true, MaxDepth = 16, GenerationMode = JsonSourceGenerationMode.Metadata)]"
            : "[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true, Converters = new[] { typeof(global::Engine.Mathematics.MathJsonConverterFactory) }, GenerationMode = JsonSourceGenerationMode.Metadata)]");
        builder.AppendLine($"internal partial class Game{(network ? "Network" : "Scene")}JsonContext : JsonSerializerContext");
        builder.AppendLine("{");
        builder.AppendLine("    [ModuleInitializer]");
        builder.AppendLine("    internal static void Register()");
        builder.AppendLine("    {");
        for (int i = 0; i < typeNames.Count; i++)
            builder.AppendLine($"        global::Engine.Scene.{(network ? "NetworkData.RegisterTypeInfo" : "SceneSerializer.RegisterJsonTypeInfo")}(Default.RegisteredType{i});");
        builder.AppendLine("    }");
        builder.AppendLine("}");
        return builder.ToString();
    }
    private static readonly JsonSerializerOptions BuildInfoJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record BuildInfoPayload(
        string ProductName,
        string Version,
        string Platform,
        string Mode,
        string StartupScene,
        string DefaultRhi,
        IReadOnlyList<string> ShaderTargets);

    private static void AddShaderSources(Dictionary<string, byte[]> entries, string shaderDirectory, Action<string>? log)
    {
        if (!Directory.Exists(shaderDirectory))
        {
            log?.Invoke($"warning: shader directory '{shaderDirectory}' not found; player will not render");
            return;
        }
        foreach (string file in Directory.EnumerateFiles(shaderDirectory, "*.slang", SearchOption.AllDirectories))
        {
            string key = "Shaders/" + Path.GetRelativePath(shaderDirectory, file).Replace(Path.DirectorySeparatorChar, '/');
            entries[key] = File.ReadAllBytes(file);
        }
    }

    private static void AddProjectSources(Dictionary<string, byte[]> entries, string projectRoot, string outputDirectory, Action<string>? log)
    {
        int count = 0;
        foreach (string file in AssetCatalog.EnumerateProjectFiles(projectRoot, outputDirectory))
        {
            string extension = Path.GetExtension(file);
            if (extension.Equals(".meta", StringComparison.OrdinalIgnoreCase)
                || SkippedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) || file.EndsWith(".dll.plugin.json", StringComparison.OrdinalIgnoreCase))
                continue;
            string key = Path.GetRelativePath(projectRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (entries.ContainsKey(key))
                continue;
            AddFile(entries, projectRoot, file);
            count++;
        }
        log?.Invoke($"project: {count} file(s) bundled");
    }

    private static void AddShaderCache(Dictionary<string, byte[]> entries, string projectRoot)
    {
        string cacheDirectory = Path.Combine(projectRoot, "Cache", "Shaders");
        if (!Directory.Exists(cacheDirectory))
            return;
        foreach (string file in Directory.EnumerateFiles(cacheDirectory, "*", SearchOption.AllDirectories))
        {
            string key = Path.GetRelativePath(projectRoot, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!entries.ContainsKey(key))
                entries[key] = File.ReadAllBytes(file);
        }
    }

    private static byte[] RewriteStartupScene(string projectFile, string startupScene)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(projectFile));
            JsonElement cloned = document.RootElement.Clone();
            using MemoryStream stream = new();
            using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                foreach (JsonProperty property in cloned.EnumerateObject())
                {
                    if (property.Name == "LastScene")
                        writer.WriteString("LastScene", startupScene);
                    else
                        property.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }
        catch (JsonException)
        {
            return File.ReadAllBytes(projectFile);
        }
    }

    private static void AddFile(Dictionary<string, byte[]> entries, string projectRoot, string fullPath)
    {
        string relative = Path.GetRelativePath(projectRoot, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        entries[relative] = File.ReadAllBytes(fullPath);
        string meta = fullPath + ".meta";
        if (File.Exists(meta))
        {
            string metaKey = relative + ".meta";
            entries[metaKey] = File.ReadAllBytes(meta);
        }
    }

    private static IEnumerable<string> CollectReferences(string path)
    {
        if (path.EndsWith(".terrain", StringComparison.OrdinalIgnoreCase))
        {
            using Stream stream = File.OpenRead(path);
            return TerrainData.FromStream(stream).GetFoliageAssetReferences().Where(reference => !reference.IsEmpty)
                .Select(reference => reference.Key).ToArray();
        }

        HashSet<string> references = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
            Walk(document.RootElement, references);
        }
        catch (JsonException)
        {
        }
        return references;
    }

    private static void Walk(JsonElement element, HashSet<string> references)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                string value = element.GetString() ?? string.Empty;
                if (value.StartsWith("guid:", StringComparison.OrdinalIgnoreCase) && value.Length > 5)
                    references.Add(value[5..]);
                else if (LooksLikeAssetPath(value))
                    references.Add(value);
                break;
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                    Walk(property.Value, references);
                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                    Walk(item, references);
                break;
        }
    }

    private static bool LooksLikeAssetPath(string value)
    {
        if (value.Length == 0 || value.Length > 260 || value.Contains('\\') || value.Contains(':'))
            return false;
        string extension = Path.GetExtension(value);
        if (extension.Length < 2 || SkippedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return false;
        return ModelImporter.IsSupportedExtension(extension)
            || AudioFormats.IsSupportedExtension(extension)
            || extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tga", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".hdr", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".mat", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".anim", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".animlib", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".terrain", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".prefab", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveReference(AssetCatalog catalog, string projectRoot, string reference, Action<string>? log)
    {
        string key = reference.StartsWith("guid:", StringComparison.OrdinalIgnoreCase) ? reference[5..] : reference;
        if (string.IsNullOrWhiteSpace(key))
            return null;
        try
        {
            if (IsGuidShape(key) || reference.StartsWith("guid:", StringComparison.OrdinalIgnoreCase))
                return catalog.ResolvePath(new AssetReference("guid:" + key));
            string direct = Path.GetFullPath(Path.Combine(projectRoot, key));
            return File.Exists(direct) ? direct : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (IsGuidShape(key))
                log?.Invoke($"warning: unresolved asset reference '{reference}'");
            return null;
        }
    }

    private static bool IsGuidShape(string value) =>
        value.Length == 32 && value.All(character => Uri.IsHexDigit(character));
}
