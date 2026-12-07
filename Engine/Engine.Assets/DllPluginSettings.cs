using System.Text.Json;

namespace Engine.Assets;

public sealed class DllPluginSettings
{
    public bool Enabled { get; set; } = true;
    public string[] Platforms { get; set; } = [];

    public static DllPluginSettings Load(string dllPath)
    {
        string path = dllPath + ".plugin.json";
        return File.Exists(path) ? JsonSerializer.Deserialize<DllPluginSettings>(File.ReadAllText(path)) ?? new() : new();
    }

    public void Save(string dllPath) => File.WriteAllText(dllPath + ".plugin.json", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    public bool Matches(string target) => Enabled && (Platforms is null || Platforms.Length == 0 || Platforms.Any(platform => string.Equals(platform, target, StringComparison.OrdinalIgnoreCase)));

    public static string[] Find(string projectRoot, string target, string? excludedDirectory = null) =>
        AssetCatalog.EnumerateProjectFiles(projectRoot, excludedDirectory)
            .Where(path => Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase) && Load(path).Matches(target))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
