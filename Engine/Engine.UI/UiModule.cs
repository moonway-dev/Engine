using System.Collections.Concurrent;
using Engine.Core;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.UI;

public sealed class UiModule : IUpdatableModule, IDisposable
{
    private readonly RhiModule _rhi;
    private readonly RendererModule _renderer;
    private readonly string _projectRoot;
    private readonly List<Engine.Scene.Scene> _scenes = [];
    private readonly List<DocumentEntry> _documents = [];
    private NoesisUiSystem? _system;
    private UiCompositeLayer? _layer;
    private ILogger? _log;
    private FileSystemWatcher? _watcher;
    private readonly ConcurrentQueue<string> _reloadQueue = [];
    private bool _initialized;
    private bool _disposed;

    public UiModule(RhiModule rhi, RendererModule renderer, string projectRoot)
    {
        _rhi = rhi;
        _renderer = renderer;
        _projectRoot = projectRoot;
    }

    public string Name => "UI";

    public bool Enabled { get; init; } = true;

    public bool PlayMode { get; set; }

    private bool _suspended;

    public void SetSuspended(bool suspended) => _suspended = suspended;

    public IGameUiLayer? Layer => _layer;

    public void Initialize(IEngineContext context)
    {
        if (_initialized || !Enabled)
            return;
        _log = context.Logging.CreateLogger("UI");
        ComponentRegistry.RegisterGlobal(() => new UIDocument(), "UI Document");
        _initialized = true;
        EnsureSystem();
    }

    public void AttachScene(Engine.Scene.Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (_scenes.Count == 1 && ReferenceEquals(_scenes[0], scene))
            return;
        _scenes.Clear();
        _scenes.Add(scene);
        for (int index = _documents.Count - 1; index >= 0; index--)
        {
            DocumentEntry entry = _documents[index];
            if (!ReferenceEquals(entry.Document.Scene, scene))
                DestroyEntry(entry);
        }
    }

    public void DetachScene(Engine.Scene.Scene scene) => _scenes.Remove(scene);

    public void Update(in FrameTime frameTime)
    {
        if (!_initialized || !Enabled || _disposed)
            return;
        EnsureSystem();
        if (_system is null || _layer is null)
            return;
        SyncDocuments();
        ProcessReloads();
        foreach (DocumentEntry entry in _documents)
        {
            bool active = entry.Document.IsActiveInHierarchy;
            entry.View.Visible = active;
            if (entry.LayoutPending)
            {
                entry.View.View.Update(frameTime.TotalTime);
                entry.LayoutPending = false;
            }
            else if (PlayMode && !_suspended && active)
            {
                entry.View.View.Update(frameTime.TotalTime);
            }
        }
    }

    private void EnsureSystem()
    {
        if (_system is not null || _disposed || !Enabled)
            return;
        IRHI? rhi = _rhi.Instance;
        if (rhi is null)
            return;
        try
        {
            _system = new NoesisUiSystem(
                rhi.Device,
                Path.Combine(VirtualFileSystem.IsMounted ? _projectRoot : AppContext.BaseDirectory, "Shaders"),
                _projectRoot,
                Path.Combine(_projectRoot, "Cache", "Shaders"),
                _log);
            _layer = new UiCompositeLayer(_system, _documents);
            _renderer.GameUi = _layer;
            StartWatcher();
        }
        catch (Exception exception)
        {
            _log?.Error($"UI initialization failed: {exception}");
            _system = null;
            _layer = null;
        }
    }

