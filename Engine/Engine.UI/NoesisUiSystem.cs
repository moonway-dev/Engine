using Engine.Core;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;


using Engine.Shaders;
using Engine.Mathematics;
using StbImageSharp;

namespace Engine.UI;

public sealed class NoesisUiSystem : IDisposable
{
    private readonly IDevice _device;
    private readonly ILogger? _log;
    private readonly string _projectRoot;
    private readonly string _engineFontsRoot;
    private readonly NoesisRenderDevice _renderDevice;
    private readonly List<NoesisUiView> _views = [];
    private NoesisFontProvider? _fontProvider;
    private DirectoryXamlProvider? _xamlProvider;
    private bool _initialized;
    private bool _disposed;

    public NoesisRenderDevice RenderDevice => _renderDevice;

    public NoesisUiSystem(IDevice device, string shaderDirectory, string projectRoot, string? cacheDirectory = null, ILogger? log = null)
    {
        _device = device;
        _log = log;
        _projectRoot = Path.GetFullPath(projectRoot);
        _engineFontsRoot = Path.Combine(AppContext.BaseDirectory, "Fonts");
        Initialize();
        SlangShaderCompiler compiler = new(log, cacheDirectory: cacheDirectory);
        _renderDevice = new NoesisRenderDevice(device, compiler, shaderDirectory, log);
    }

    private void Initialize()
    {
        if (_initialized)
            return;
        Noesis.Log.SetLogCallback(OnNoesisLog);
        Noesis.GUI.Init();
        _xamlProvider = new DirectoryXamlProvider(_projectRoot);
        Noesis.GUI.SetXamlProvider(_xamlProvider);
        Noesis.GUI.SetTextureProvider(new DirectoryTextureProvider(_projectRoot, this));
        _fontProvider = new NoesisFontProvider(_projectRoot, _engineFontsRoot);
        Noesis.GUI.SetFontProvider(_fontProvider);
        _fontProvider.RegisterDefaultFonts();
        Noesis.GUI.SetFontDefaultProperties(16f, Noesis.FontWeight.Normal, Noesis.FontStretch.Normal, Noesis.FontStyle.Normal);
        Noesis.GUI.SetFontFallbacks(new[] { "Fonts/#Roboto" });
        _initialized = true;
        _log?.Information("Noesis UI initialized");
    }

    public void InvalidateXaml(string xamlPath)
    {
        if (_xamlProvider is not null)
            _xamlProvider.RaiseXamlChanged(new Uri(xamlPath.Replace(System.IO.Path.DirectorySeparatorChar, '/'), UriKind.RelativeOrAbsolute));
    }

    public NoesisUiView CreateView(string xamlPath, uint width, uint height)
    {
        Noesis.FrameworkElement? content = Noesis.GUI.LoadXaml(xamlPath) as Noesis.FrameworkElement
            ?? throw new InvalidOperationException($"Noesis XAML '{xamlPath}' did not load as a FrameworkElement.");
        Noesis.View view = Noesis.GUI.CreateView(content);
        view.SetSize((int)width, (int)height);
        view.Renderer.Init(_renderDevice);
        NoesisUiView created = new(this, view, xamlPath);
        _views.Add(created);
        return created;
    }

    public void DestroyView(NoesisUiView view)
    {
        _views.Remove(view);
        view.Dispose();
    }

    internal void LoadTextureBytes(byte[] pixels, int width, int height, out ITexture texture)
    {
        texture = _device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D(width, height),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        _device.UploadTextureData(texture, pixels);
    }

    private void OnNoesisLog(Noesis.LogLevel level, string channel, string message)
    {
        Console.WriteLine($"[Noesis:{channel}] {message}");
        _log?.Debug($"[Noesis:{channel}] {message}");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (NoesisUiView view in _views.ToArray())
            view.Dispose();
        _views.Clear();
        if (_initialized)
        {
            Noesis.GUI.Shutdown();
            _initialized = false;
        }
    }
}

public sealed class NoesisUiView : IDisposable
{
    private bool _disposed;

    public Noesis.View View { get; }
    public string XamlPath { get; }
    public bool Visible { get; set; } = true;

    internal NoesisUiView(NoesisUiSystem system, Noesis.View view, string xamlPath)
    {
        View = view;
        XamlPath = xamlPath;
    }

    public object? DataContext
    {
        get => View.Content?.DataContext;
        set
        {
            if (View.Content is not null)
                View.Content.DataContext = value;
        }
    }

    public bool MouseMove(int x, int y) => View.MouseMove(x, y);
    public bool MouseButtonDown(int x, int y, Noesis.MouseButton button) => View.MouseButtonDown(x, y, button);
    public bool MouseButtonUp(int x, int y, Noesis.MouseButton button) => View.MouseButtonUp(x, y, button);
    public bool MouseWheel(int x, int y, int wheelRotation) => View.MouseWheel(x, y, wheelRotation);
    public bool KeyDown(Noesis.Key key) => View.KeyDown(key);
    public bool KeyUp(Noesis.Key key) => View.KeyUp(key);
    public bool Char(uint ch) => View.Char(ch);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        View.Renderer.Shutdown();
    }
}

