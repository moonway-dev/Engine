namespace Engine.Scripting;

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Mathematics;
using Engine.Platform;
using Engine.Scene;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Operations;
using Engine.Core;

public sealed record ScriptTypeRegistration(
    string Key,
    string DisplayName,
    [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.Interfaces)]
    [param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicProperties | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.Interfaces)] Type ComponentType,
    [property: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.Interfaces)]
    [param: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.NonPublicFields | DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.Interfaces)] Type BehaviourType,
    Func<Component> CreateComponent,
    Func<ScriptBehaviour> CreateBehaviour,
    string Category = "",
    int CategoryOrder = 0,
    bool SupportsFixedUpdateReplay = false);

public sealed record ScriptClass(string Key, string TypeName, IReadOnlyList<ScriptRollbackField>? RollbackFields = null);

public sealed record ScriptRollbackField(string DeclaringTypeName, string Name);

public sealed record AotScriptAnalysis(
    IReadOnlyList<string> SourceFiles,
    IReadOnlyList<ScriptClass> Scripts,
    List<string> NetworkTypes,
    List<string> SceneTypes,
    List<string> ConfigurationTypes,
    IReadOnlyList<string> Errors);

public sealed class ScriptCompilationResult
{
    public bool Success { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = [];

    public ScriptLoadContext? LoadContext { get; init; }

    public IReadOnlyList<ScriptTypeRegistration> Scripts { get; init; } = [];
}

public sealed class ScriptCompiler
{
    public const string ScriptAssemblyName = "EngineScripts";

    private static readonly string[] ImplicitUsings =
    [
        "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks",
        "Engine.Mathematics", "Engine.Platform", "Engine.Scene", "Engine.Audio", "Engine.Scripting",
    ];

    public static string GenerateGlobalUsings() => string.Join(Environment.NewLine, ImplicitUsings.Select(ns => $"global using global::{ns};"));

    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp13, preprocessorSymbols:
    [
        "TRACE", "RELEASE", "NET", "NETCOREAPP", "NET10_0",
        "NETCOREAPP1_0_OR_GREATER", "NETCOREAPP1_1_OR_GREATER", "NETCOREAPP2_0_OR_GREATER", "NETCOREAPP2_1_OR_GREATER",
        "NETCOREAPP2_2_OR_GREATER", "NETCOREAPP3_0_OR_GREATER", "NETCOREAPP3_1_OR_GREATER",
        .. Enumerable.Range(5, 6).Select(major => $"NET{major}_0_OR_GREATER"),
    ]);
    private static readonly Lazy<IReadOnlyList<PortableExecutableReference>> References = new(BuildReferences);

    public static List<string> FindNetworkTypes(string scriptsRoot, IReadOnlyList<string> libraries) =>
        FindAotJsonTypes(scriptsRoot, libraries).NetworkTypes;

    public static (List<string> NetworkTypes, List<string> SceneTypes) FindAotJsonTypes(string scriptsRoot, IReadOnlyList<string> libraries, string assemblyName = "EnginePlayer")
    {
        AotScriptAnalysis analysis = AnalyzeAot(scriptsRoot, ScriptLoadContext.ClassifyLibraries(libraries), assemblyName);
        if (analysis.Errors.Count > 0)
            throw new InvalidOperationException(string.Join(Environment.NewLine, analysis.Errors));
        return (analysis.NetworkTypes, analysis.SceneTypes);
    }

