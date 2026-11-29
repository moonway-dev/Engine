using Engine.Assets;
using Engine.Platform;

namespace Engine.Editor;

public static class EditorBranding
{
    public static WindowIcon LoadWindowIcon() => ReadIcon("logo-taskbar.png");

    public static WindowIcon LoadTitleBarIcon() => ReadIcon("logo-caption.png");

    public static WindowTaskbarIdentity? GetTaskbarIdentity(string projectRoot)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        string executable = Path.Combine(AppContext.BaseDirectory, "Editor.exe");
        if (!File.Exists(executable))
            return null;
        string project = Path.TrimEndingDirectorySeparator(projectRoot);
        return new WindowTaskbarIdentity("Engine.Editor", $"\"{executable}\" --editor --project \"{project}\"", $"{executable},-32512");
    }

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
