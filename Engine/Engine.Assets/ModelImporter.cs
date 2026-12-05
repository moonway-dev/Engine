namespace Engine.Assets;

public static class ModelImporter
{
    public static ModelData LoadModel(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".obj" => ObjModelLoader.LoadModel(path, cancellationToken),
            _ when AssimpModelLoader.Supports(extension) => AssimpModelLoader.LoadModel(path, cancellationToken),
            _ => throw new NotSupportedException($"Model format '{extension}' is not supported."),
        };
    }

    public static bool IsSupportedExtension(string extension) =>
        extension.Equals(".obj", StringComparison.OrdinalIgnoreCase) || AssimpModelLoader.Supports(extension);
}
