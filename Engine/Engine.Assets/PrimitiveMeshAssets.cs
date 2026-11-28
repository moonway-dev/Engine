using Engine.Core;

namespace Engine.Assets;

public static class PrimitiveMeshAssets
{
    public static string ProjectPath(string key) => $"Models/Primitives/{key}.obj";

    internal static string ResolveAlias(string projectRoot, string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !key.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            return key;
        string path = ProjectPath(key.ToLowerInvariant());
        return VirtualFileSystem.Exists(Path.Combine(projectRoot, path)) ? path : key;
    }
}
