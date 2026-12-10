using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Engine.Core;
using Engine.RHI;

namespace Engine.Player;

internal sealed class PlayerTemporalPreferences
{
    private readonly string _path;

    public PlayerTemporalPreferences(string projectRoot, string productName)
    {
        string identity = string.IsNullOrWhiteSpace(productName)
            ? Path.GetFullPath(projectRoot) : $"{productName}/{Path.GetFileName(ProjectFilePath.Resolve(projectRoot))}";
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Engine", "PlayerSettings", $"{id}.json");
    }

    public TemporalSettings Load(TemporalSettings fallback)
    {
        try
        {
            if (File.Exists(_path))
            {
                using FileStream stream = File.OpenRead(_path);
                using JsonDocument document = JsonDocument.Parse(stream);
                if (document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("Temporal", out JsonElement settings) && settings.ValueKind == JsonValueKind.Object)
                    return PlayerSettingsApplier.ReadTemporal(document.RootElement);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"Graphics preferences could not be loaded: {exception.Message}");
        }
        return fallback;
    }

    public void Save(TemporalSettings settings)
    {
        string temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            using (FileStream stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
            using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                writer.WriteStartObject("Temporal");
                writer.WriteNumber("Upscaler", (int)settings.Upscaler);
                writer.WriteNumber("Quality", (int)settings.Quality);
                writer.WriteNumber("FrameGeneration", (int)settings.FrameGeneration);
                writer.WriteBoolean("RayReconstruction", settings.RayReconstruction);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Graphics preferences could not be saved: {exception.Message}");
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
