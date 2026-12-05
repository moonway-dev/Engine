using System.Security.Cryptography;
using System.Text;
using Engine.Core;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.Assets;

public static class ModelMaterialImporter
{
    public const string ImportFolderName = "Imported";

    public static IReadOnlyList<AssetReference> Import(
        string modelPath,
        ModelData model,
        string projectRoot,
        MaterialAssetStore materials,
        Action<string>? diagnostic = null)
    {
        if (model.Materials.Length == 0 || !model.HasEmbeddedTextures && !model.HasExternalTextures)
            return [];
        if (string.IsNullOrWhiteSpace(projectRoot) || VirtualFileSystem.IsMounted)
            return [];
        string stem = SanitizeIdentifier(Path.GetFileNameWithoutExtension(modelPath));
        string folder = Path.Combine(projectRoot, ImportFolderName, stem);
        string relativeFolder = ImportFolderName + "/" + stem;
        Directory.CreateDirectory(folder);
        TextureResolver resolver = new(projectRoot, materials.Catalog);
        Dictionary<string, AssetReference> textures = new(StringComparer.Ordinal);
        HashSet<string> usedNames = new(StringComparer.OrdinalIgnoreCase);
        HashSet<int> used = [.. model.Parts.Select(part => part.MaterialIndex).Where(index => index >= 0)];
        AssetReference[] result = new AssetReference[model.Materials.Length];
        for (int index = 0; index < model.Materials.Length; index++)
        {
            if (!used.Contains(index))
                continue;
            ModelMaterial material = model.Materials[index];
            string materialName = UniqueName(SanitizeIdentifier(material.Name), index, usedNames);
            AssetReference albedo = default;
            AssetReference normal = default;
            AssetReference emission = default;
            foreach (ModelMaterialTexture texture in material.Textures)
            {
                AssetReference reference = MaterializeTexture(
                    modelPath, stem, materialName, texture, folder, relativeFolder, materials, resolver, textures, diagnostic);
                if (reference.IsEmpty)
                    continue;
                switch (texture.Semantic)
                {
                    case ModelTextureSemantic.Albedo:
                        albedo = reference;
                        break;
                    case ModelTextureSemantic.Normal:
                        normal = reference;
                        break;
                    case ModelTextureSemantic.Emission:
                        emission = reference;
                        break;
                }
            }
            string materialPath = Path.Combine(folder, materialName + ".mat");
            try
            {
                result[index] = File.Exists(materialPath)
                    ? materials.Catalog.GetReference(materialPath)
                    : materials.Create(materialPath, BuildAsset(material, albedo, normal, emission));
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                diagnostic?.Invoke($"Material '{relativeFolder}/{materialName}.mat': {exception.Message}");
            }
        }
        return result;
    }

    private static MaterialAsset BuildAsset(ModelMaterial material, AssetReference albedo, AssetReference normal, AssetReference emission)
    {
        MaterialAsset asset = new();
        asset.SetOverride(nameof(MaterialProperties.AlbedoColor), material.BaseColor);
        asset.SetOverride(nameof(MaterialProperties.Metallic), material.Metallic);
        asset.SetOverride(nameof(MaterialProperties.Roughness), material.Roughness);
        asset.SetOverride(nameof(MaterialProperties.Opacity), material.Opacity);
        asset.SetOverride(nameof(MaterialProperties.Transparent), material.Opacity < 1f);
        asset.SetOverride(nameof(MaterialProperties.LegacyEmission), false);
        asset.SetOverride(nameof(MaterialProperties.EmissionColor), material.EmissionColor);
        bool emits = !emission.IsEmpty || material.EmissionColor.X > 0f || material.EmissionColor.Y > 0f || material.EmissionColor.Z > 0f;
        asset.SetOverride(nameof(MaterialProperties.EmissiveIntensity), emits ? 1f : 0f);
        if (!albedo.IsEmpty)
            asset.SetOverride(nameof(MaterialProperties.AlbedoTexture), albedo);
        if (!normal.IsEmpty)
            asset.SetOverride(nameof(MaterialProperties.NormalTexture), normal);
        if (!emission.IsEmpty)
            asset.SetOverride(nameof(MaterialProperties.EmissionTexture), emission);
        return asset;
    }