internal sealed class UiDocumentBackend(Noesis.FrameworkElement content) : IUIDocumentBackend
{
    public bool HasElement(string id) => Find(id) is not null;

    public string? GetText(string id) => Find(id) switch
    {
        Noesis.TextBlock text => text.Text,
        Noesis.TextBox input => input.Text,
        _ => null,
    };

    public void SetText(string id, string value)
    {
        switch (Find(id))
        {
            case Noesis.TextBlock text: text.Text = value; break;
            case Noesis.TextBox input: input.Text = value; break;
        }
    }

    public void SetVisible(string id, bool visible)
    {
        if (Find(id) is { } element)
            element.Visibility = visible ? Noesis.Visibility.Visible : Noesis.Visibility.Collapsed;
    }

    public bool IsVisible(string id) => Find(id)?.Visibility == Noesis.Visibility.Visible;

    public float? GetWidth(string id) => Find(id) is { } element && float.IsFinite(element.Width) ? element.Width : null;

    public float? GetHeight(string id) => Find(id) is { } element && float.IsFinite(element.Height) ? element.Height : null;

    public float? GetActualWidth(string id) => Find(id)?.ActualWidth;

    public float? GetActualHeight(string id) => Find(id)?.ActualHeight;

    public void SetWidth(string id, float width)
    {
        if (IsLayoutSize(width) && Find(id) is { } element)
            element.Width = width;
    }

    public void SetHeight(string id, float height)
    {
        if (IsLayoutSize(height) && Find(id) is { } element)
            element.Height = height;
    }

    public void SetSize(string id, float width, float height)
    {
        if (!IsLayoutSize(width) || !IsLayoutSize(height) || Find(id) is not { } element)
            return;
        element.Width = width;
        element.Height = height;
    }

    public void SetPosition(string id, float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || Find(id) is not { } element)
            return;
        Noesis.Canvas.SetLeft(element, x);
        Noesis.Canvas.SetTop(element, y);
    }

    public void SetMargin(string id, float left, float top, float right, float bottom)
    {
        if (float.IsFinite(left) && float.IsFinite(top) && float.IsFinite(right) && float.IsFinite(bottom)
            && Find(id) is { } element)
            element.Margin = new Noesis.Thickness(left, top, right, bottom);
    }

    public float? GetOpacity(string id) => Find(id)?.Opacity;

    public void SetOpacity(string id, float opacity)
    {
        if (float.IsFinite(opacity) && Find(id) is { } element)
            element.Opacity = Math.Clamp(opacity, 0f, 1f);
    }

    public bool IsEnabled(string id) => Find(id)?.IsEnabled ?? false;

    public void SetEnabled(string id, bool enabled)
    {
        if (Find(id) is { } element)
            element.IsEnabled = enabled;
    }

    public void SetFontSize(string id, float size)
    {
        if (!float.IsFinite(size) || size <= 0f)
            return;
        switch (Find(id))
        {
            case Noesis.TextBlock text: text.FontSize = size; break;
            case Noesis.Control control: control.FontSize = size; break;
        }
    }

    public float? GetValue(string id) => (Find(id) as Noesis.RangeBase)?.Value;

    public void SetValue(string id, float value)
    {
        if (float.IsFinite(value) && Find(id) is Noesis.RangeBase range)
            range.Value = Math.Clamp(value, range.Minimum, range.Maximum);
    }

    private static bool IsLayoutSize(float size) => float.IsNaN(size) || (float.IsFinite(size) && size >= 0f);

    private Noesis.FrameworkElement? Find(string id) =>
        string.IsNullOrEmpty(id) ? null : content.Name == id ? content : content.FindName(id) as Noesis.FrameworkElement;
}

public sealed class DirectoryXamlProvider(string root) : Noesis.XamlProvider
{
    public override System.IO.Stream? LoadXaml(Uri uri)
    {
        return OpenProjectFile(ResolveProjectPath(root, UriToPath(uri)));
    }

