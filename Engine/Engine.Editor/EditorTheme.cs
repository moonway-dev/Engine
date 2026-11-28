using ImGuiNET;
using System.Numerics;

namespace Engine.Editor;

public static class EditorTheme
{
    internal const float SurfaceRounding = 6f;
    private const float ControlRounding = 4f;
    private static readonly Vector4 Chrome = Color(20, 21, 22);
    private static readonly Vector4 Surface = Color(43, 44, 47);
    private static readonly Vector4 Inset = Color(26, 27, 28);
    private static readonly Vector4 Field = Color(29, 29, 32);
    private static readonly Vector4 Raised = Color(51, 51, 55);
    private static readonly Vector4 Hover = Color(62, 61, 65);
    private static readonly Vector4 Outline = Color(55, 54, 56);
    private static readonly Vector4 Grip = Color(82, 81, 87);
    public static readonly Vector4 Accent = Color(15, 16, 16);
    public static readonly Vector4 AccentHovered = Color(38, 39, 42);
    public static readonly Vector4 AccentActive = Color(12, 12, 13);
    internal static readonly Vector4 Focus = Color(144, 143, 148);
    private static readonly Vector4 SelectionHovered = Color(31, 32, 35);
    public static readonly Vector4 Text = Color(226, 224, 226);
    public static readonly Vector4 MutedText = Color(154, 154, 155);
    public static readonly Vector4 Error = Color(214, 95, 95);
    public static readonly Vector4 Warning = Color(201, 160, 76);
    public static readonly Vector4 Success = Color(107, 170, 124);

