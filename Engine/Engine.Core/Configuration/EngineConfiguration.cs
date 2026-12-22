using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Engine.Core;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
internal partial class EngineConfigurationJsonContext : JsonSerializerContext
{
}

public sealed class EngineConfiguration
{
#if ENGINE_NATIVE_AOT
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
#else
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };
#endif

    private static readonly ConcurrentDictionary<Type, JsonTypeInfo> SectionTypeInfos = new();
    private readonly object _lock = new();
    private readonly Dictionary<string, JsonElement> _sections = new(StringComparer.Ordinal);

    public static void RegisterSectionType<T>(JsonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        SectionTypeInfos[typeof(T)] = typeInfo;
    }

    public T GetSection<T>(string key, JsonTypeInfo<T> typeInfo) where T : class, new()
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        lock (_lock)
        {
            if (_sections.TryGetValue(key, out JsonElement element))
            {
                try
                {
                    return JsonSerializer.Deserialize(element, typeInfo) ?? new T();
                }
                catch (JsonException)
                {
                    return new T();
                }
            }
        }
        return new T();
    }

    public T GetSection<T>(string key) where T : class, new()
    {
#if ENGINE_NATIVE_AOT
        if (!SectionTypeInfos.TryGetValue(typeof(T), out JsonTypeInfo? typeInfo))
            throw new InvalidOperationException($"Configuration section type '{typeof(T)}' has no registered JSON metadata for Native AOT.");
        return GetSection(key, (JsonTypeInfo<T>)typeInfo);
#else
        lock (_lock)
        {
            if (_sections.TryGetValue(key, out JsonElement element))
            {
                try
                {
                    return element.Deserialize<T>(JsonOptions) ?? new T();
                }
                catch (JsonException)
                {
                    return new T();
                }
            }
        }
        return new T();
#endif
    }

    public void SetSection<T>(string key, T value, JsonTypeInfo<T> typeInfo) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(typeInfo);
        JsonElement element = JsonSerializer.SerializeToElement(value, typeInfo);
        lock (_lock)
            _sections[key] = element;
    }

    public void SetSection<T>(string key, T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
#if ENGINE_NATIVE_AOT
        if (!SectionTypeInfos.TryGetValue(typeof(T), out JsonTypeInfo? typeInfo))
            throw new InvalidOperationException($"Configuration section type '{typeof(T)}' has no registered JSON metadata for Native AOT.");
        SetSection(key, value, (JsonTypeInfo<T>)typeInfo);
#else
        JsonElement element = JsonSerializer.SerializeToElement(value, JsonOptions);
        lock (_lock)
            _sections[key] = element;
#endif
    }

    public bool HasSection(string key)
    {
        lock (_lock)
            return _sections.ContainsKey(key);
    }

    public bool RemoveSection(string key)
    {
        lock (_lock)
            return _sections.Remove(key);
    }

    public IReadOnlyList<string> GetSectionKeys()
    {
        lock (_lock)
            return [.. _sections.Keys];
    }

    public void Save(string path)
    {
        Dictionary<string, JsonElement> snapshot;
        lock (_lock)
            snapshot = new Dictionary<string, JsonElement>(_sections);
        string serialized = JsonSerializer.Serialize(snapshot, EngineConfigurationJsonContext.Default.DictionaryStringJsonElement);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, serialized);
        File.Move(temporaryPath, path, overwrite: true);
    }

    public bool TryLoad(string path)
    {
        if (!File.Exists(path))
            return false;
        string content;
        try
        {
            content = File.ReadAllText(path);
        }
        catch (IOException)
        {
            return false;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(content);
            Dictionary<string, JsonElement> loaded = [];
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
                loaded[property.Name] = property.Value.Clone();
            lock (_lock)
            {
                _sections.Clear();
                foreach ((string key, JsonElement element) in loaded)
                    _sections[key] = element;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
