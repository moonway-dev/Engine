using System.Text.Json.Serialization;
using Engine.Scripting;

namespace Engine.Audio;

[JsonSerializable(typeof(AudioMixer[]))]
internal sealed partial class AudioMixerJsonContext : JsonSerializerContext;
