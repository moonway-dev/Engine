namespace Engine.Scripting;

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Engine.Mathematics;
using Engine.Platform;
using Engine.Scene;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Engine.Core;

public sealed record ScriptTypeRegistration(
    string Key,
    string DisplayName,
    Type ComponentType,
    Type BehaviourType,
    Func<Component> CreateComponent,
    string Category = "",
    int CategoryOrder = 0);

public sealed class ScriptCompilationResult
{
    public bool Success { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = [];

    public ScriptLoadContext? LoadContext { get; init; }

    public IReadOnlyList<ScriptTypeRegistration> Scripts { get; init; } = [];
}

public sealed class ScriptCompiler
{
    private static readonly string[] ImplicitUsings =
    [
        "global using System;",
        "global using System.Collections.Generic;",
        "global using System.Linq;",
        "global using Engine.Mathematics;",
        "global using Engine.Platform;",
        "global using Engine.Scene;",
        "global using Engine.Audio;",
        "global using Engine.Scripting;",
    ];

    private static IReadOnlyList<MetadataReference>? _referenceCache;
    public static List<string> FindNetworkTypes(string scriptsRoot, IReadOnlyList<string> libraries)
    {
        if (!Directory.Exists(scriptsRoot)) return [];
        var trees = EnumerateScriptFiles(scriptsRoot).Select(file => CSharpSyntaxTree.ParseText(string.Join(Environment.NewLine, ImplicitUsings) + Environment.NewLine + File.ReadAllText(file), path: file)).ToArray();
        var references = BuildReferences().Concat(libraries.Where(path => ScriptLoadContext.GetManagedName(path) is not null).Select(path => MetadataReference.CreateFromFile(path)));
        var compilation = CSharpCompilation.Create("NetworkTypeDiscovery", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        HashSet<string> types = new(StringComparer.Ordinal);
        foreach (var tree in trees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method || !method.IsGenericMethod || method.TypeArguments.Length != 1) continue;
                string owner = method.ContainingType.ToDisplayString();
                if (!((owner == "Engine.Scene.NetworkData" && (method.Name == "Serialize" || method.Name == "TryDeserialize"))
                    || (owner == "Engine.Scene.NetworkIdentity" && (method.Name == "SetState" || method.Name == "TryGetState"))
                    || (owner == "Engine.Scene.NetworkManager" && (method.Name == "SendCommand" || method.Name == "SendCommandAtTick" || method.Name == "SubscribeInput")))) continue;
                ITypeSymbol type = method.TypeArguments[0];
                if (type.TypeKind == TypeKind.TypeParameter || type.TypeKind == TypeKind.Error || type.IsAnonymousType)
                    throw new InvalidOperationException($"Network type must be concrete for Native AOT: {invocation.GetLocation().GetLineSpan()}.");
                types.Add(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            }
        }
        return types.Order(StringComparer.Ordinal).ToList();
    }

    public ScriptCompilationResult Compile(string scriptsRoot) => Compile(scriptsRoot, assemblyOutput: null);

    public ScriptCompilationResult Compile(string scriptsRoot, Stream? assemblyOutput, IReadOnlyList<string>? libraries = null)
    {
        if (!Directory.Exists(scriptsRoot))
            return new ScriptCompilationResult
            {
                Success = true,
                Errors = [],
                Scripts = [],
            };
        libraries ??= Engine.Assets.DllPluginSettings.Find(Path.GetDirectoryName(Path.GetFullPath(scriptsRoot))!, System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier);
        var plugins = libraries.Where(path => ScriptLoadContext.GetManagedName(path) is not null).Select(path => MetadataReference.CreateFromFile(path));
        List<string> errors = [];
        List<SyntaxTree> trees = [];
        List<(string ClassName, string ComponentName)> discovered = [];
        HashSet<string> componentNames = [];

        foreach (string file in EnumerateScriptFiles(scriptsRoot))
        {
            string text;
            try
            {
                text = File.ReadAllText(file);
            }
            catch (IOException exception)
            {
                errors.Add($"{file}: {exception.Message}");
                continue;
            }
            SyntaxTree tree = CSharpSyntaxTree.ParseText(string.Join(Environment.NewLine, ImplicitUsings) + Environment.NewLine + text, path: file);
            trees.Add(tree);
            foreach (ClassDeclarationSyntax classDeclaration in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!IsScriptClass(classDeclaration, errors))
                    continue;
                string componentName = $"{classDeclaration.Identifier.Text}Component";
                if (!componentNames.Add(componentName))
                {
                    errors.Add($"{file}: duplicate script class name '{classDeclaration.Identifier.Text}'.");
                    continue;
                }
                discovered.Add((classDeclaration.Identifier.Text, componentName));
            }
        }

        foreach ((string className, string componentName) in discovered)
            trees.Add(GenerateComponentTree(className, componentName));

        CSharpCompilation compilation = CSharpCompilation.Create(
            "EngineScripts",
            trees,
            BuildReferences().Concat(plugins),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                optimizationLevel: OptimizationLevel.Release,
                concurrentBuild: false,
                deterministic: true,
                assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default));

        using MemoryStream peStream = new();
        EmitResult emit = compilation.Emit(peStream);
        if (!emit.Success)
        {
            foreach (Diagnostic diagnostic in emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(64))
                errors.Add(diagnostic.ToString());
            return new ScriptCompilationResult { Success = false, Errors = errors };
        }

        peStream.Position = 0;
        if (assemblyOutput is not null)
        {
            peStream.CopyTo(assemblyOutput);
            assemblyOutput.Position = 0;
            peStream.Position = 0;
        }
        ScriptLoadContext loadContext = new(libraries);
        Assembly assembly;
        try
        {
            assembly = loadContext.LoadFromStream(peStream);
        }
        catch (Exception exception)
        {
            errors.Add($"Failed to load compiled script assembly: {exception.Message}");
            loadContext.Unload();
            return new ScriptCompilationResult { Success = false, Errors = errors };
        }

