using System.Text.Json;
using Engine.Core;
using Engine.Mathematics;

namespace Engine.Assets;

public enum UiPanelSpace
{
    ScreenSpace,
    WorldSpace,
}

public enum UiPanelResolution
{
    Viewport,
    Fixed,
}

public sealed record UiPanelSettings
{
    public const string Extension = ".panel";
    public static UiPanelSettings Default { get; } = new();

    public UiPanelSpace Space { get; init; }
    public UiPanelResolution Resolution { get; init; }
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public float Scale { get; init; } = 1f;
    public float PixelsPerUnit { get; init; } = 500f;

    public bool UsesFixedResolution => Space == UiPanelSpace.WorldSpace || Resolution == UiPanelResolution.Fixed;

    public Size2D GetPixelSize(Size2D viewport) => UsesFixedResolution
        ? new Size2D(Width, Height) : viewport;

    public UiPanelSettings Normalized() => this with
    {
        Space = Enum.IsDefined(Space) ? Space : UiPanelSpace.ScreenSpace,
        Resolution = Enum.IsDefined(Resolution) ? Resolution : UiPanelResolution.Viewport,
        Width = Math.Clamp(Width, 1, 4096),
        Height = Math.Clamp(Height, 1, 4096),
        Scale = float.IsFinite(Scale) ? Math.Clamp(Scale, 0.25f, 4f) : 1f,
        PixelsPerUnit = float.IsFinite(PixelsPerUnit) ? Math.Clamp(PixelsPerUnit, 1f, 10000f) : 500f,
    };

    public static UiPanelSettings Load(string path)
    {
        using JsonDocument document = JsonDocument.Parse(VirtualFileSystem.ReadAllText(path));
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Panel settings must be a JSON object.");
        return new UiPanelSettings
        {
            Space = ReadEnum(root, nameof(Space), Default.Space),
            Resolution = ReadEnum(root, nameof(Resolution), Default.Resolution),
            Width = ReadInt(root, nameof(Width), Default.Width),
            Height = ReadInt(root, nameof(Height), Default.Height),
            Scale = ReadFloat(root, nameof(Scale), Default.Scale),
            PixelsPerUnit = ReadFloat(root, nameof(PixelsPerUnit), Default.PixelsPerUnit),
        }.Normalized();
    }

    public void Write(Stream stream)
    {
        UiPanelSettings settings = Normalized();
        using Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString(nameof(Space), settings.Space.ToString());
        writer.WriteString(nameof(Resolution), settings.Resolution.ToString());
        writer.WriteNumber(nameof(Width), settings.Width);
        writer.WriteNumber(nameof(Height), settings.Height);
        writer.WriteNumber(nameof(Scale), settings.Scale);
        writer.WriteNumber(nameof(PixelsPerUnit), settings.PixelsPerUnit);
        writer.WriteEndObject();
    }

    private static T ReadEnum<T>(JsonElement root, string name, T fallback) where T : struct, Enum =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
        && Enum.TryParse(value.GetString(), ignoreCase: true, out T parsed) ? parsed : fallback;

    private static int ReadInt(JsonElement root, string name, int fallback) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out int parsed) ? parsed : fallback;

    private static float ReadFloat(JsonElement root, string name, float fallback) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetSingle(out float parsed) ? parsed : fallback;
}
