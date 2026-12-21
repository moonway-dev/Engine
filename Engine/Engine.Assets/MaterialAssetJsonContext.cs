using System.Text.Json.Serialization;
using Engine.Mathematics;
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
[JsonSerializable(typeof(MaterialProperties))]
[JsonSerializable(typeof(TextureChannel?))]
[JsonSerializable(typeof(Vector2?))]
[JsonSerializable(typeof(Vector3?))]
[JsonSerializable(typeof(float?))]
[JsonSerializable(typeof(bool?))]
[JsonSerializable(typeof(AssetReference?))]
[JsonSerializable(typeof(object))]
internal partial class MaterialAssetJsonContext : JsonSerializerContext
{
}
