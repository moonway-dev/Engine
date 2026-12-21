using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Collections.Concurrent;
using System.Buffers;

namespace Engine.Scene;

public static class NetworkData
{
    private static readonly ConcurrentDictionary<Type, JsonTypeInfo> RegisteredTypes = new();
    public static void RegisterTypeInfo(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        RegisteredTypes[typeInfo.Type] = typeInfo;
    }
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        MaxDepth = 16,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private sealed record Envelope<T>(string Type, T Value);

    public static byte[] Serialize<T>(T value)
    {
        if (!RegisteredTypes.TryGetValue(typeof(T), out JsonTypeInfo? typeInfo))
            return JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(typeof(T).FullName ?? typeof(T).Name, value), Options);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("Type", typeof(T).FullName ?? typeof(T).Name);
            writer.WritePropertyName("Value");
            JsonSerializer.Serialize(writer, value, typeInfo);
            writer.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    public static bool TryDeserialize<T>(ReadOnlyMemory<byte> data, out T value)
    {
        value = default!;
        if (data.IsEmpty || data.Length > NetworkIdentity.MaxPresentationStateBytes) return false;
        try
        {
            if (RegisteredTypes.TryGetValue(typeof(T), out JsonTypeInfo? typeInfo))
            {
                using JsonDocument document = JsonDocument.Parse(data);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Type", out JsonElement type) || type.ValueKind != JsonValueKind.String
                    || type.GetString() != (typeof(T).FullName ?? typeof(T).Name) || !root.TryGetProperty("Value", out JsonElement element)) return false;
                object? resultValue = JsonSerializer.Deserialize(element, typeInfo);
                if (resultValue is not T typed) return false;
                value = typed;
                return true;
            }
            Envelope<T>? result = JsonSerializer.Deserialize<Envelope<T>>(data.Span, Options);
            if (result is null || result.Type != (typeof(T).FullName ?? typeof(T).Name) || result.Value is null) return false;
            value = result.Value;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
