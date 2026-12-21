using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Mathematics;

namespace Engine.Scene;

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(SceneSnapshotDocument))]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(Guid?))]
[JsonSerializable(typeof(Guid?[]))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(byte))]
[JsonSerializable(typeof(sbyte))]
[JsonSerializable(typeof(short))]
[JsonSerializable(typeof(ushort))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(ulong))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(decimal))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(Vector2))]
[JsonSerializable(typeof(Vector3))]
[JsonSerializable(typeof(Vector4))]
[JsonSerializable(typeof(Quaternion))]
[JsonSerializable(typeof(Color))]
[JsonSerializable(typeof(EntityReference))]
[JsonSerializable(typeof(ComponentReference))]
[JsonSerializable(typeof(AssetReference))]
[JsonSerializable(typeof(EntityReference?[]))]
[JsonSerializable(typeof(ComponentReference?[]))]
[JsonSerializable(typeof(List<EntityReference>))]
[JsonSerializable(typeof(List<ComponentReference>))]
[JsonSerializable(typeof(List<AssetReference>))]
[JsonSerializable(typeof(List<InstanceGroupInstance>))]
[JsonSerializable(typeof(PostProcessStep))]
[JsonSerializable(typeof(List<PostProcessStep>))]
[JsonSerializable(typeof(ShaderParameterValues))]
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
