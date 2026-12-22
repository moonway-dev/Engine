using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Engine.Scripting;

public sealed record ScriptLibrary(string Path, string? AssemblyName);

public sealed class ScriptLoadContext : AssemblyLoadContext
{
    private readonly Dictionary<string, string> _managed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _native = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsPackaged { get; }

    public ScriptLoadContext(IEnumerable<string>? libraries = null)
        : this(ClassifyLibraries(libraries ?? []), isPackaged: true)
    {
    }

    internal ScriptLoadContext(IReadOnlyList<ScriptLibrary> libraries, bool isPackaged = false)
        : base($"EngineScripts-{Guid.NewGuid():N}", isCollectible: true)
    {
        IsPackaged = isPackaged;
        foreach (ScriptLibrary library in libraries)
        {
            if (library.AssemblyName is { } name)
                _managed.Add(name, library.Path);
            else
                _native.Add(Path.GetFileNameWithoutExtension(library.Path), library.Path);
        }
    }

    public static IReadOnlyList<ScriptLibrary> ClassifyLibraries(IEnumerable<string> paths)
    {
        List<ScriptLibrary> libraries = [];
        Dictionary<string, string> managed = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> native = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> managedFileNames = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seen = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string path in paths.Select(path => Path.GetFullPath(path)))
        {
            if (!seen.Add(path))
                continue;
            string? name = GetManagedName(path);
            if (name is not null)
            {
                AddUnique(managed, name, path, "managed assembly name");
                AddUnique(managedFileNames, Path.GetFileName(path), path, "managed plug-in file name");
            }
            else
            {
                AddUnique(native, Path.GetFileNameWithoutExtension(path), path, "native library name");
            }
            libraries.Add(new ScriptLibrary(path, name));
        }
        return libraries;
    }

    private static void AddUnique(Dictionary<string, string> names, string name, string path, string kind)
    {
        if (names.TryGetValue(name, out string? earlier))
            throw new InvalidOperationException($"Conflicting project DLLs for {kind} '{name}': '{earlier}' and '{path}'.");
        names.Add(name, path);
    }

    public static string? GetManagedName(string path)
    {
        try
        {
            return AssemblyName.GetAssemblyName(path).Name;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The stream loader is used only for dynamically loaded managed plug-ins; Native AOT leaves dependency resolution to the default context.")]
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return null;
        if (assemblyName.Name is not string name || !_managed.TryGetValue(name, out string? path))
            return null;
        using Stream stream = File.OpenRead(path);
        return LoadFromStream(stream);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        string name = Path.GetFileNameWithoutExtension(unmanagedDllName);
        return _native.TryGetValue(name, out string? path) ? LoadUnmanagedDllFromPath(path) : 0;
    }
}
