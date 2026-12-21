using System.Text.Json.Serialization;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.Assets;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    IncludeFields = true,
    IgnoreReadOnlyProperties = true,
    PropertyNameCaseInsensitive = true,
    Converters = [typeof(JsonStringEnumConverter<TextureChannel>)])]
[JsonSerializable(typeof(MaterialAsset))]
[JsonSerializable(typeof(AssetReference))]
internal partial class MaterialAssetJsonContext : JsonSerializerContext
{
}
