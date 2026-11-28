using Engine.RHI;

namespace Engine.UI;

public static class NoesisShaderTables
{
    public const int ShaderCount = 53;

    private static readonly byte[] VertexForShader =
    [
        0, 0, 0, 1, 2, 2, 2, 3, 4, 4, 4, 4, 5, 6, 6, 6, 7, 8, 8, 8, 8, 9, 10, 10, 10, 11, 12, 12, 12,
        12, 9, 10, 10, 10, 11, 12, 12, 12, 12, 13, 14, 14, 14, 15, 16, 16, 16, 16, 17, 18, 19, 13, 20,
    ];

    private static readonly byte[] FormatForVertex =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 9, 10, 11, 12, 13, 10, 14, 15,
    ];

    public static readonly int[] SizeForFormat = [8, 12, 16, 24, 40, 16, 20, 28, 44, 20, 24, 32, 48, 28, 28, 44];

    private static readonly (uint Offset, VertexFormat Format)[][] FormatAttributes =
    [
        [(0, VertexFormat.Float2)],
        [(0, VertexFormat.Float2), (8, VertexFormat.UByte4Norm)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.UShort4Norm)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.UShort4Norm), (24, VertexFormat.Float4)],
        [(0, VertexFormat.Float2), (8, VertexFormat.UByte4Norm), (12, VertexFormat.Float1)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.Float1)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.Float1), (20, VertexFormat.UShort4Norm)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.Float1), (20, VertexFormat.UShort4Norm), (28, VertexFormat.Float4)],
        [(0, VertexFormat.Float2), (8, VertexFormat.UByte4Norm), (12, VertexFormat.Float2)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.Float2)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.Float2), (24, VertexFormat.UShort4Norm)],
        [(0, VertexFormat.Float2), (8, VertexFormat.Float2), (16, VertexFormat.Float2), (24, VertexFormat.UShort4Norm), (32, VertexFormat.Float4)],
        [(0, VertexFormat.Float2), (8, VertexFormat.UByte4Norm), (12, VertexFormat.Float2), (20, VertexFormat.Float2)],
        [(0, VertexFormat.Float2), (8, VertexFormat.UByte4Norm), (12, VertexFormat.Float2), (20, VertexFormat.UShort4Norm)],
        [(0, VertexFormat.Float2), (8, VertexFormat.UByte4Norm), (12, VertexFormat.Float2), (20, VertexFormat.UShort4Norm), (28, VertexFormat.Float4)],
    ];

    public static int GetVertexFormatIndex(byte shader) => FormatForVertex[VertexForShader[shader]];

    public static int GetVertexSize(byte shader) => SizeForFormat[GetVertexFormatIndex(shader)];

    public static VertexLayoutDescription GetVertexLayout(byte shader)
    {
        int formatIndex = GetVertexFormatIndex(shader);
        return new VertexLayoutDescription
        {
            Attributes = FormatAttributes[formatIndex]
                .Select(attribute => new VertexAttributeDescription { Offset = attribute.Offset, Format = attribute.Format })
                .ToList(),
            Stride = (uint)SizeForFormat[formatIndex],
        };
    }

    public static Dictionary<string, string?> GetDefines(byte shader) => shader switch
    {
        0 => Dict("EFFECT_RGBA", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader)),
        1 => Dict("EFFECT_MASK", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader)),
        2 => Dict("EFFECT_CLEAR", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader)),
        48 => Dict("EFFECT_UPSAMPLE", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader), "HAS_COLOR", "HAS_UV0", "HAS_UV1"),
        49 => Dict("EFFECT_DOWNSAMPLE", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader), "HAS_UV0", "HAS_UV1", "HAS_UV2", "HAS_UV3"),
        50 => Dict("EFFECT_SHADOW", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader), "PAINT_SOLID", "HAS_COLOR", "HAS_UV1", "HAS_RECT"),
        51 => Dict("EFFECT_BLUR", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader), "PAINT_SOLID", "HAS_COLOR", "HAS_UV1"),
        52 => Dict("EFFECT_CUSTOM", "NOESIS_VERTEX_FORMAT", GetVertexFormatIndex(shader), "PAINT_SOLID", "HAS_COLOR"),
        _ => PaintDefines(shader),
    };

    private static Dictionary<string, string?> PaintDefines(byte shader)
    {
        List<string> defines =
        [
            "NOESIS_VERTEX_FORMAT=" + GetVertexFormatIndex(shader),
        ];
        switch (shader)
        {
            case 3 or 12 or 21 or 30 or 39:
                defines.Add("PAINT_SOLID");
                defines.Add("HAS_COLOR");
                break;
            case 4 or 13 or 22 or 31 or 40:
                defines.Add("PAINT_LINEAR");
                defines.Add("HAS_UV0");
                break;
            case 5 or 14 or 23 or 32 or 41:
                defines.Add("PAINT_RADIAL");
                defines.Add("HAS_UV0");
                break;
            case 6 or 15 or 24 or 33 or 42:
                defines.Add("PAINT_PATTERN");
                defines.Add("HAS_UV0");
                break;
            case 7 or 16 or 25 or 34 or 43:
                defines.Add("PAINT_PATTERN");
                defines.Add("CLAMP_PATTERN");
                defines.Add("HAS_UV0");
                defines.Add("HAS_RECT");
                break;
            case 8 or 17 or 26 or 35 or 44:
                defines.Add("PAINT_PATTERN");
                defines.Add("REPEAT_PATTERN");
                defines.Add("HAS_UV0");
                defines.Add("HAS_RECT");
                defines.Add("HAS_TILE");
                break;
            case 9 or 18 or 27 or 36 or 45:
                defines.Add("PAINT_PATTERN");
                defines.Add("MIRRORU_PATTERN");
                defines.Add("HAS_UV0");
                defines.Add("HAS_RECT");
                defines.Add("HAS_TILE");
                break;
            case 10 or 19 or 28 or 37 or 46:
                defines.Add("PAINT_PATTERN");
                defines.Add("MIRRORV_PATTERN");
                defines.Add("HAS_UV0");
                defines.Add("HAS_RECT");
                defines.Add("HAS_TILE");
                break;
            case 11 or 20 or 29 or 38 or 47:
                defines.Add("PAINT_PATTERN");
                defines.Add("MIRROR_PATTERN");
                defines.Add("HAS_UV0");
                defines.Add("HAS_RECT");
                defines.Add("HAS_TILE");
                break;
            default:
                defines.Add("PAINT_SOLID");
                defines.Add("HAS_COLOR");
                break;
        }
        switch (shader)
        {
            case >= 3 and <= 11:
                defines.Add("EFFECT_PATH");
                break;
            case >= 12 and <= 20:
                defines.Add("EFFECT_PATH_AA");
                defines.Add("HAS_COVERAGE");
                break;
            case >= 21 and <= 29:
                defines.Add("EFFECT_SDF");
                defines.Add("HAS_UV1");
                defines.Add("HAS_ST1");
                break;
            case >= 30 and <= 38:
                defines.Add("EFFECT_SDF");
                defines.Add("HAS_UV1");
                defines.Add("HAS_ST1");
                break;
            case >= 39 and <= 47:
                defines.Add("EFFECT_OPACITY");
                defines.Add("HAS_UV1");
                break;
            default:
                defines.Add("EFFECT_PATH");
                break;
        }
        return defines.ToDictionary(name => name.Split('=')[0], name => (string?)name.Split('=').Skip(1).FirstOrDefault());
    }

    private static Dictionary<string, string?> Dict(string effect, string vertexFormatKey, int vertexFormat, params string[] flags)
    {
        Dictionary<string, string?> result = new()
        {
            [effect] = null,
            [vertexFormatKey] = vertexFormat.ToString(),
        };
        foreach (string flag in flags)
            result[flag] = null;
        return result;
    }
}
