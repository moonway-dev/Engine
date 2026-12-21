using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;

namespace Engine.Assets;

public sealed class DllPluginSettings
{
    public bool Enabled { get; set; } = true;
    public string[] Platforms { get; set; } = [];

    public static DllPluginSettings Load(string dllPath)
    {
        string metadataPath = dllPath + ".meta";
        if (File.Exists(metadataPath))
        {
            JsonNode? metadata = JsonNode.Parse(File.ReadAllText(metadataPath));
            if (metadata is not JsonObject objectMetadata)
                throw new InvalidDataException("Asset metadata must be a JSON object.");
            if (objectMetadata.TryGetPropertyValue("Plugin", out JsonNode? plugin))
                return plugin?.Deserialize(DllPluginSettingsJsonContext.Default.DllPluginSettings) ?? new();
        }

        return new();
    }

    public void Save(string dllPath)
    {
        string metadataPath = dllPath + ".meta";
        JsonObject metadata = File.Exists(metadataPath)
            ? JsonNode.Parse(File.ReadAllText(metadataPath)) as JsonObject
                ?? throw new InvalidDataException("Asset metadata must be a JSON object.")
            : new JsonObject { ["Version"] = 1, ["Guid"] = Guid.NewGuid().ToString("N") };
        metadata["Plugin"] = JsonSerializer.SerializeToNode(this, DllPluginSettingsJsonContext.Default.DllPluginSettings);
        File.WriteAllText(metadataPath, metadata.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool Matches(string target) => Enabled && (Platforms is null || Platforms.Length == 0 || Platforms.Any(platform => string.Equals(platform, target, StringComparison.OrdinalIgnoreCase)));

    public static string[] Find(string projectRoot, string target, string? excludedDirectory = null) =>
        AssetCatalog.EnumerateProjectFiles(projectRoot, excludedDirectory)
            .Where(path => Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase) && Load(path).Matches(target))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.Unspecified)]
[JsonSerializable(typeof(DllPluginSettings))]
internal partial class DllPluginSettingsJsonContext : JsonSerializerContext
{
}
