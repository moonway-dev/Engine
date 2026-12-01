using Engine.Audio;
using Engine.Physics;
using Engine.Rendering;
using Engine.Scene;
using ImGuiNET;
using System.Numerics;
using Camera = Engine.Scene.Camera;
using Light = Engine.Scene.Light;

namespace Engine.Editor;

internal sealed class EditorIcons(Func<string, IntPtr>? resolve)
{
    internal const float Size = 15f;

    internal static string ForObject(GameObject gameObject) => gameObject switch
    {
        _ when gameObject.GetComponent<Camera>() is not null => "ios-camera",
        _ when gameObject.GetComponent<Light>() is not null => "ios-light",
        _ when gameObject.GetComponent<UIDocument>() is not null => "ios-ui",
        _ when gameObject.GetComponent<WheelCollider>() is not null => "ios-vehicle",
        _ when gameObject.GetComponent<ParticleSystem>() is not null => "ios-particles",
        _ => "ios-object",
    };

    internal static string ForComponent(Component component) => component switch
    {
        Camera => "ios-camera",
        Light => "ios-light",
        UIDocument => "ios-ui",
        WheelCollider => "ios-vehicle",
        MeshRenderer => "ios-mesh",
        ParticleSystem => "ios-particles",
        AudioSource => "ios-audio",
        AudioListener => "ios-audio",
        ScriptBase => "ios-script",
        _ => "ios-object",
    };

    internal IntPtr Get(string name) => resolve?.Invoke(name) ?? IntPtr.Zero;

    internal void Inline(string name, bool active = true)
    {
        IntPtr texture = Get(name);
        if (texture == IntPtr.Zero)
            return;
        ImGui.Dummy(new Vector2(Size, ImGui.GetFrameHeight()));
        DrawCentered(ImGui.GetWindowDrawList(), texture, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), Size, active ? 0xFFFFFFFF : 0x66FFFFFF);
        ImGui.SameLine();
    }

    internal void DrawRowLabel(string name, string label, float startX, bool active)
    {
        Vector2 minimum = ImGui.GetItemRectMin();
        Vector2 maximum = ImGui.GetItemRectMax();
        if (startX >= maximum.X || !ImGui.IsItemVisible())
            return;
        ImDrawListPtr list = ImGui.GetWindowDrawList();
        list.PushClipRect(minimum, maximum, true);
        IntPtr texture = Get(name);
        if (texture != IntPtr.Zero)
        {
            DrawCentered(list, texture, new Vector2(startX, minimum.Y), new Vector2(startX + Size, maximum.Y), Size, active ? 0xFFFFFFFF : 0x66FFFFFF);
            startX += Size + ImGui.GetStyle().ItemInnerSpacing.X;
        }
        Vector2 textStart = new(startX, minimum.Y + (maximum.Y - minimum.Y - ImGui.GetTextLineHeight()) * 0.5f);
        list.AddText(textStart, ImGui.GetColorU32(active ? EditorTheme.Text : EditorTheme.MutedText), label);
        list.PopClipRect();
    }

    internal static void DrawCentered(ImDrawListPtr list, IntPtr texture, Vector2 minimum, Vector2 maximum, float size, uint color)
    {
        Vector2 extent = new(size);
        Vector2 start = (minimum + maximum - extent) * 0.5f;
        list.AddImage(texture, start, start + extent, Vector2.Zero, Vector2.One, color);
    }

    internal bool Button(string name, string label)
    {
        IntPtr texture = Get(name);
        if (texture == IntPtr.Zero)
            return ImGui.Button(label);
        bool clicked = ImGui.ImageButton($"##{label}", texture, new Vector2(ImGui.GetTextLineHeight()));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(label);
        return clicked;
    }
}
