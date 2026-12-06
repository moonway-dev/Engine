using Engine.Mathematics;
using Engine.Platform;

namespace Engine.Scripting;

public static class Cursor
{
    public static CursorMode Mode
    {
        get => Input.Window?.CursorMode ?? CursorMode.Normal;
        set
        {
            if (Input.Window is { } window)
                window.CursorMode = value;
        }
    }

    public static Vector2 Position => Input.MousePosition;

    public static void SetPosition(Vector2 position) => Input.Window?.SetCursorPosition(position);

    public static void ResetDelta() => Input.Window?.ResetMouseDelta();
}