    private void StartWatcher()
    {
        if (_watcher is not null || VirtualFileSystem.IsMounted || !Directory.Exists(_projectRoot))
            return;
        try
        {
            _watcher = new FileSystemWatcher(_projectRoot, "*.xaml")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            };
            _watcher.Changed += OnXamlFileChanged;
            _watcher.Created += OnXamlFileChanged;
            _watcher.Renamed += OnXamlFileRenamed;
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher = null;
        }
    }

    private void OnXamlFileChanged(object? sender, FileSystemEventArgs args) => QueueReload(args.FullPath);

    private void OnXamlFileRenamed(object? sender, RenamedEventArgs args) => QueueReload(args.FullPath);

    private void QueueReload(string path)
    {
        if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            return;
        if (System.IO.Path.GetFullPath(path).StartsWith(System.IO.Path.Combine(_projectRoot, "Cache"), StringComparison.OrdinalIgnoreCase))
            return;
        _reloadQueue.Enqueue(path);
    }

    private void ProcessReloads()
    {
        if (_system is null || _layer is null || _reloadQueue.IsEmpty)
            return;
        for (int attempts = 0; attempts < 32 && _reloadQueue.TryDequeue(out string? path); attempts++)
        {
            if (!File.Exists(path) || (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalMilliseconds < 200)
            {
                _reloadQueue.Enqueue(path);
                continue;
            }
            string source = System.IO.Path.GetRelativePath(_projectRoot, path).Replace(System.IO.Path.DirectorySeparatorChar, '/');
            _system.InvalidateXaml(source);
            foreach (DocumentEntry entry in _documents.ToArray())
            {
                if (!string.Equals(entry.Source, source, StringComparison.OrdinalIgnoreCase))
                    continue;
                ReloadEntry(entry);
            }
        }
    }

    private void ReloadEntry(DocumentEntry entry)
    {
        if (_system is null || _layer is null)
            return;
        (uint width, uint height) = _layer.CurrentSize;
        if (width == 0 || height == 0)
            return;
        NoesisUiView? replacement;
        try
        {
            replacement = _system.CreateView(entry.Source, width, height);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"[UI] Hot reload of '{entry.Source}' failed: {exception.Message}");
            return;
        }
        NoesisUiView previous = entry.View;
        entry.View = replacement;
        entry.Backend = new UiDocumentBackend(replacement.View.Content!);
        entry.Document.Backend = entry.Backend;
        replacement.Visible = entry.Document.IsActiveInHierarchy;
        replacement.View.SetSize((int)width, (int)height);
        entry.LayoutPending = true;
        _system.DestroyView(previous);
    }

    private void SyncDocuments()
    {
        List<UIDocument> current = [];
        foreach (Engine.Scene.Scene scene in _scenes)
        {
            foreach (GameObject gameObject in scene.EnumerateHierarchy())
            {
                if (!gameObject.IsActiveInHierarchy)
                    continue;
                foreach (Component component in gameObject.Components)
                {
                    if (component is UIDocument document)
                        current.Add(document);
                }
            }
        }
        current.Sort(static (left, right) => left.SortOrder.CompareTo(right.SortOrder));

        for (int index = _documents.Count - 1; index >= 0; index--)
        {
            DocumentEntry entry = _documents[index];
            if (!current.Contains(entry.Document) || !VirtualFileSystem.Exists(DocumentPath(entry.Document.XamlSource)))
                DestroyEntry(entry);
        }
        foreach (UIDocument document in current)
        {
            string source = document.XamlSource;
            DocumentEntry? entry = _documents.FirstOrDefault(candidate => ReferenceEquals(candidate.Document, document));
            if (entry is not null && entry.Source != source)
            {
                DestroyEntry(entry);
                entry = null;
            }
            if (entry is null)
            {
                entry = CreateEntry(document);
                if (entry is null)
                    continue;
                int position = _documents.Count;
                for (int index = 0; index < _documents.Count; index++)
                {
                    if (_documents[index].Document.SortOrder > document.SortOrder)
                    {
                        position = index;
                        break;
                    }
                }
                _documents.Insert(position, entry);
            }
        }
    }

    private DocumentEntry? CreateEntry(UIDocument document)
    {
        if (_system is null || _layer is null)
            return null;
        string source = document.XamlSource;
        try
        {
            (uint width, uint height) = _layer.CurrentSize;
            NoesisUiView view = _system.CreateView(source, width, height);
            DocumentEntry entry = new(document, source)
            {
                View = view,
                Backend = new UiDocumentBackend(view.View.Content!),
            };
            entry.View.Visible = document.IsActiveInHierarchy;
            document.Backend = entry.Backend;
            return entry;
        }
        catch (Exception exception)
        {
            _log?.Warning($"UI document '{source}' failed to load: {exception.Message}");
            return null;
        }
    }

    private void DestroyEntry(DocumentEntry entry)
    {
        entry.Document.Backend = null;
        _documents.Remove(entry);
        entry.View.Dispose();
    }

    private string DocumentPath(string source) => Path.Combine(_projectRoot, source.Replace('\\', '/'));

    public void Shutdown()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnXamlFileChanged;
            _watcher.Created -= OnXamlFileChanged;
            _watcher.Renamed -= OnXamlFileRenamed;
            _watcher.Dispose();
            _watcher = null;
        }
        foreach (DocumentEntry entry in _documents.ToArray())
        {
            entry.Document.Backend = null;
            entry.View.Dispose();
        }
        _documents.Clear();
        _scenes.Clear();
        _layer = null;
        _system?.Dispose();
        _system = null;
        _renderer.GameUi = null;
        _initialized = false;
    }

    public void Dispose() => Shutdown();

    internal void NotifyLayerResized(uint width, uint height)
    {
        foreach (DocumentEntry entry in _documents)
            entry.View.View.SetSize((int)width, (int)height);
    }
}