    public static void Apply()
    {
        ImGuiStylePtr style = ImGui.GetStyle();
        style.WindowPadding = new Vector2(8f, 6f);
        style.FramePadding = new Vector2(6f, 3f);
        style.CellPadding = new Vector2(6f, 3f);
        style.ItemSpacing = new Vector2(6f, 4f);
        style.ItemInnerSpacing = new Vector2(5f, 3f);
        style.TouchExtraPadding = Vector2.Zero;
        style.IndentSpacing = 16f;
        style.ColumnsMinSpacing = 6f;
        style.ScrollbarSize = 9f;
        style.GrabMinSize = 7f;
        style.WindowBorderSize = 1f;
        style.ChildBorderSize = 1f;
        style.PopupBorderSize = 1f;
        style.FrameBorderSize = 0f;
        style.TabBorderSize = 0f;
        style.WindowRounding = SurfaceRounding;
        style.ChildRounding = SurfaceRounding;
        style.FrameRounding = ControlRounding;
        style.PopupRounding = SurfaceRounding;
        style.ScrollbarRounding = 5f;
        style.GrabRounding = ControlRounding;
        style.TabRounding = ControlRounding;
        style.TabBarOverlineSize = 0f;
        style.WindowTitleAlign = new Vector2(0.02f, 0.5f);
        style.WindowMenuButtonPosition = ImGuiDir.None;
        style.ButtonTextAlign = new Vector2(0.5f, 0.5f);
        style.SelectableTextAlign = new Vector2(0f, 0.5f);
        style.SeparatorTextBorderSize = 2f;
        style.SeparatorTextAlign = new Vector2(0f, 0.5f);
        style.SeparatorTextPadding = new Vector2(6f, 3f);
        style.DockingSeparatorSize = 1f;

        RangeAccessor<Vector4> colors = style.Colors;
        colors[(int)ImGuiCol.Text] = Text;
        colors[(int)ImGuiCol.TextDisabled] = MutedText;
        colors[(int)ImGuiCol.WindowBg] = Surface;
        colors[(int)ImGuiCol.ChildBg] = Inset;
        colors[(int)ImGuiCol.PopupBg] = Surface;
        colors[(int)ImGuiCol.Border] = Outline;
        colors[(int)ImGuiCol.BorderShadow] = Vector4.Zero;
        colors[(int)ImGuiCol.FrameBg] = Field;
        colors[(int)ImGuiCol.FrameBgHovered] = Raised;
        colors[(int)ImGuiCol.FrameBgActive] = Hover;
        colors[(int)ImGuiCol.TitleBg] = Chrome;
        colors[(int)ImGuiCol.TitleBgActive] = Inset;
        colors[(int)ImGuiCol.TitleBgCollapsed] = Chrome;
        colors[(int)ImGuiCol.MenuBarBg] = Chrome;
        colors[(int)ImGuiCol.ScrollbarBg] = Inset;
        colors[(int)ImGuiCol.ScrollbarGrab] = Grip;
        colors[(int)ImGuiCol.ScrollbarGrabHovered] = Color(101, 100, 106);
        colors[(int)ImGuiCol.ScrollbarGrabActive] = Color(120, 119, 125);
        colors[(int)ImGuiCol.CheckMark] = Text;
        colors[(int)ImGuiCol.SliderGrab] = Grip;
        colors[(int)ImGuiCol.SliderGrabActive] = Focus;
        colors[(int)ImGuiCol.Button] = Raised;
        colors[(int)ImGuiCol.ButtonHovered] = Hover;
        colors[(int)ImGuiCol.ButtonActive] = Accent;
        colors[(int)ImGuiCol.Header] = Accent;
        colors[(int)ImGuiCol.HeaderHovered] = Hover;
        colors[(int)ImGuiCol.HeaderActive] = SelectionHovered;
        colors[(int)ImGuiCol.Separator] = Outline;
        colors[(int)ImGuiCol.SeparatorHovered] = Grip;
        colors[(int)ImGuiCol.SeparatorActive] = Accent;
        colors[(int)ImGuiCol.ResizeGrip] = Vector4.Zero;
        colors[(int)ImGuiCol.ResizeGripHovered] = Color(144, 143, 148, 90);
        colors[(int)ImGuiCol.ResizeGripActive] = Focus;
        colors[(int)ImGuiCol.Tab] = Chrome;
        colors[(int)ImGuiCol.TabHovered] = Hover;
        colors[(int)ImGuiCol.TabSelected] = Accent;
        colors[(int)ImGuiCol.TabSelectedOverline] = Grip;
        colors[(int)ImGuiCol.TabDimmed] = Chrome;
        colors[(int)ImGuiCol.TabDimmedSelected] = Color(38, 39, 42);
        colors[(int)ImGuiCol.TabDimmedSelectedOverline] = Grip;
        colors[(int)ImGuiCol.DockingPreview] = Color(82, 81, 87, 150);
        colors[(int)ImGuiCol.DockingEmptyBg] = Accent;
        colors[(int)ImGuiCol.PlotLines] = MutedText;
        colors[(int)ImGuiCol.PlotLinesHovered] = Text;
        colors[(int)ImGuiCol.PlotHistogram] = Grip;
        colors[(int)ImGuiCol.PlotHistogramHovered] = Focus;
        colors[(int)ImGuiCol.TableHeaderBg] = Inset;
        colors[(int)ImGuiCol.TableBorderStrong] = Outline;
        colors[(int)ImGuiCol.TableBorderLight] = Raised;
        colors[(int)ImGuiCol.TableRowBg] = Vector4.Zero;
        colors[(int)ImGuiCol.TableRowBgAlt] = Color(255, 255, 255, 3);
        colors[(int)ImGuiCol.TextLink] = Text;
        colors[(int)ImGuiCol.TextSelectedBg] = Grip;
        colors[(int)ImGuiCol.DragDropTarget] = Focus;
        colors[(int)ImGuiCol.NavCursor] = Focus;
        colors[(int)ImGuiCol.NavWindowingHighlight] = Color(226, 224, 226, 170);
        colors[(int)ImGuiCol.NavWindowingDimBg] = Color(15, 16, 16, 150);
        colors[(int)ImGuiCol.ModalWindowDimBg] = Color(15, 16, 16, 185);
    }

    public static void PushSelectedButton(bool selected)
    {
        if (!selected)
            return;
        ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, SelectionHovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, AccentActive);
    }

    public static void PopSelectedButton(bool selected)
    {
        if (selected)
            ImGui.PopStyleColor(3);
    }

    internal static void PushFieldButton()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, Field);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Raised);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Accent);
    }

    public static Vector4 LogColor(Core.LogLevel level) => level switch
    {
        Core.LogLevel.Trace => MutedText,
        Core.LogLevel.Debug => Color(177, 174, 174),
        Core.LogLevel.Information => Text,
        Core.LogLevel.Warning => Warning,
        Core.LogLevel.Error => Error,
        Core.LogLevel.Critical => Color(214, 110, 120),
        _ => Text,
    };

    private static Vector4 Color(byte red, byte green, byte blue, byte alpha = 255) =>
        new(red / 255f, green / 255f, blue / 255f, alpha / 255f);
}
