using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Mathematics;

namespace Engine.Scene;

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(SceneSnapshotDocument))]
internal sealed partial class SceneSnapshotJsonContext : JsonSerializerContext
{
    internal static SceneSnapshotJsonContext Snapshot { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { MathJsonConverterFactory.Instance },
    });
}