internal sealed class DocumentEntry(UIDocument document, string source)
{
    public UIDocument Document { get; } = document;
    public string Source { get; } = source;
    public NoesisUiView View { get; set; } = null!;
    public UiDocumentBackend Backend { get; set; } = null!;
    public bool LayoutPending { get; set; } = true;
}

internal sealed class UiCompositeLayer : IGameUiLayer
{
    private readonly NoesisUiSystem _system;
    private readonly List<DocumentEntry> _documents;
    private ITexture? _color;
    private uint _width;
    private uint _height;
    private bool _rendered;

    public UiCompositeLayer(NoesisUiSystem system, List<DocumentEntry> documents)
    {
        _system = system;
        _documents = documents;
    }

    public bool Enabled => true;

    public ITexture Color => _color
        ?? throw new InvalidOperationException("Game UI layer has not been resized.");

    public ImageLayout CurrentLayout => _rendered ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined;

    public (uint Width, uint Height) CurrentSize => (_width, _height);

    public void Resize(uint width, uint height)
    {
        if (_color is not null && _width == width && _height == height)
            return;
        ITexture replacement = _system.RenderDevice.CreateRenderTargetColor(width, height);
        _color?.Dispose();
        _color = replacement;
        _width = width;
        _height = height;
        _rendered = false;
        foreach (DocumentEntry entry in _documents)
        {
            entry.View.View.SetSize((int)width, (int)height);
            entry.LayoutPending = true;
        }
    }

    public void RenderOffscreen(ICommandBuffer commandBuffer)
    {
        if (_color is null)
            return;
        NoesisRenderDevice device = _system.RenderDevice;
        device.BeginFrame(commandBuffer);
        try
        {
            foreach (DocumentEntry entry in _documents)
            {
                if (!entry.View.Visible)
                    continue;
                entry.View.View.Renderer.UpdateRenderTree();
                entry.View.View.Renderer.RenderOffscreen();
            }
        }
        finally
        {
            device.EndFrame();
        }
    }

    public void RenderOnscreen(ICommandBuffer commandBuffer)
    {
        if (_color is null)
            return;
        NoesisRenderDevice device = _system.RenderDevice;
        device.BeginExternalPass(commandBuffer, _color);
        try
        {
            foreach (DocumentEntry entry in _documents)
            {
                if (!entry.View.Visible)
                    continue;
                entry.View.View.Renderer.Render(true, false);
            }
        }
        finally
        {
            device.EndExternalPass();
        }
        _rendered = true;
    }
}