    internal static string ResolveProjectPath(string root, string relative)
    {
        string normalized = relative.Replace('\\', '/');
        string combined = Path.GetFullPath(Path.Combine(root, normalized));
        string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (combined.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            return combined;
        string trimmed = normalized.TrimStart('.');
        while (trimmed.StartsWith('/'))
            trimmed = trimmed[1..];
        return Path.GetFullPath(Path.Combine(rootFull, trimmed));
    }

    internal static System.IO.Stream? OpenProjectFile(string path)
    {
        byte[]? bytes = VirtualFileSystem.TryReadAllBytes(path);
        bytes ??= File.Exists(path) ? File.ReadAllBytes(path) : null;
        return bytes is null ? null : new MemoryStream(bytes);
    }

    internal static string UriToPath(Uri uri) => uri.OriginalString.Replace('\\', '/');
}

public sealed class NoesisFontProvider(string projectRoot, string engineFontsRoot) : Noesis.FontProvider
{
    private readonly string[] _defaultFontFiles = Directory.Exists(engineFontsRoot)
        ? [.. Directory.EnumerateFiles(engineFontsRoot, "*.ttf"), .. Directory.EnumerateFiles(engineFontsRoot, "*.otf")]
        : [];

    private string PackFontsDirectory => Path.Combine(projectRoot, "Fonts");

    public void RegisterDefaultFonts()
    {
        foreach (string folder in new[] { "", "Fonts", "Ui/Fonts" })
        {
            Uri uri = new(folder, UriKind.RelativeOrAbsolute);
            foreach (string font in _defaultFontFiles)
                RegisterFont(uri, Path.GetFileName(font));
            foreach (string font in PackFontNames())
                RegisterFont(uri, font);
        }
    }

    private IEnumerable<string> PackFontNames()
    {
        if (!VirtualFileSystem.IsMounted)
            return [];
        string prefix = Path.GetFullPath(PackFontsDirectory);
        return VirtualFileSystem.EnumerateFiles()
            .Where(path => Path.GetDirectoryName(path)!.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            .Where(path => path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public override void ScanFolder(Uri folder)
    {
        string relative = Normalize(folder);
        foreach (string font in EnumerateProjectFonts(relative))
            RegisterFont(folder, font);
        foreach (string font in _defaultFontFiles)
            RegisterFont(folder, Path.GetFileName(font));
    }

    public override System.IO.Stream? OpenFont(Uri folder, string filename)
    {
        string relative = Normalize(folder);
        string projectPath = string.IsNullOrEmpty(relative)
            ? DirectoryXamlProvider.ResolveProjectPath(projectRoot, filename)
            : DirectoryXamlProvider.ResolveProjectPath(projectRoot, relative + "/" + filename);
        System.IO.Stream? projectStream = DirectoryXamlProvider.OpenProjectFile(projectPath);
        if (projectStream is not null)
            return projectStream;
        System.IO.Stream? packStream = DirectoryXamlProvider.OpenProjectFile(Path.Combine(PackFontsDirectory, filename));
        if (packStream is not null)
            return packStream;
        string enginePath = Path.Combine(engineFontsRoot, filename);
        return File.Exists(enginePath) ? new MemoryStream(File.ReadAllBytes(enginePath), writable: false) : null;
    }

    private static string Normalize(Uri folder) => DirectoryXamlProvider.UriToPath(folder).TrimStart('.', '/');

    private IEnumerable<string> EnumerateProjectFonts(string relative)
    {
        string directory = string.IsNullOrEmpty(relative)
            ? projectRoot
            : Path.Combine(projectRoot, relative);
        if (VirtualFileSystem.IsMounted)
        {
            string prefix = Path.GetFullPath(directory);
            return VirtualFileSystem.EnumerateFiles()
                .Where(path => Path.GetDirectoryName(path)!.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                .Where(path => path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        if (!Directory.Exists(directory))
            return [];
        return Directory.EnumerateFiles(directory, "*.ttf")
            .Concat(Directory.EnumerateFiles(directory, "*.otf"))
            .Select(Path.GetFileName)
            .OfType<string>()
            .ToList();
    }
}

public sealed class DirectoryTextureProvider(string root, NoesisUiSystem system) : Noesis.TextureProvider
{
    private readonly Dictionary<string, (ITexture Texture, Noesis.Texture Wrapper)> _textures = [];

    public override TextureInfo GetTextureInfo(Uri uri) => default;

    public override Noesis.Texture? LoadTexture(Uri uri)
    {
        string key = DirectoryXamlProvider.UriToPath(uri);
        if (_textures.TryGetValue(key, out (ITexture Texture, Noesis.Texture Wrapper) cached))
            return cached.Wrapper;
        string path = DirectoryXamlProvider.ResolveProjectPath(root, key);
        byte[]? bytes = VirtualFileSystem.TryReadAllBytes(path);
        bytes ??= File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (bytes is null)
            return null;
        ImageResult image = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
        system.LoadTextureBytes(image.Data, image.Width, image.Height, out ITexture texture);
        Noesis.Texture wrapper = new NoesisTextureWrapper(texture);
        _textures[key] = (texture, wrapper);
        return wrapper;
    }
}

file sealed class NoesisTextureWrapper(ITexture texture) : Noesis.Texture
{
    public override uint Width => texture.Width;
    public override uint Height => texture.Height;
    public override bool HasMipMaps => false;
    public override bool IsInverted => false;
    public override bool HasAlpha => true;
}
