using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.RHI;

namespace Engine.Shaders;

internal sealed class SlangParameterBinding
{
    public string Name { get; set; } = string.Empty;

    public ShaderRegisterClass Class { get; set; }

    public uint Index { get; set; }

    public bool HasSampler { get; set; }

    public uint SamplerIndex { get; set; }

    public uint ElementStride { get; set; }
}

internal sealed class SlangVertexInput
{
    public string Semantic { get; set; } = string.Empty;

    public uint SemanticIndex { get; set; }

    public uint Location { get; set; }
}

internal sealed class SlangReflectionData
{
    public List<SlangParameterBinding> Parameters { get; set; } = [];

    public List<SlangVertexInput> Inputs { get; set; } = [];

    public static SlangReflectionData Parse(string json, ShaderStage stage)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        SlangReflectionData data = new();
        if (root.TryGetProperty("parameters", out JsonElement parameters))
        {
            foreach (JsonElement parameter in parameters.EnumerateArray())
            {
                SlangParameterBinding? binding = ParseParameter(parameter);
                if (binding is not null)
                    data.Parameters.Add(binding);
            }
        }
        if (stage == ShaderStage.Vertex && root.TryGetProperty("entryPoints", out JsonElement entryPoints))
        {
            JsonElement? selected = SelectEntryPoint(entryPoints, stage);
            if (selected is { } entry && entry.TryGetProperty("parameters", out JsonElement inputs) && inputs.GetArrayLength() > 0)
                data.ReadInputs(inputs[0]);
        }
        return data;
    }

    private static JsonElement? SelectEntryPoint(JsonElement entryPoints, ShaderStage stage)
    {
        string name = StageName(stage);
        JsonElement? first = null;
        foreach (JsonElement entry in entryPoints.EnumerateArray())
        {
            first ??= entry;
            if (entry.TryGetProperty("stage", out JsonElement stageElement) && stageElement.GetString() == name)
                return entry;
        }
        return first;
    }

    private void ReadInputs(JsonElement parameter)
    {
        if (!parameter.TryGetProperty("type", out JsonElement type))
            return;
        JsonElement? structure = FindStruct(type);
        if (structure is not { } value || !value.TryGetProperty("fields", out JsonElement fields))
            return;
        uint location = 0;
        foreach (JsonElement field in fields.EnumerateArray())
        {
            string semantic = field.TryGetProperty("semanticName", out JsonElement semanticElement)
                ? semanticElement.GetString() ?? string.Empty : string.Empty;
            uint semanticIndex = field.TryGetProperty("semanticIndex", out JsonElement indexElement) && indexElement.TryGetUInt32(out uint parsedIndex)
                ? parsedIndex : 0;
            if (semantic.Length == 0)
                continue;
            Inputs.Add(new SlangVertexInput { Semantic = semantic, SemanticIndex = semanticIndex, Location = location++ });
        }
    }

    private static JsonElement? FindStruct(JsonElement type)
    {
        for (int depth = 0; depth < 4 && type.ValueKind == JsonValueKind.Object; depth++)
        {
            string? kind = type.TryGetProperty("kind", out JsonElement kindElement) ? kindElement.GetString() : null;
            if (kind == "struct")
                return type;
            if (!type.TryGetProperty("elementType", out JsonElement element))
                return null;
            type = element;
        }
        return null;
    }

    private static SlangParameterBinding? ParseParameter(JsonElement parameter)
    {
        if (!parameter.TryGetProperty("name", out JsonElement nameElement) || nameElement.GetString() is not { Length: > 0 } name)
            return null;
        if (parameter.TryGetProperty("bindings", out JsonElement bindingsElement) && bindingsElement.ValueKind == JsonValueKind.Array)
        {
            SlangParameterBinding? combined = null;
            foreach (JsonElement entry in bindingsElement.EnumerateArray())
            {
                string? entryKind = entry.TryGetProperty("kind", out JsonElement entryKindElement) ? entryKindElement.GetString() : null;
                if (!entry.TryGetProperty("index", out JsonElement entryIndexElement) || !entryIndexElement.TryGetUInt32(out uint entryIndex))
                    continue;
                combined ??= new SlangParameterBinding { Name = name, Class = ShaderRegisterClass.ShaderResource, Index = entryIndex };
                if (entryKind == "samplerState")
                {
                    combined.HasSampler = true;
                    combined.SamplerIndex = entryIndex;
                }
                else if (entryKind == "shaderResource")
                {
                    combined.Class = ShaderRegisterClass.ShaderResource;
                    combined.Index = entryIndex;
                }
            }
            return combined;
        }
        if (!parameter.TryGetProperty("binding", out JsonElement binding))
            return null;
        string? kind = binding.TryGetProperty("kind", out JsonElement kindElement) ? kindElement.GetString() : null;
        uint elementStride = ReadElementStride(parameter);
        ShaderRegisterClass? registerClass = kind switch
        {
            "constantBuffer" => ShaderRegisterClass.ConstantBuffer,
            "shaderResource" => ShaderRegisterClass.ShaderResource,
            "unorderedAccess" => ShaderRegisterClass.UnorderedAccess,
            "samplerState" => ShaderRegisterClass.Sampler,
            _ => null,
        };
        if (registerClass is null || !binding.TryGetProperty("index", out JsonElement indexElement) || !indexElement.TryGetUInt32(out uint index))
            return null;
        return new SlangParameterBinding { Name = name, Class = registerClass.Value, Index = index, ElementStride = elementStride };
    }

    private static uint ReadElementStride(JsonElement parameter)
    {
        if (!parameter.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.Object)
            return 0;
        if (!type.TryGetProperty("baseShape", out JsonElement baseShape) || baseShape.GetString() != "structuredBuffer")
            return 0;
        if (!type.TryGetProperty("resultType", out JsonElement resultType) || !resultType.TryGetProperty("sizes", out JsonElement sizes))
            return 0;
        foreach (JsonElement size in sizes.EnumerateArray())
        {
            if (size.TryGetProperty("value", out JsonElement value) && value.TryGetUInt32(out uint parsed))
                return parsed;
        }
        return 0;
    }

    public PipelineReflection Merge(PipelineReflection reflection)
    {
        Dictionary<string, SlangParameterBinding> byName = new(StringComparer.Ordinal);
        foreach (SlangParameterBinding parameter in Parameters)
            byName[parameter.Name] = parameter;
        HashSet<SlangParameterBinding> used = [];
        List<DescriptorSetLayout> sets = new(reflection.DescriptorSets.Count);
        foreach (DescriptorSetLayout set in reflection.DescriptorSets)
        {
            List<DescriptorBinding> bindings = new(set.Bindings.Count);
            foreach (DescriptorBinding binding in set.Bindings)
            {
                if (byName.TryGetValue(binding.Name, out SlangParameterBinding? parameter))
                {
                    used.Add(parameter);
                    bindings.Add(parameter.HasSampler
                        ? binding with
                        {
                            Register = new ShaderRegister(parameter.Class, parameter.Index, 0),
                            SamplerRegister = new ShaderRegister(ShaderRegisterClass.Sampler, parameter.SamplerIndex, 0),
                            ElementStride = parameter.ElementStride,
                        }
                        : binding with
                        {
                            Register = new ShaderRegister(parameter.Class, parameter.Index, 0),
                            ElementStride = parameter.ElementStride,
                        });
                }
                else
                {
                    bindings.Add(binding);
                }
            }
            sets.Add(set with { Bindings = bindings });
        }
        List<PushConstantRange> pushConstants = new(reflection.PushConstants.Count);
        foreach (PushConstantRange range in reflection.PushConstants)
        {
            if (byName.TryGetValue(range.Name, out SlangParameterBinding? parameter))
            {
                used.Add(parameter);
                pushConstants.Add(range with { Register = new ShaderRegister(parameter.Class, parameter.Index, 0) });
                continue;
            }
            List<SlangParameterBinding> candidates = [.. Parameters.Where(candidate => candidate.Class == ShaderRegisterClass.ConstantBuffer && !used.Contains(candidate))];
            if (candidates.Count == 1)
            {
                used.Add(candidates[0]);
                pushConstants.Add(range with { Register = new ShaderRegister(candidates[0].Class, candidates[0].Index, 0) });
            }
            else
                pushConstants.Add(range);
        }
        return reflection with
        {
            DescriptorSets = sets,
            PushConstants = pushConstants,
            Inputs = Inputs.Select(input => new ShaderVertexInput
            {
                Location = input.Location,
                Semantic = input.Semantic,
                SemanticIndex = input.SemanticIndex,
            }).ToList(),
        };
    }

    private static string StageName(ShaderStage stage) => stage switch
    {
        ShaderStage.Vertex => "vertex",
        ShaderStage.Fragment => "fragment",
        ShaderStage.Compute => "compute",
        ShaderStage.Geometry => "geometry",
        ShaderStage.TessellationControl => "hull",
        ShaderStage.TessellationEvaluation => "domain",
        ShaderStage.RayGeneration => "raygeneration",
        ShaderStage.Miss => "miss",
        ShaderStage.ClosestHit => "closesthit",
        ShaderStage.AnyHit => "anyhit",
        ShaderStage.Intersection => "intersection",
        ShaderStage.Callable => "callable",
        _ => "unknown",
    };

    public string Serialize() => JsonSerializer.Serialize(this, SlangReflectionJsonContext.Default.SlangReflectionData);

    public static SlangReflectionData Deserialize(string json) =>
        JsonSerializer.Deserialize(json, SlangReflectionJsonContext.Default.SlangReflectionData) ?? new SlangReflectionData();
}

[JsonSerializable(typeof(SlangReflectionData))]
internal sealed partial class SlangReflectionJsonContext : JsonSerializerContext;