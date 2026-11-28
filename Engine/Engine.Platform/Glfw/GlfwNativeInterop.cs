using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Engine.Platform;

internal static unsafe class GlfwNativeInterop
{
    public enum GlfwPlatformId
    {
        Win32 = 0x00060001,
        Cocoa = 0x00060002,
        Wayland = 0x00060003,
        X11 = 0x00060004,
        Null = 0x00060005,
    }

    [DllImport("glfw3", EntryPoint = "glfwGetWin32Window")]
    private static extern nint GetWin32WindowImport(nint window);

    [DllImport("glfw3", EntryPoint = "glfwGetX11Display")]
    private static extern nint GetX11DisplayImport();

    [DllImport("glfw3", EntryPoint = "glfwGetX11Window")]
    private static extern nint GetX11WindowImport(nint window);

    [DllImport("glfw3", EntryPoint = "glfwGetWaylandDisplay")]
    private static extern nint GetWaylandDisplayImport();

    [DllImport("glfw3", EntryPoint = "glfwGetWaylandWindow")]
    private static extern nint GetWaylandWindowImport(nint window);

    [DllImport("glfw3", EntryPoint = "glfwGetCocoaWindow")]
    private static extern nint GetCocoaWindowImport(nint window);

    [DllImport("glfw3", EntryPoint = "glfwGetPlatform")]
    private static extern int GetPlatformImport();

    private const uint SetIconMessage = 0x0080;
    private const uint IconResourceVersion = 0x00030000;

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreateIconFromResourceEx(byte* data, uint size, int icon, uint version, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern int DestroyIcon(nint icon);

    internal static nint SetWin32TitleBarIcon(nint window, WindowIcon source)
    {
        if (window == 0)
            return 0;
        const int headerSize = 40;
        int width = source.Width;
        int height = source.Height;
        int maskStride = ((width + 31) / 32) * 4;
        int maskOffset = headerSize + width * height * 4;
        byte[] resource = new byte[maskOffset + height * maskStride];
        BinaryPrimitives.WriteInt32LittleEndian(resource, headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(resource.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(resource.AsSpan(8), height * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(resource.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(resource.AsSpan(14), 32);
        for (int y = 0; y < height; y++)
        {
            int row = height - 1 - y;
            for (int x = 0; x < width; x++)
            {
                int from = (y * width + x) * 4;
                int to = headerSize + (row * width + x) * 4;
                resource[to] = source.Pixels[from + 2];
                resource[to + 1] = source.Pixels[from + 1];
                resource[to + 2] = source.Pixels[from];
                resource[to + 3] = source.Pixels[from + 3];
                if (resource[to + 3] == 0)
                    resource[maskOffset + row * maskStride + x / 8] |= (byte)(0x80 >> (x % 8));
            }
        }
        uint dpi = GetDpiForWindow(window);
        nint icon;
        fixed (byte* data = resource)
            icon = CreateIconFromResourceEx(data, (uint)resource.Length, 1, IconResourceVersion,
                GetSystemMetricsForDpi(49, dpi), GetSystemMetricsForDpi(50, dpi), 0);
        if (icon != 0)
            SendMessageW(window, SetIconMessage, 0, icon);
        return icon;
    }

    public static nint GetWin32Window(nint window) => SafeCall(() => GetWin32WindowImport(window));

    public static nint GetX11Display() => SafeCall(GetX11DisplayImport);

    public static nint GetX11Window(nint window) => SafeCall(() => GetX11WindowImport(window));

    public static nint GetWaylandDisplay() => SafeCall(GetWaylandDisplayImport);

    public static nint GetWaylandWindow(nint window) => SafeCall(() => GetWaylandWindowImport(window));

    public static nint GetCocoaWindow(nint window) => SafeCall(() => GetCocoaWindowImport(window));

    public static GlfwPlatformId GetPlatform() => SafeCall(() => (GlfwPlatformId)GetPlatformImport());

    private static T SafeCall<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (EntryPointNotFoundException)
        {
            return default!;
        }
    }
}
