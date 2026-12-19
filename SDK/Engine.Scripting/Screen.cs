using Engine.Mathematics;
using Engine.Platform;

namespace Engine.Scripting;

public static class Screen
{
    internal static Func<Size2D>? RenderSizeProvider { get; set; }

    public static Size2D Size
    {
        get
        {
            Size2D rendered = RenderSizeProvider?.Invoke() ?? default;
            return rendered.Width > 0 && rendered.Height > 0 ? rendered : FramebufferSize;
        }
    }

    public static int Width => Size.Width;
    public static int Height => Size.Height;
    public static Size2D WindowSize => Input.Window?.ClientSize ?? default;
    public static Size2D FramebufferSize => Input.Window?.FramebufferSize ?? default;
    public static (Vector2 Minimum, Vector2 Size)? InputViewport { get; set; }
    public static bool IsFocused => Input.Window?.IsFocused ?? false;
    public static FullscreenMode FullscreenMode => Input.Window?.FullscreenMode ?? FullscreenMode.Windowed;

    public static void SetFullscreen(FullscreenMode mode) => Input.Window?.SetFullscreen(mode);

    public static void Focus() => Input.Window?.Focus();
}
