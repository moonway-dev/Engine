using Engine.Assets;
using Engine.Platform;

namespace Engine.Editor;

public static class EditorBranding
{
    public static WindowIcon LoadWindowIcon() => ReadIcon("logo-taskbar.png");

    public static WindowIcon LoadTitleBarIcon() => ReadIcon("logo-caption.png");

    private static WindowIcon ReadIcon(string name)
    {
        using Stream source = typeof(EditorBranding).Assembly.GetManifestResourceStream($"Engine.Editor.Icons.{name}")
            ?? throw new InvalidOperationException($"Editor icon '{name}' is not embedded.");
        using MemoryStream buffer = new();
        source.CopyTo(buffer);
        ImageData image = ImageLoader.Load(buffer.ToArray());
        return new WindowIcon(image.Width, image.Height, image.Pixels);
    }
}
