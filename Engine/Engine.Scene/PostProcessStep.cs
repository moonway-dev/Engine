using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Scene;

public enum PostProcessStage
{
    AfterPostProcess,
    AfterUI,
}

[JsonConverter(typeof(PostProcessStepConverter))]
public sealed class PostProcessStep
{
    public bool Enabled { get; set; } = true;

    public string Shader { get; set; } = string.Empty;

    public PostProcessStage Stage { get; set; } = PostProcessStage.AfterPostProcess;

    public int Order { get; set; }

    public ShaderParameterValues Values { get; set; } = new();

    public PostProcessStep Clone() => new()
    {
        Enabled = Enabled,
        Shader = Shader,
        Stage = Stage,
        Order = Order,
        Values = Values.Clone(),
    };
}

public sealed class PostProcessStepConverter : JsonConverter<PostProcessStep>
{
    public override PostProcessStep Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        PostProcessStep step = new();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return step;
        }
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                break;
            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;
            string name = reader.GetString() ?? string.Empty;
            if (!reader.Read())
                break;
            if (name.Equals(nameof(PostProcessStep.Shader), StringComparison.OrdinalIgnoreCase))
            {
                step.Shader = reader.TokenType == JsonTokenType.String ? reader.GetString() ?? string.Empty : string.Empty;
            }
            else if (name.Equals(nameof(PostProcessStep.Enabled), StringComparison.OrdinalIgnoreCase))
            {
                if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
                    step.Enabled = reader.GetBoolean();
            }
            else if (name.Equals(nameof(PostProcessStep.Stage), StringComparison.OrdinalIgnoreCase))
            {
                if (reader.TokenType is JsonTokenType.String or JsonTokenType.Number)
                {
                    string text = reader.TokenType == JsonTokenType.String ? reader.GetString() ?? string.Empty : string.Empty;
                    if (Enum.TryParse(text, ignoreCase: true, out PostProcessStage stage))
                        step.Stage = stage;
                }
            }
            else if (name.Equals(nameof(PostProcessStep.Order), StringComparison.OrdinalIgnoreCase))
            {
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int order))
                    step.Order = order;
            }
            else if (name.Equals(nameof(PostProcessStep.Values), StringComparison.OrdinalIgnoreCase))
            {
                step.Values = JsonSerializer.Deserialize(ref reader, SceneSnapshotJsonContext.Snapshot.ShaderParameterValues) ?? new ShaderParameterValues();
            }
            else
            {
                reader.Skip();
            }
        }
        return step;
    }

    public override void Write(Utf8JsonWriter writer, PostProcessStep value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean(nameof(PostProcessStep.Enabled), value.Enabled);
        writer.WriteString(nameof(PostProcessStep.Shader), value.Shader);
        writer.WriteString(nameof(PostProcessStep.Stage), value.Stage.ToString());
        writer.WriteNumber(nameof(PostProcessStep.Order), value.Order);
        if (value.Values.Values.Count > 0)
        {
            writer.WritePropertyName(nameof(PostProcessStep.Values));
            JsonSerializer.Serialize(writer, value.Values, SceneSnapshotJsonContext.Snapshot.ShaderParameterValues);
        }
        writer.WriteEndObject();
    }
}