        List<ScriptTypeRegistration> registrations = [];
        foreach ((string className, string componentName) in discovered)
        {
            Type? componentType = assembly.GetType($"EngineGenerated.{componentName}");
            Type? behaviourType = assembly
                .GetExportedTypes()
                .FirstOrDefault(type => type.Name == className
                    && typeof(ScriptBehaviour).IsAssignableFrom(type)
                    && !type.IsAbstract);
            if (componentType is null || behaviourType is null)
            {
                errors.Add($"Script '{className}' could not be resolved in the compiled assembly.");
                continue;
            }
            registrations.Add(new ScriptTypeRegistration(
                className,
                componentName,
                componentType,
                behaviourType,
                () => (Component)Activator.CreateInstance(componentType)!,
                InspectorCategory(behaviourType),
                InspectorCategoryOrder(behaviourType)));
        }

        return new ScriptCompilationResult
        {
            Success = true,
            Errors = errors,
            LoadContext = loadContext,
            Scripts = registrations,
        };
    }

    public static string InspectorCategory(Type type) =>
        type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true)?.Name ?? string.Empty;

    public static int InspectorCategoryOrder(Type type) =>
        type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true)?.Order ?? 0;

    private static IEnumerable<string> EnumerateScriptFiles(string scriptsRoot) =>
        Directory
            .EnumerateFiles(scriptsRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
                !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);

    private static bool IsScriptClass(ClassDeclarationSyntax classDeclaration, List<string> errors)
    {
        if (classDeclaration.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.AbstractKeyword) || modifier.IsKind(SyntaxKind.StaticKeyword)))
            return false;
        if (!classDeclaration.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PublicKeyword)))
            return false;
        if (classDeclaration.TypeParameterList is not null)
            return false;
        if (!DerivesFromScriptBehaviour(classDeclaration))
            return false;
        ConstructorDeclarationSyntax? constructor = classDeclaration.Members
            .OfType<ConstructorDeclarationSyntax>()
            .FirstOrDefault(member => !member.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.StaticKeyword)));
        if (constructor is not null && constructor.ParameterList.Parameters.Count != 0)
        {
            errors.Add($"Script class '{classDeclaration.Identifier.Text}' must have a parameterless constructor.");
            return false;
        }
        return true;
    }

    private static bool DerivesFromScriptBehaviour(ClassDeclarationSyntax classDeclaration)
    {
        if (classDeclaration.BaseList is null)
            return false;
        foreach (BaseTypeSyntax baseType in classDeclaration.BaseList.Types)
        {
            string name = baseType.Type.ToString().Trim();
            if (name.Equals("ScriptBehaviour", StringComparison.Ordinal)
                || name.Equals("Engine.Scripting.ScriptBehaviour", StringComparison.Ordinal)
                || name.EndsWith(".ScriptBehaviour", StringComparison.Ordinal))
                return true;
            if (name.Equals("RenderFeature", StringComparison.Ordinal)
                || name.Equals("Engine.Rendering.RenderFeature", StringComparison.Ordinal)
                || name.EndsWith(".RenderFeature", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static SyntaxTree GenerateComponentTree(string className, string componentName) =>
        CSharpSyntaxTree.ParseText(
            $$"""
            namespace EngineGenerated
            {
                public sealed class {{componentName}} : Engine.Scene.Script
                {
                    public {{componentName}}()
                    {
                        Script = "{{className}}";
                    }
                }
            }
            """);

    private static bool HasManagedMetadata(string path)
    {
        try
        {
            _ = AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException
                                          or BadImageFormatException
                                          or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [UnconditionalSuppressMessage("SingleFile", "IL3000:Avoid accessing Assembly file path when publishing as a single file",
        Justification = "Packaged players load precompiled scripts. Runtime script compilation requires file-backed assemblies.")]
    private static IReadOnlyList<MetadataReference> BuildReferences()
    {
        if (_referenceCache is not null)
            return _referenceCache;
        List<MetadataReference> references = [];
        foreach (Assembly assembly in new[]
        {
            typeof(Script).Assembly,
            typeof(Engine.Audio.AudioSource).Assembly,
            typeof(Engine.Physics.Rigidbody).Assembly,
            typeof(RecursiveAI.OnePhysics.Physics3D.Body).Assembly,
            typeof(RecursiveAI.OneMath.Vector3F).Assembly,
            typeof(ScriptBehaviour).Assembly,
            typeof(Vector3).Assembly,
            typeof(KeyCode).Assembly,
            typeof(IEngineContext).Assembly,
            typeof(Engine.Rendering.RendererModule).Assembly,
            typeof(Engine.Animation.AnimationMixer).Assembly,
            typeof(Engine.RHI.IDevice).Assembly,
            typeof(Engine.Shaders.SlangShaderCompiler).Assembly,
        })
        {
            if (!string.IsNullOrEmpty(assembly.Location))
                references.Add(MetadataReference.CreateFromFile(assembly.Location));
        }
        string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty;
        if (runtimeDirectory.Length > 0)
        {
            foreach (string file in Directory.EnumerateFiles(runtimeDirectory, "*.dll"))
            {
                if (!HasManagedMetadata(file))
                    continue;
                try
                {
                    references.Add(MetadataReference.CreateFromFile(file));
                }
                catch (Exception exception) when (exception is InvalidOperationException or IOException or BadImageFormatException)
                {
                }
            }
        }
        IReadOnlyList<MetadataReference> cache = references.ToImmutableArray();
        _referenceCache = cache;
        return cache;
    }
}
