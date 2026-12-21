using System.Text.Json.Serialization;
using System.Text.Json;
using Engine.Mathematics;

namespace Engine.Scene;

[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Vector3))]
[JsonSerializable(typeof(Quaternion))]
internal sealed partial class PrefabJsonContext : JsonSerializerContext
{
    internal static PrefabJsonContext Instance { get; } = new(new JsonSerializerOptions(SceneSnapshotJsonContext.Snapshot.Options));
}