    private static AssetReference MaterializeTexture(
        string modelPath,
        string stem,
        string materialName,
        ModelMaterialTexture texture,
        string folder,
        string relativeFolder,
        MaterialAssetStore materials,
        TextureResolver resolver,
        Dictionary<string, AssetReference> cache,
        Action<string>? diagnostic)
    {
        if (texture.Source.Data is { Length: > 0 } data)
        {
            string hash = Convert.ToHexString(SHA256.HashData(data));
            if (cache.TryGetValue(hash, out AssetReference existing))
                return existing;
            string fileName = $"{stem}_{materialName}_{texture.Semantic.ToString().ToLowerInvariant()}{texture.Source.SuggestedExtension}";
            string target = Path.Combine(folder, fileName);
            try
            {
                File.WriteAllBytes(target, data);
                AssetReference reference = materials.Catalog.GetReference(target);
                cache[hash] = reference;
                return reference;
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                diagnostic?.Invoke($"Texture '{relativeFolder}/{fileName}': {exception.Message}");
                return default;
            }
        }
        string external = texture.Source.Path ?? string.Empty;
        if (external.Length == 0)
            return default;
        try
        {
            string? resolved = resolver.Resolve(modelPath, external);
            if (resolved is null)
                return default;
            if (IsInside(materials.Catalog.RootDirectory, resolved))
                return materials.Catalog.GetReference(resolved);
            string copyName = $"{stem}_{materialName}_{texture.Semantic.ToString().ToLowerInvariant()}{Path.GetExtension(resolved)}";
            string copyTarget = Path.Combine(folder, copyName);
            if (!File.Exists(copyTarget))
                File.Copy(resolved, copyTarget);
            return materials.Catalog.GetReference(copyTarget);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            diagnostic?.Invoke($"Texture '{external}': {exception.Message}");
            return default;
        }
    }

    private static bool IsInside(string root, string path)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return path.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static string UniqueName(string name, int index, HashSet<string> used)
    {
        string candidate = string.IsNullOrEmpty(name) ? $"Material_{index}" : name;
        if (used.Add(candidate))
            return candidate;
        int suffix = 2;
        while (!used.Add(candidate + "_" + suffix))
            suffix++;
        return candidate + "_" + suffix;
    }

    private sealed class TextureResolver
    {
        private readonly string _projectRoot;
        private readonly AssetCatalog _catalog;
        private Dictionary<string, string>? _byName;

        public TextureResolver(string projectRoot, AssetCatalog catalog)
        {
            _projectRoot = projectRoot;
            _catalog = catalog;
        }

        public string? Resolve(string modelPath, string path)
        {
            string external = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(external))
                return File.Exists(external) ? Path.GetFullPath(external) : null;
            string modelDirectory = Path.GetDirectoryName(Path.GetFullPath(modelPath)) ?? string.Empty;
            string[] candidates =
            [
                Path.Combine(modelDirectory, external),
                Path.Combine(modelDirectory, "..", external),
                Path.Combine(_projectRoot, external),
            ];
            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            string fileName = Path.GetFileName(external);
            if (fileName.Length == 0)
                return null;
            _byName ??= BuildIndex();
            return _byName.TryGetValue(fileName, out string? found) ? found : null;
        }

        private Dictionary<string, string> BuildIndex()
        {
            Dictionary<string, string> index = new(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string file in AssetCatalog.EnumerateProjectFiles(_catalog.RootDirectory, null))
                {
                    string name = Path.GetFileName(file);
                    if (!index.ContainsKey(name))
                        index[name] = file;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            return index;
        }
    }

    private static string SanitizeIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        StringBuilder builder = new(value.Length);
        foreach (char character in value)
            builder.Append(char.IsLetterOrDigit(character) || character is '_' or '-' ? character : '_');
        return builder.ToString();
    }
}
