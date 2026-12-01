using System.Globalization;
using Engine.Core;
using Engine.Scene;

namespace Engine.Rendering;

public enum PostProcessParameterType
{
    Float,
    Float2,
    Float3,
    Float4,
    Color,
    Int,
    Bool,
}

public sealed record PostProcessParameter(
    string Name,
    PostProcessParameterType Type,
    float[] DefaultValue,
    float Min,
    float Max,
    bool HasRange,
    string? Tooltip)
{
    public int ComponentCount => Type is PostProcessParameterType.Float2 ? 2
        : Type is PostProcessParameterType.Float3 ? 3
        : Type is PostProcessParameterType.Float4 or PostProcessParameterType.Color ? 4
        : 1;
}

public sealed class PostProcessShaderInfo
{
    public const int MaxParameters = 7;
    public const int MaxParameterComponents = MaxParameters * 4;

    private static readonly Dictionary<string, (long Stamp, PostProcessShaderInfo Info)> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static PostProcessShaderInfo Empty { get; } = new([], [], false, false, PostProcessStage.AfterPostProcess, false);

    private PostProcessShaderInfo(
        IReadOnlyList<PostProcessParameter> parameters,
        IReadOnlyList<string> errors,
        bool requiresDepth,
        bool requiresMotion,
        PostProcessStage stage,
        bool hasHeader)
    {
        Parameters = parameters;
        Errors = errors;
        RequiresDepth = requiresDepth;
        RequiresMotion = requiresMotion;
        Stage = stage;
        HasHeader = hasHeader;
    }

    public IReadOnlyList<PostProcessParameter> Parameters { get; }

    public IReadOnlyList<string> Errors { get; }

    public bool RequiresDepth { get; }

    public bool RequiresMotion { get; }

    public PostProcessStage Stage { get; }

    public bool HasHeader { get; }

    public bool IsUsable => HasHeader && Errors.Count == 0;

    public static PostProcessShaderInfo Parse(string text, string? fileName = null)
    {
        List<PostProcessParameter> parameters = [];
        List<string> errors = [];
        bool requiresDepth = false;
        bool requiresMotion = false;
        bool hasHeader = false;
        PostProcessStage stage = PostProcessStage.AfterPostProcess;

        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (!line.StartsWith("//#", StringComparison.Ordinal))
                continue;
            string directive = line[3..].Trim();
            if (directive.Length == 0)
                continue;
            string location = fileName is null ? $"line {index + 1}" : $"{fileName}:{index + 1}";
            if (directive.Equals("postprocess", StringComparison.OrdinalIgnoreCase))
            {
                hasHeader = true;
                continue;
            }
            if (directive.StartsWith("param", StringComparison.OrdinalIgnoreCase) && directive.Length > 5 && char.IsWhiteSpace(directive[5]))
            {
                hasHeader = true;
                ParseParameter(directive[5..].Trim(), location, parameters, errors);
                continue;
            }
            if (directive.StartsWith("require", StringComparison.OrdinalIgnoreCase) && directive.Length > 7 && char.IsWhiteSpace(directive[7]))
            {
                hasHeader = true;
                foreach (string requirement in directive[7..].Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (requirement.Equals("depth", StringComparison.OrdinalIgnoreCase))
                        requiresDepth = true;
                    else if (requirement.Equals("motion", StringComparison.OrdinalIgnoreCase))
                        requiresMotion = true;
                    else if (requirement.Equals("color", StringComparison.OrdinalIgnoreCase))
                        continue;
                    else
                        errors.Add($"{location}: unknown requirement '{requirement}'");
                }
                continue;
            }
            if (directive.StartsWith("stage", StringComparison.OrdinalIgnoreCase) && directive.Length > 5 && char.IsWhiteSpace(directive[5]))
            {
                hasHeader = true;
                string value = directive[5..].Trim();
                if (Enum.TryParse(value, ignoreCase: true, out PostProcessStage parsed))
                    stage = parsed;
                else
                    errors.Add($"{location}: unknown stage '{value}'");
                continue;
            }
            errors.Add($"{location}: unknown directive '{directive}'");
        }

