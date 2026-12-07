using System.Reflection;
using System.Runtime.Loader;

namespace Engine.Scripting;

public sealed class ScriptLoadContext : AssemblyLoadContext
{
    private readonly Dictionary<string, string> _managed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _native = new(StringComparer.OrdinalIgnoreCase);

    public ScriptLoadContext(IEnumerable<string>? libraries = null)
        : base($"EngineScripts-{Guid.NewGuid():N}", isCollectible: true)
    {
        foreach (string path in libraries ?? [])
        {
            string? name = GetManagedName(path);
            if (name is null)
                _native.Add(Path.GetFileNameWithoutExtension(path), path);
            else if (!_managed.TryAdd(name, path))
                throw new InvalidOperationException($"Multiple project DLLs have the assembly name '{name}'.");
        }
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

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is not string name || !_managed.TryGetValue(name, out string? path))
            return null;
        var shared = Default.Assemblies.FirstOrDefault(assembly => AssemblyName.ReferenceMatchesDefinition(assembly.GetName(), assemblyName));
        if (shared is not null)
            return shared;
        using Stream stream = File.OpenRead(path);
        return LoadFromStream(stream);
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        string name = Path.GetFileNameWithoutExtension(unmanagedDllName);
        return _native.TryGetValue(name, out string? path) ? LoadUnmanagedDllFromPath(path) : 0;
    }
}