    public static AotScriptAnalysis AnalyzeAot(string scriptsRoot, IReadOnlyList<ScriptLibrary> libraries, string assemblyName)
    {
        List<string> errors = [];
        var (compilation, trees) = CreateCompilation(scriptsRoot, libraries, assemblyName, errors);
        if (compilation is null)
            return new([], [], [], [], [], errors);
        SemanticModel[] models = trees.Select(tree => compilation.GetSemanticModel(tree)).ToArray();
        var scripts = DiscoverScripts(compilation, models, errors, validateRollbackFields: true);
        var (networkTypes, sceneTypes, configurationTypes) = FindAotJsonTypes(compilation, models, scripts, errors);
        foreach (SemanticModel model in models)
            FindUnsupportedAotOperations(model, errors);
        var withComponents = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(GenerateComponentSource(scripts.Select(script => script.Class)),
            ParseOptions, path: "GameScripts.g.cs"));
        errors.AddRange(withComponents.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()));
        return new(trees.Select(tree => tree.FilePath).ToArray(), scripts.Select(script => script.Class).ToArray(), networkTypes, sceneTypes, configurationTypes, errors);
    }

    private static (List<string> NetworkTypes, List<string> SceneTypes, List<string> ConfigurationTypes) FindAotJsonTypes(CSharpCompilation compilation, SemanticModel[] models,
        IReadOnlyList<(ScriptClass Class, INamedTypeSymbol Symbol)> scripts, List<string> errors)
    {
        var networkTypes = new HashSet<string>(StringComparer.Ordinal);
        var sceneTypes = new HashSet<string>(StringComparer.Ordinal);
        var configurationTypes = new HashSet<string>(StringComparer.Ordinal);
        var registeredSceneTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (SemanticModel model in models)
        {
            foreach (var invocation in model.SyntaxTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
                    continue;
                if (method.Name == nameof(SceneSerializer.RegisterSupportedType)
                    && method.ContainingType.ToDisplayString() == "Engine.Scene.SceneSerializer")
                {
                    if (invocation.ArgumentList.Arguments is [{ Expression: TypeOfExpressionSyntax typeOf }]
                        && model.GetTypeInfo(typeOf.Type).Type is { } registeredType && CanGenerateJsonType(registeredType, compilation))
                        registeredSceneTypes.Add(registeredType);
                    else
                        errors.Add(At(invocation, "AOTSCRIPT003: Scene registration must use typeof with a closed type accessible to generated Native AOT JSON metadata."));
                    continue;
                }
                if (method.IsGenericMethod && method.TypeArguments.Length == 1
                    && method.ContainingType.ToDisplayString() == "Engine.Core.EngineConfiguration"
                    && method.Name is "GetSection" or "SetSection")
                {
                    ITypeSymbol sectionType = method.TypeArguments[0];
                    if (CanGenerateJsonType(sectionType, compilation))
                        configurationTypes.Add(JsonTypeName(sectionType));
                    else
                        errors.Add(At(invocation, $"AOTCONFIG001: Configuration section type '{sectionType}' must be closed and accessible to generated Native AOT JSON metadata."));
                }
            }
        }
        foreach (SemanticModel model in models)
        foreach (ExpressionSyntax expression in model.SyntaxTree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (expression is not (InvocationExpressionSyntax or SimpleNameSyntax or MemberAccessExpressionSyntax)
                || expression.Parent is InvocationExpressionSyntax call && call.Expression == expression
                || expression.Parent is MemberAccessExpressionSyntax access && access.Name == expression
                    && (access.Parent is InvocationExpressionSyntax enclosing && enclosing.Expression == access
                        || model.GetSymbolInfo(access).Symbol is IMethodSymbol)
                || expression.Parent is MemberBindingExpressionSyntax binding && binding.Name == expression && binding.Parent is InvocationExpressionSyntax
                || model.GetSymbolInfo(expression).Symbol is not IMethodSymbol { IsGenericMethod: true, TypeArguments.Length: 1 } method
                || !IsNetworkJsonMethod(method))
                continue;
            ITypeSymbol type = method.TypeArguments[0];
            if (CanGenerateJsonType(type, compilation))
                networkTypes.Add(JsonTypeName(type));
            else
                errors.Add(At(expression, $"AOTSCRIPT002: Network type '{type}' must be closed and accessible to generated Native AOT JSON metadata."));
        }
        foreach (var (_, script) in scripts)
        {
            for (INamedTypeSymbol? current = script; current is not null; current = current.BaseType)
            {
                foreach (ISymbol member in current.GetMembers())
                {
                    if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public || member.GetAttributes().Any(attribute =>
                        attribute.AttributeClass?.ToDisplayString() is "Engine.Scene.SceneIgnoreAttribute" or "System.Text.Json.Serialization.JsonIgnoreAttribute")) continue;
                    ITypeSymbol? type = member switch
                    {
                        IFieldSymbol { IsReadOnly: false, IsConst: false } field => field.Type,
                        IPropertySymbol { IsIndexer: false, GetMethod.DeclaredAccessibility: Accessibility.Public, SetMethod.DeclaredAccessibility: Accessibility.Public } property => property.Type,
                        _ => null,
                    };
                    if (type is null || !IsSceneJsonType(type, registeredSceneTypes)
                        || !(registeredSceneTypes.Contains(type) || type is IArrayTypeSymbol or INamedTypeSymbol { IsGenericType: true }))
                        continue;
                    if (CanGenerateJsonType(type, compilation))
                        sceneTypes.Add(JsonTypeName(type));
                    else
                        errors.Add($"AOTSCRIPT003: Scene member '{member}' uses '{type}', which must be closed and accessible to generated Native AOT JSON metadata.");
                }
            }
        }
        return (networkTypes.Order(StringComparer.Ordinal).ToList(), sceneTypes.Order(StringComparer.Ordinal).ToList(),
            configurationTypes.Order(StringComparer.Ordinal).ToList());
    }

    private static bool IsNetworkJsonMethod(IMethodSymbol method) => (method.ContainingType.ToDisplayString(), method.Name) switch
    {
        ("Engine.Scene.NetworkData", "Serialize" or "TryDeserialize") => true,
        ("Engine.Scene.NetworkIdentity", "SetState" or "TryGetState") => true,
        ("Engine.Scene.NetworkManager", "SendCommand" or "SendCommandAtTick" or "SubscribeInput") => true,
        _ => false,
    };

    private static bool CanGenerateJsonType(ITypeSymbol type, Compilation compilation) => type switch
    {
        IArrayTypeSymbol array => CanGenerateJsonType(array.ElementType, compilation),
        INamedTypeSymbol named => !named.IsAnonymousType && !named.IsUnboundGenericType && !named.IsFileLocal
            && named.TypeKind != TypeKind.Error && compilation.IsSymbolAccessibleWithin(named, compilation.Assembly)
            && named.TypeArguments.All(argument => CanGenerateJsonType(argument, compilation))
            && (named.ContainingType is null || CanGenerateJsonType(named.ContainingType, compilation)),
        _ => false,
    };

    private static bool IsSceneJsonType(ITypeSymbol type, HashSet<ITypeSymbol> registeredTypes) => type switch
    {
        _ when registeredTypes.Contains(type) => true,
        IArrayTypeSymbol array => array.IsSZArray && IsSceneJsonType(array.ElementType, registeredTypes),
        INamedTypeSymbol { IsGenericType: true } named => (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || named.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.List<T>") && IsSceneJsonType(named.TypeArguments[0], registeredTypes),
        _ => type.TypeKind == TypeKind.Enum || type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() is
            "bool" or "byte" or "sbyte" or "short" or "ushort" or "int" or "uint" or "long" or "ulong" or "float" or "double" or "decimal" or "string"
            or "System.Guid" or "Engine.Mathematics.Vector2" or "Engine.Mathematics.Vector3" or "Engine.Mathematics.Vector4" or "Engine.Mathematics.Quaternion" or "Engine.Mathematics.Color"
            or "Engine.Scene.AssetReference" or "Engine.Scene.EntityReference" or "Engine.Scene.ComponentReference" or "Engine.Scene.PostProcessStep" or "Engine.Scene.ShaderParameterValues"
            or "Engine.Scene.InstanceGroupInstance" or "Engine.Rendering.MeshPart" or "Engine.Rendering.MaterialProperties",
    };

    private static string JsonTypeName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    public ScriptCompilationResult Compile(string scriptsRoot) => Compile(scriptsRoot, assemblyOutput: null);

    public ScriptCompilationResult Compile(string scriptsRoot, Stream? assemblyOutput, IReadOnlyList<string>? libraries = null)
    {
        if (!Directory.Exists(scriptsRoot))
            return new ScriptCompilationResult { Success = true };
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return new ScriptCompilationResult { Errors = ["Runtime script compilation is unavailable in Native AOT. Build the project with its script sources instead."] };
        try
        {
            var plugins = ScriptLoadContext.ClassifyLibraries(libraries ?? FindProjectLibraries(scriptsRoot));
            return CompileWithLibraries(scriptsRoot, assemblyOutput, plugins);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ScriptCompilationResult { Errors = [exception.Message] };
        }
    }

    internal static string[] FindProjectLibraries(string scriptsRoot)
    {
        string full = Path.GetFullPath(scriptsRoot);
        string[] found = Engine.Assets.DllPluginSettings.Find(full, RuntimeInformation.RuntimeIdentifier);
        if (found.Length > 0)
            return found;
        string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(full));
        return parent is null ? found : Engine.Assets.DllPluginSettings.Find(parent, RuntimeInformation.RuntimeIdentifier);
    }

    [RequiresDynamicCode("Runtime script compilation emits and loads a managed assembly.")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Compile is gated by RuntimeFeature.IsDynamicCodeSupported, so this script assembly is loaded only on the JIT runtime path.")]
    private static ScriptCompilationResult CompileWithLibraries(string scriptsRoot, Stream? assemblyOutput, IReadOnlyList<ScriptLibrary> libraries)
    {
        List<string> errors = [];
        var (compilation, trees) = CreateCompilation(scriptsRoot, libraries, ScriptAssemblyName, errors);
        if (compilation is null)
            return new ScriptCompilationResult { Errors = errors };
        var scripts = DiscoverScripts(compilation, trees.Select(tree => compilation.GetSemanticModel(tree)), errors);
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(GenerateComponentSource(scripts.Select(script => script.Class)),
            ParseOptions, path: "GameScripts.g.cs"));
        using MemoryStream peStream = new();
        EmitResult emit = compilation.Emit(peStream);
        errors.AddRange(emit.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => diagnostic.ToString()));
        if (!emit.Success || errors.Count > 0)
            return new ScriptCompilationResult { Errors = errors };

        ScriptLoadContext loadContext = new(libraries);
        try
        {
            peStream.Position = 0;
            Assembly assembly = loadContext.LoadFromStream(peStream);
            var registrations = ScriptingModule.GetGeneratedScripts(assembly);
            if (registrations.Count != scripts.Count)
                throw new InvalidOperationException("The generated script catalog did not register all compiled scripts.");
            if (assemblyOutput is not null)
            {
                peStream.Position = 0;
                peStream.CopyTo(assemblyOutput);
                assemblyOutput.Position = 0;
            }
            return new ScriptCompilationResult
            {
                Success = true,
                Errors = emit.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning).Select(diagnostic => diagnostic.ToString()).ToArray(),
                LoadContext = loadContext,
                Scripts = registrations,
            };
        }
        catch (Exception exception)
        {
            loadContext.Unload();
            return new ScriptCompilationResult { Errors = [$"Failed to load compiled script assembly: {exception.Message}"] };
        }
    }

    public static string InspectorCategory(Type type) =>
        type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true)?.Name ?? string.Empty;

    public static int InspectorCategoryOrder(Type type) =>
        type.GetCustomAttribute<InspectorCategoryAttribute>(inherit: true)?.Order ?? 0;

    private static (CSharpCompilation? Compilation, SyntaxTree[] Trees) CreateCompilation(string scriptsRoot,
        IReadOnlyList<ScriptLibrary> libraries, string assemblyName, List<string> errors)
    {
        if (!Directory.Exists(scriptsRoot))
            return (null, []);
        scriptsRoot = Path.GetFullPath(scriptsRoot);
        List<SyntaxTree> trees = [];
        foreach (string file in ProjectFiles.EnumerateFiles(scriptsRoot).Where(file => Path.GetExtension(file).Equals(".cs", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(file).EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), ParseOptions, path: file));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{file}: {exception.Message}");
            }
        }
        var references = References.Value.ToList();
        var referenceNames = references.ToDictionary(reference => AssemblyName.GetAssemblyName(reference.FilePath!).Name!, StringComparer.OrdinalIgnoreCase);
        foreach (ScriptLibrary library in libraries)
        {
            if (library.AssemblyName is not { } name)
                continue;
            if (name.Equals(assemblyName, StringComparison.OrdinalIgnoreCase) || name.Equals(ScriptAssemblyName, StringComparison.OrdinalIgnoreCase))
                errors.Add($"Project DLL '{library.Path}' has the same assembly name '{name}' as the compiled game scripts.");
            else if (referenceNames.TryGetValue(name, out var existing))
                errors.Add($"Project DLL '{library.Path}' conflicts with script reference '{existing.FilePath}' (assembly name '{name}').");
            else
                references.Add(MetadataReference.CreateFromFile(library.Path));
        }
        var compilation = CSharpCompilation.Create(assemblyName,
            trees.Append(CSharpSyntaxTree.ParseText(GenerateGlobalUsings(), ParseOptions, "GameUsings.g.cs")), references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release,
                allowUnsafe: true, deterministic: true, nullableContextOptions: NullableContextOptions.Enable));
        return (compilation, trees.ToArray());
    }

    private static List<(ScriptClass Class, INamedTypeSymbol Symbol)> DiscoverScripts(CSharpCompilation compilation,
        IEnumerable<SemanticModel> models, List<string> errors, bool validateRollbackFields = false)
    {
        INamedTypeSymbol? behaviour = compilation.GetTypeByMetadataName(typeof(ScriptBehaviour).FullName!);
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var keys = new Dictionary<string, INamedTypeSymbol>(StringComparer.OrdinalIgnoreCase);
        List<(ScriptClass Class, INamedTypeSymbol Symbol)> scripts = [];
        var builtIns = new ComponentRegistry();
        builtIns.RegisterBuiltIns();
        foreach (SemanticModel model in models)
        foreach (ClassDeclarationSyntax declaration in model.SyntaxTree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol script || !seen.Add(script) || script.IsAbstract || script.IsStatic
                || !IsVisibleClosedClass(script) || !DerivesFrom(script, behaviour))
                continue;
            if (!script.InstanceConstructors.Any(ctor => ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length == 0))
            {
                errors.Add(At(declaration, $"Script class '{script}' must have a public parameterless constructor."));
                continue;
            }
            if (keys.TryGetValue(script.Name, out var first))
                errors.Add(At(declaration, $"Duplicate script component key '{script.Name}' for '{first}' and '{script}'. Script keys are case-insensitive."));
            else if (builtIns.GetRegisteredType(script.Name) is { } builtIn)
                errors.Add(At(declaration, $"Script component key '{script.Name}' for '{script}' conflicts with component '{builtIn.FullName}'."));
            else
            {
                keys.Add(script.Name, script);
                List<ScriptRollbackField> rollbackFields = [];
                for (INamedTypeSymbol? current = script; current is not null && current.ToDisplayString() != "object"; current = current.BaseType)
                    foreach (IFieldSymbol field in current.GetMembers().OfType<IFieldSymbol>())
                    {
                        if (!field.GetAttributes().Any(attribute => attribute.AttributeClass?.ToDisplayString() == "Engine.Scene.RollbackStateAttribute"))
                            continue;
                        bool validField = !field.IsStatic && !field.IsConst && !field.IsReadOnly;
                        if (validateRollbackFields && !IsRollbackFieldType(field.Type, allowString: true, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default)))
                        {
                            errors.Add(At(field, $"Rollback field '{field.ContainingType}.{field.Name}' must be a writable instance field of a value type without references or a string."));
                            continue;
                        }
                        if (!validField)
                        {
                            if (validateRollbackFields)
                                errors.Add(At(field, $"Rollback field '{field.ContainingType}.{field.Name}' must be a writable instance field."));
                            continue;
                        }
                        rollbackFields.Add(new ScriptRollbackField(JsonTypeName(field.ContainingType), field.Name));
                    }
                scripts.Add((new ScriptClass(script.Name, JsonTypeName(script), rollbackFields), script));
            }
        }
        return scripts.OrderBy(script => script.Class.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsVisibleClosedClass(INamedTypeSymbol script) => script.DeclaredAccessibility == Accessibility.Public
        && script.Arity == 0 && !script.IsFileLocal && (script.ContainingType is null || IsVisibleClosedClass(script.ContainingType));

    private static bool DerivesFrom(INamedTypeSymbol script, INamedTypeSymbol? behaviour)
    {
        for (INamedTypeSymbol? current = script.BaseType; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current, behaviour))
                return true;
        return false;
    }

    private static void FindUnsupportedAotOperations(SemanticModel model, List<string> errors)
    {
        foreach (ExpressionSyntax expression in model.SyntaxTree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (expression is InvocationExpressionSyntax or MemberAccessExpressionSyntax or MemberBindingExpressionSyntax or ElementAccessExpressionSyntax or ObjectCreationExpressionSyntax
                && model.GetOperation(expression) is IDynamicInvocationOperation or IDynamicMemberReferenceOperation or IDynamicIndexerAccessOperation or IDynamicObjectCreationOperation)
            {
                if (expression.Parent is not InvocationExpressionSyntax invocation || invocation.Expression != expression)
                    errors.Add(At(expression, "AOTSCRIPT001: C# dynamic dispatch is unavailable in Native AOT. Use a statically typed call."));
                continue;
            }
            if (expression is not (InvocationExpressionSyntax or ObjectCreationExpressionSyntax) || model.GetSymbolInfo(expression).Symbol is not IMethodSymbol method)
                continue;
            string owner = method.ContainingType.ToDisplayString();
            if (owner.StartsWith("System.Reflection.Emit.", StringComparison.Ordinal)
                || (owner is "System.Reflection.Assembly" && method.Name is "Load" or "LoadFile" or "LoadFrom" or "UnsafeLoadFrom")
                || (owner is "System.Runtime.Loader.AssemblyLoadContext" && method.Name is "LoadFromAssemblyPath" or "LoadFromNativeImagePath" or "LoadFromStream" or "LoadFromAssemblyName"))
                errors.Add(At(expression, $"AOTSCRIPT001: '{method}' cannot load or generate managed code in Native AOT. Reference compatible DLLs at build time; use static code."));
        }
    }

    private static bool IsRollbackFieldType(ITypeSymbol type, bool allowString, HashSet<ITypeSymbol> visiting)
    {
        if (type.SpecialType == SpecialType.System_String)
            return allowString;
        if (type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Byte or SpecialType.System_SByte
            or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Char or SpecialType.System_Single
            or SpecialType.System_Double or SpecialType.System_Decimal || type.ToDisplayString() is "System.IntPtr" or "System.UIntPtr")
            return true;
        if (type is not INamedTypeSymbol { IsValueType: true } named || !visiting.Add(type))
            return false;
        bool valid = named.GetMembers().OfType<IFieldSymbol>().Where(field => !field.IsStatic)
            .All(field => IsRollbackFieldType(field.Type, allowString: false, visiting));
        visiting.Remove(type);
        return valid;
    }

    private static string At(ISymbol symbol, string message)
    {
        Location? location = symbol.Locations.FirstOrDefault(candidate => candidate.IsInSource);
        if (location is null)
            return message;
        var span = location.GetMappedLineSpan();
        return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {message}";
    }

    private static string At(SyntaxNode node, string message)
    {
        var span = node.GetLocation().GetMappedLineSpan();
        return $"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): {message}";
    }

    public static string GenerateComponentSource(IEnumerable<ScriptClass> scripts)
    {
        StringBuilder source = new("namespace EngineGenerated;\n");
        StringBuilder registrations = new();
        StringBuilder rollbackRegistrations = new();
        foreach (ScriptClass script in scripts)
        {
            string component = $"{script.Key}Component";
            string key = SymbolDisplay.FormatLiteral(script.Key, quote: true);
            source.AppendLine($"public sealed class {component} : global::Engine.Scene.Script")
                .AppendLine("{").AppendLine($"    public {component}() => Script = {key};").AppendLine("}");
            registrations.AppendLine($"            global::Engine.Scripting.ScriptingModule.CreateRegistration<{component}, {script.TypeName}>({key}, static () => new {component}(), static () => new {script.TypeName}()),");
            string fields = string.Join(", ", (script.RollbackFields ?? []).Select(field =>
                $"global::Engine.Scene.ScriptHost.CreateRollbackField(typeof({field.DeclaringTypeName}), {SymbolDisplay.FormatLiteral(field.Name, quote: true)})"));
            rollbackRegistrations.AppendLine($"            [typeof({script.TypeName})] = new global::System.Reflection.FieldInfo[] {{ {fields} }},");
        }
        source.AppendLine("internal static class GameScriptCatalog")
            .AppendLine("{").AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]")
            .AppendLine("    internal static void Register()")
            .AppendLine("    {")
            .AppendLine("        global::Engine.Scripting.ScriptingModule.RegisterGeneratedScripts(typeof(GameScriptCatalog).Assembly,")
            .AppendLine("            [").Append(registrations).AppendLine("            ]);")
            .AppendLine("        global::Engine.Scene.ScriptHost.RegisterGeneratedRollbackFields(typeof(GameScriptCatalog).Assembly,")
            .AppendLine("            new global::System.Collections.Generic.Dictionary<global::System.Type, global::System.Reflection.FieldInfo[]>")
            .AppendLine("            {").Append(rollbackRegistrations).AppendLine("            });")
            .AppendLine("    }").AppendLine("}");
        return source.ToString();
    }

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
    private static IReadOnlyList<PortableExecutableReference> BuildReferences()
    {
        Dictionary<string, PortableExecutableReference> references = new(StringComparer.OrdinalIgnoreCase);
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
            typeof(Engine.Assets.AssetCatalog).Assembly,
            typeof(ScriptingModule).Assembly,
        })
        {
            if (!string.IsNullOrEmpty(assembly.Location) && assembly.GetName().Name is { } name)
                references.TryAdd(name, MetadataReference.CreateFromFile(assembly.Location));
        }
        string runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty;
        if (runtimeDirectory.Length > 0)
        {
            foreach (string file in Directory.EnumerateFiles(runtimeDirectory, "*.dll"))
            {
                if (HasManagedMetadata(file) && AssemblyName.GetAssemblyName(file).Name is { } name && !references.ContainsKey(name))
                    references.Add(name, MetadataReference.CreateFromFile(file));
            }
        }
        return references.Values.ToArray();
    }
}
