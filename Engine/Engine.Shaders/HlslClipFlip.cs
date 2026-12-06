using System.Text;
using System.Text.RegularExpressions;
using Engine.Core;
using Engine.RHI;

namespace Engine.Shaders;

internal static class HlslClipFlip
{
    private const string Suffix = "_engineClipSource";

    public static string Apply(string hlsl, string entryPoint, ShaderStage stage, ILogger? log, string sourceName)
    {
        if (stage != ShaderStage.Vertex)
            return hlsl;
        string name = Path.GetFileName(sourceName);
        Match entry = EntryPattern(entryPoint).Match(hlsl);
        if (!entry.Success)
        {
            log?.Warning($"Shaders: vertex entry '{entryPoint}' was not found in the generated HLSL of '{name}'; " +
                         "the Direct3D 11 clip-space direction correction was skipped for this shader.");
            return hlsl;
        }
        string returnType = entry.Groups["type"].Value;
        string parameters = entry.Groups["parameters"].Value;
        if (!TryFindPositionMember(hlsl, returnType, out string member))
        {
            log?.Warning($"Shaders: vertex entry '{entryPoint}' of '{name}' declares no SV_Position output; " +
                         "the Direct3D 11 clip-space direction correction was skipped for this shader.");
            return hlsl;
        }
        if (!TryParseArgumentNames(parameters, out List<string> arguments))
        {
            log?.Warning($"Shaders: vertex entry '{entryPoint}' of '{name}' has parameters the Direct3D 11 clip-space direction " +
                         "correction cannot rewrite; the correction was skipped for this shader.");
            return hlsl;
        }
        string renamed = Path.GetFileNameWithoutExtension(sourceName) + Suffix;
        StringBuilder builder = new(hlsl.Length + 256);
        builder.Append(hlsl, 0, entry.Index);
        builder.Append(returnType).Append(' ').Append(renamed).Append('(').Append(parameters).Append(')');
        builder.Append(hlsl, entry.Index + entry.Length, hlsl.Length - entry.Index - entry.Length);
        builder.AppendLine();
        builder.AppendLine();
        builder.Append(returnType).Append(' ').Append(entryPoint).Append('(').Append(parameters).AppendLine(")");
        builder.AppendLine("{");
        builder.Append("    ").Append(returnType).Append(" result = ").Append(renamed).Append('(')
            .Append(string.Join(", ", arguments)).AppendLine(");");
        builder.Append("    result.").Append(member).AppendLine(".y = -result." + member + ".y;");
        builder.AppendLine("    return result;");
        builder.AppendLine("}");
        return builder.ToString();
    }

    private static Regex EntryPattern(string entryPoint) => new(
        @"^[ \t]*(?<type>[A-Za-z_]\w*)[ \t]+" + Regex.Escape(entryPoint) + @"[ \t]*\((?<parameters>[^)]*)\)",
        RegexOptions.Multiline | RegexOptions.Singleline);

    private static bool TryFindPositionMember(string hlsl, string returnType, out string member)
    {
        member = string.Empty;
        Match structure = Regex.Match(hlsl, @"struct\s+" + Regex.Escape(returnType) + @"\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline);
        if (!structure.Success)
            return false;
        Match position = Regex.Match(structure.Groups["body"].Value, @"(?<name>[A-Za-z_]\w*)\s*:\s*SV_Position\b");
        if (!position.Success)
            return false;
        member = position.Groups["name"].Value;
        return true;
    }

    private static bool TryParseArgumentNames(string parameters, out List<string> arguments)
    {
        arguments = [];
        foreach (string parameter in parameters.Split(','))
        {
            Match name = Regex.Match(parameter.Trim(), @"(?<name>[A-Za-z_]\w*)\s*(?::\s*[A-Za-z_]\w*\s*)?$");
            if (!name.Success)
            {
                arguments.Clear();
                return false;
            }
            arguments.Add(name.Groups["name"].Value);
        }
        return arguments.Count > 0;
    }
}