        if (parameters.Count > MaxParameters)
        {
            errors.Add($"at most {MaxParameters} parameters are supported; {parameters.Count} declared");
            parameters.RemoveRange(MaxParameters, parameters.Count - MaxParameters);
        }
        return new PostProcessShaderInfo(parameters, errors, requiresDepth, requiresMotion, stage, hasHeader);
    }

    public static PostProcessShaderInfo Load(string path)
    {
        string fullPath = Path.GetFullPath(path);
        long stamp = 0;
        if (!VirtualFileSystem.Exists(fullPath) && !File.Exists(fullPath))
            return new PostProcessShaderInfo([], [$"shader '{path}' was not found"], false, false, PostProcessStage.AfterPostProcess, true);
        try
        {
            stamp = File.GetLastWriteTimeUtc(fullPath).Ticks;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            stamp = 0;
        }
        if (Cache.TryGetValue(fullPath, out (long Stamp, PostProcessShaderInfo Info) cached) && cached.Stamp == stamp)
            return cached.Info;

        string text;
        using (Stream? stream = VirtualFileSystem.TryOpenRead(fullPath))
        {
            if (stream is not null)
            {
                using StreamReader reader = new(stream);
                text = reader.ReadToEnd();
            }
            else
            {
                text = File.ReadAllText(fullPath);
            }
        }
        PostProcessShaderInfo info = Parse(text, Path.GetFileName(fullPath));
        Cache[fullPath] = (stamp, info);
        return info;
    }

    public static void InvalidateCache() => Cache.Clear();

    private static void ParseParameter(string body, string location, List<PostProcessParameter> parameters, List<string> errors)
    {
        int typeEnd = body.IndexOf(' ');
        string typeName = typeEnd < 0 ? body : body[..typeEnd];
        if (!TryParseType(typeName, out PostProcessParameterType type))
        {
            errors.Add($"{location}: unknown parameter type '{typeName}'");
            return;
        }
        string rest = typeEnd < 0 ? string.Empty : body[(typeEnd + 1)..].Trim();
        int equals = rest.IndexOf('=');
        string name = (equals < 0 ? rest : rest[..equals]).Trim();
        if (name.Length == 0)
        {
            errors.Add($"{location}: parameter name is missing");
            return;
        }
        string tail = equals < 0 ? string.Empty : rest[(equals + 1)..].Trim();

        string? tooltip = null;
        int quoteStart = tail.IndexOf('"');
        if (quoteStart >= 0)
        {
            int quoteEnd = tail.LastIndexOf('"');
            if (quoteEnd > quoteStart)
            {
                tooltip = tail[(quoteStart + 1)..quoteEnd];
                tail = tail[..quoteStart].Trim();
            }
            else
            {
                errors.Add($"{location}: unterminated tooltip for '{name}'");
                tail = tail[..quoteStart].Trim();
            }
        }

        float min = 0f;
        float max = 1f;
        bool hasRange = false;
        int rangeStart = tail.IndexOf('[');
        if (rangeStart >= 0)
        {
            int rangeEnd = tail.IndexOf(']', rangeStart);
            if (rangeEnd < 0)
            {
                errors.Add($"{location}: unterminated range for '{name}'");
                tail = tail[..rangeStart].Trim();
            }
            else
            {
                string range = tail[(rangeStart + 1)..rangeEnd];
                string[] bounds = range.Split(',');
                if (bounds.Length == 2
                    && TryParseFloat(bounds[0], out float parsedMin)
                    && TryParseFloat(bounds[1], out float parsedMax)
                    && parsedMin < parsedMax)
                {
                    min = parsedMin;
                    max = parsedMax;
                    hasRange = true;
                }
                else
                {
                    errors.Add($"{location}: invalid range '[{range}]' for '{name}'");
                }
                tail = tail[..rangeStart].Trim();
            }
        }

        int componentCount = type is PostProcessParameterType.Float2 ? 2
            : type is PostProcessParameterType.Float3 ? 3
            : type is PostProcessParameterType.Float4 or PostProcessParameterType.Color ? 4
            : 1;
        float[] defaultValue = ParseDefault(tail, type, componentCount, name, location, errors);
        parameters.Add(new PostProcessParameter(name, type, defaultValue, min, max, hasRange, tooltip));
    }

    private static float[] ParseDefault(string text, PostProcessParameterType type, int componentCount, string name, string location, List<string> errors)
    {
        float[] result = new float[componentCount];
        if (text.Length == 0)
            return result;
        if (type == PostProcessParameterType.Bool
            && (text.Equals("true", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase)))
        {
            result[0] = text.Equals("true", StringComparison.OrdinalIgnoreCase) ? 1f : 0f;
            return result;
        }
        string body = text;
        if (body.StartsWith('(') && body.EndsWith(')'))
            body = body[1..^1];
        string[] parts = body.Split(',', StringSplitOptions.TrimEntries);
        List<float> parsed = [];
        foreach (string part in parts)
        {
            if (!TryParseFloat(part, out float value))
            {
                errors.Add($"{location}: invalid default value '{part}' for '{name}'");
                return result;
            }
            parsed.Add(value);
        }
        if (parsed.Count == 1)
        {
            for (int index = 0; index < componentCount; index++)
                result[index] = parsed[0];
            return result;
        }
        if (parsed.Count != componentCount)
        {
            errors.Add($"{location}: default for '{name}' needs {componentCount} component(s), got {parsed.Count}");
            for (int index = 0; index < Math.Min(componentCount, parsed.Count); index++)
                result[index] = parsed[index];
            return result;
        }
        for (int index = 0; index < componentCount; index++)
            result[index] = parsed[index];
        return result;
    }

    private static bool TryParseType(string text, out PostProcessParameterType type)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "float": type = PostProcessParameterType.Float; return true;
            case "float2": type = PostProcessParameterType.Float2; return true;
            case "float3": type = PostProcessParameterType.Float3; return true;
            case "float4": type = PostProcessParameterType.Float4; return true;
            case "color": type = PostProcessParameterType.Color; return true;
            case "int": type = PostProcessParameterType.Int; return true;
            case "bool": type = PostProcessParameterType.Bool; return true;
            default: type = PostProcessParameterType.Float; return false;
        }
    }

    private static bool TryParseFloat(string text, out float value) =>
        float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

public static class PostProcessParameterPacking
{
    public static void Pack(PostProcessParameter parameter, ReadOnlySpan<float> values, Span<float> destination)
    {
        destination[..4].Clear();
        int components = Math.Min(parameter.ComponentCount, Math.Min(values.Length, 4));
        for (int index = 0; index < components; index++)
        {
            float value = values[index];
            if (!float.IsFinite(value))
                value = 0f;
            value = parameter.Type switch
            {
                PostProcessParameterType.Int => MathF.Round(value),
                PostProcessParameterType.Bool => value >= 0.5f ? 1f : 0f,
                _ => value,
            };
            if (parameter.HasRange)
                value = Math.Clamp(value, parameter.Min, parameter.Max);
            destination[index] = value;
        }
    }
}
