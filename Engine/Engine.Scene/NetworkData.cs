using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Scene;

public static class NetworkData
{
    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        MaxDepth = 16,
        NumberHandling = JsonNumberHandling.Strict,
    };

    private sealed record Envelope<T>(string Type, T Value);

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(new Envelope<T>(typeof(T).FullName ?? typeof(T).Name, value), Options);

    public static bool TryDeserialize<T>(ReadOnlyMemory<byte> data, out T value)
    {
        value = default!;
        if (data.IsEmpty || data.Length > NetworkIdentity.MaxPresentationStateBytes) return false;
        try
        {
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
