using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Engine.Mathematics;

namespace Engine.Rendering;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(List<MeshPart>))]
internal sealed partial class MeshPartJsonContext : JsonSerializerContext
{
    internal static MeshPartJsonContext Instance { get; } = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { MathJsonConverterFactory.Instance, new JsonStringEnumConverter<TextureChannel>() },
    });

    internal static JsonTypeInfo Parts => Instance.GetTypeInfo(typeof(List<MeshPart>))!;
}
