using System.Text.Json.Serialization;
using System.Text.Json;
using Engine.Animation;
using Engine.Mathematics;
namespace Engine.Assets;
[JsonSourceGenerationOptions(IncludeFields = true, IgnoreReadOnlyProperties = true, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AnimationClipAsset))]
[JsonSerializable(typeof(AnimationTrackAsset))]
[JsonSerializable(typeof(AnimationCurveAsset))]
[JsonSerializable(typeof(AnimationLibraryAsset))]
[JsonSerializable(typeof(AnimationClipEntry))]
[JsonSerializable(typeof(AnimationLibraryLayer))]
[JsonSerializable(typeof(AnimationGraph))]
[JsonSerializable(typeof(AnimationGraphNode))]
[JsonSerializable(typeof(AnimationGraphPoint))]
[JsonSerializable(typeof(AnimationGraphTransition))]
[JsonSerializable(typeof(AnimationEvent))]
[JsonSerializable(typeof(Vector3))]
[JsonSerializable(typeof(Quaternion))]
[JsonSerializable(typeof(KeyInterpolation))]
[JsonSerializable(typeof(AnimationLayerBlendMode))]
[JsonSerializable(typeof(AnimationGraphNodeType))]
internal sealed partial class AnimationAssetJsonContext : JsonSerializerContext
{
    internal static AnimationAssetJsonContext Clip { get; } = new(new JsonSerializerOptions(global::Engine.Assets.AnimationClipAsset.JsonOptions));
    internal static AnimationAssetJsonContext Library { get; } = new(new JsonSerializerOptions(global::Engine.Assets.AnimationLibraryAsset.JsonOptions));
}
