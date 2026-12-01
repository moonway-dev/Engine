using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Scene;

[JsonConverter(typeof(ShaderParameterValuesConverter))]
public sealed class ShaderParameterValues
{
    public Dictionary<string, float[]> Values { get; } = new(StringComparer.Ordinal);

    public float[] Get(string name, ReadOnlySpan<float> fallback) =>
        Values.TryGetValue(name, out float[]? values) && values.Length == fallback.Length ? values : fallback.ToArray();

    public float[] Get(string name) => Values.TryGetValue(name, out float[]? values) ? values : [];

    public bool TryGet(string name, out float[] values) => Values.TryGetValue(name, out values!);

    public void Set(string name, ReadOnlySpan<float> values)
    {
        if (values.Length == 0)
        {
            Values.Remove(name);
            return;
        }
        Values[name] = values.ToArray();
    }

    public float GetComponent(string name, int index, float fallback) =>
        Values.TryGetValue(name, out float[]? values) && index >= 0 && index < values.Length ? values[index] : fallback;

    public void Clear() => Values.Clear();

    public ShaderParameterValues Clone()
    {
        ShaderParameterValues clone = new();
        foreach ((string name, float[] values) in Values)
            clone.Values[name] = [.. values];
        return clone;
    }
}

public sealed class ShaderParameterValuesConverter : JsonConverter<ShaderParameterValues>
{
    public override ShaderParameterValues Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ShaderParameterValues values = new();
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return values;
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
            switch (reader.TokenType)
            {
                case JsonTokenType.Number:
                    values.Set(name, [reader.GetSingle()]);
                    break;
                case JsonTokenType.StartArray:
                    List<float> components = [];
                    while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    {
                        if (reader.TokenType == JsonTokenType.Number)
                            components.Add(reader.GetSingle());
                    }
                    values.Set(name, components.ToArray());
                    break;
                case JsonTokenType.Null:
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
        return values;
    }

    public override void Write(Utf8JsonWriter writer, ShaderParameterValues value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach ((string name, float[] components) in value.Values)
        {
            if (components.Length == 1)
            {
                writer.WriteNumber(name, components[0]);
                continue;
            }
            writer.WriteStartArray(name);
            foreach (float component in components)
                writer.WriteNumberValue(component);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }
}