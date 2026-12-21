using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Buffers;

namespace Engine.Scene;

public static class NetworkData
{
    private const int MaxDepth = 16;
    private static readonly ConcurrentDictionary<Type, JsonTypeInfo> RegisteredTypes = new();
    public static void RegisterTypeInfo(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        RegisteredTypes[typeInfo.Type] = typeInfo;
    }
    private static readonly JsonSerializerOptions? ReflectionOptions = JsonSerializer.IsReflectionEnabledByDefault ? CreateReflectionOptions() : null;

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only used when JSON reflection is enabled.")]
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only used when JSON reflection is enabled.")]
    private static JsonSerializerOptions CreateReflectionOptions() => new()
    {
        IncludeFields = true,
        MaxDepth = MaxDepth,
        NumberHandling = JsonNumberHandling.Strict,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private sealed record Envelope<T>(string Type, T Value);

    public static byte[] Serialize<T>(T value)
    {
        if (!RegisteredTypes.TryGetValue(typeof(T), out JsonTypeInfo? typeInfo))
        {
            if (ReflectionOptions is not { } options)
                throw new NotSupportedException($"Network JSON metadata is missing for '{typeof(T)}'. Register its generated JsonTypeInfo with NetworkData.RegisterTypeInfo.");
            return JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(typeof(T).FullName ?? typeof(T).Name, value), options.GetTypeInfo(typeof(Envelope<T>)));
        }
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = MaxDepth }))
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
                using JsonDocument document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = MaxDepth });
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Type", out JsonElement type) || type.ValueKind != JsonValueKind.String
                    || type.GetString() != (typeof(T).FullName ?? typeof(T).Name) || !root.TryGetProperty("Value", out JsonElement element)) return false;
                object? resultValue = JsonSerializer.Deserialize(element, typeInfo);
                if (resultValue is not T typed) return false;
                value = typed;
                return true;
            }
            if (ReflectionOptions is not { } options) return false;
            var result = (Envelope<T>?)JsonSerializer.Deserialize(data.Span, options.GetTypeInfo(typeof(Envelope<T>)));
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
