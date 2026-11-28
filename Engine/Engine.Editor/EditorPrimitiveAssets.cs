using Engine.Assets;
using Engine.Scene;

namespace Engine.Editor;

internal static class EditorPrimitiveAssets
{
    internal static string Ensure(AssetCatalog catalog, string key, out bool installed)
    {
        string relativePath = PrimitiveMeshAssets.ProjectPath(key);
        string path = catalog.ResolvePath(new AssetReference(relativePath));
        installed = !File.Exists(path);
        if (installed)
        {
            using Stream source = typeof(EditorPrimitiveAssets).Assembly.GetManifestResourceStream($"Engine.Editor.Assets.Primitives.{key}.obj")
                ?? throw new FileNotFoundException($"Primitive template '{key}' was not found.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using FileStream destination = File.Open(path, FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(destination);
        }
        catalog.GetReference(path);
        return relativePath;
    }
}
