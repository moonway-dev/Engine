using System.Collections.Concurrent;
using Avalonia;
using Engine.Assets;
using Engine.Core;
using Engine.Mathematics;
using Engine.Platform;
using Engine.RHI;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.UI;

public sealed partial class UiModule : IUpdatableModule, IDisposable
{
    private readonly RhiModule _rhi;
    private readonly RendererModule _renderer;
    private string _projectRoot;
    private readonly List<Engine.Scene.Scene> _scenes = [];
    private readonly List<DocumentEntry> _documents = [];
    private readonly List<UiOverlayDocument> _overlays = [];
    private readonly ConcurrentQueue<string> _reloadQueue = [];
    private AvaloniaUiSystem? _system;
    private UiCompositeLayer? _layer;
    private AvaloniaInputRouter? _input;
    private IWindow? _window;
    private ILogger? _log;
    private FileSystemWatcher? _watcher;
    private bool _initialized;
    private bool _disposed;
    private bool _needsCapture = true;
    private float _captureCooldown;
    private uint _systemWidth;
    private uint _systemHeight;
    private bool _suspended;
    private bool _playMode;
    private ProjectRootChange? _projectRootChange;

    public UiModule(RhiModule rhi, RendererModule renderer, string projectRoot)
    {
        _rhi = rhi;
        _renderer = renderer;
        _projectRoot = Path.GetFullPath(projectRoot);
    }

    public string Name => "UI";

    public bool Enabled { get; init; } = true;

    public bool PlayMode
    {
        get => _playMode;
        set
        {
            if (_playMode == value)
                return;
            _playMode = value;
            _needsCapture = true;
        }
    }

    public void SetProjectRoot(string projectRoot)
    {
        using ProjectRootChange change = PrepareProjectRoot(projectRoot);
        change.Commit();
        change.FinalizeChange();
    }

    public ProjectRootChange PrepareProjectRoot(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_projectRootChange is not null)
            throw new InvalidOperationException("A UI project root change is already in progress.");
        return _projectRootChange = new ProjectRootChange(this, Path.GetFullPath(projectRoot));
    }

    public sealed class ProjectRootChange : IDisposable
    {
        private readonly UiModule _owner;
        private readonly string _newRoot;
        private readonly string _oldRoot;
        private DocumentEntry[] _oldDocuments = [];
        private Engine.Scene.Scene[] _oldScenes = [];
        private (UiOverlayDocument Overlay, AvaloniaDocumentBackend Backend)[] _oldOverlays = [];
        private string[] _oldReloads = [];
        private FileSystemWatcher? _oldWatcher;
        private bool _committed;
        private bool _finished;

        internal ProjectRootChange(UiModule owner, string root)
        {
            _owner = owner;
            _newRoot = root;
            _oldRoot = owner._projectRoot;
        }

        public void Commit()
        {
            if (_finished || _committed)
                throw new InvalidOperationException("UI project root change is not pending.");
            _oldDocuments = _owner._documents.ToArray();
            _oldScenes = _owner._scenes.ToArray();
            _oldOverlays = _owner._overlays.Select(overlay => (overlay, overlay.Backend)).ToArray();
            _oldReloads = _owner._reloadQueue.ToArray();
            _oldWatcher = _owner._watcher;
            _committed = true;
            try
            {
                _owner._watcher = null;
                if (_oldWatcher is not null)
                    _oldWatcher.EnableRaisingEvents = false;
                _owner._reloadQueue.Clear();
                for (int index = _oldDocuments.Length - 1; index >= 0; index--)
                    _oldDocuments[index].View.Detach();
                _owner._documents.Clear();
                _owner.InvalidatePanels();
                _owner._projectRoot = _newRoot;
                _owner._system?.SetProjectRoot(_newRoot);
                foreach (UiOverlayDocument overlay in _owner._overlays)
                    overlay.SetProjectRoot(_newRoot);
                if (_owner._system is not null)
                    _owner.StartWatcher();
                _owner._needsCapture = true;
            }
            catch
            {
                Rollback();
                throw;
            }
        }

        public void Rollback()
        {
            if (_finished)
                return;
            if (_committed)
            {
                _owner.StopWatcher();
                foreach (DocumentEntry entry in _owner._documents.ToArray())
                    if (!_oldDocuments.Contains(entry))
                        _owner.DestroyEntry(entry);
                _owner.InvalidatePanels();
                _owner._projectRoot = _oldRoot;
                _owner._system?.SetProjectRoot(_oldRoot);
                foreach (var (overlay, backend) in _oldOverlays)
                    overlay.RestoreBackend(backend);
                _owner._scenes.Clear();
                _owner._scenes.AddRange(_oldScenes);
                _owner._documents.Clear();
                foreach (DocumentEntry entry in _oldDocuments)
                {
                    _owner._documents.Add(entry);
                    entry.Document.Backend = entry.Backend;
                    entry.View.Attach();
                }
                _owner._reloadQueue.Clear();
                foreach (string path in _oldReloads)
                    _owner._reloadQueue.Enqueue(path);
                _owner._watcher = _oldWatcher;
                if (_oldWatcher is not null)
                    _oldWatcher.EnableRaisingEvents = true;
                _owner._needsCapture = true;
            }
            _finished = true;
            _owner._projectRootChange = null;
        }

        public void FinalizeChange()
        {
            if (_finished || !_committed)
                throw new InvalidOperationException("UI project root change has not been committed.");
            _finished = true;
            _owner._projectRootChange = null;
            try
            {
                foreach (DocumentEntry entry in _oldDocuments)
                {
                    if (ReferenceEquals(entry.Document.Backend, entry.Backend))
                        entry.Document.Backend = null;
                    entry.Dispose();
                }
            }
            finally
            {
                _oldWatcher?.Dispose();
            }
        }

        public void Dispose() => Rollback();
    }

    public void SetSuspended(bool suspended)
    {
        if (_suspended == suspended)
            return;
        _suspended = suspended;
        _needsCapture = true;
    }

    public IGameUiLayer? Layer => _layer;

    public (Vector2 Minimum, Vector2 Size)? InputViewport { get; set; }

    public bool InputFocused { get; set; } = true;

    public float CaptureInterval { get; set; } = 1f / 30f;

    private static float ConfiguredCaptureInterval()
    {
        string? value = Environment.GetEnvironmentVariable("ENGINE_UICAPTURE");
        return float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float seconds)
            && seconds > 0f && seconds < 1f
            ? seconds
            : 1f / 30f;
    }

    public void Initialize(IEngineContext context)
    {
        if (_initialized || !Enabled)
            return;
        _log = context.Logging.CreateLogger("UI");
        CaptureInterval = ConfiguredCaptureInterval();
        ComponentRegistry.RegisterGlobal(() => new UIDocument(), "UI Document");
        if (context.Services.TryResolve<IWindow>(out IWindow window))
            _window = window;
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
            if (entry.Document.Owner is not { } owner || !ReferenceEquals(owner.Scene, scene))
                DestroyEntry(entry);
        }
    }

    public void DetachScene(Engine.Scene.Scene scene)
    {
        if (!_scenes.Remove(scene))
            return;
        for (int index = _documents.Count - 1; index >= 0; index--)
        {
            DocumentEntry entry = _documents[index];
            if (entry.Document.Owner is { } owner && ReferenceEquals(owner.Scene, scene))
                DestroyEntry(entry);
        }
    }

    public UiOverlayDocument? ShowOverlay(string resourceName, string baseUri, int sortOrder = 0)
    {
        if (!_initialized || !Enabled || _disposed)
            return null;
        EnsureSystem();
        if (_system is null || _layer is null)
            return null;
        AvaloniaUiView view;
        AvaloniaDocumentBackend backend;
        try
        {
            view = _system.CreateViewFromResource(resourceName, baseUri);
            backend = new AvaloniaDocumentBackend(view.Root, _projectRoot);
        }
        catch (Exception exception)
        {
            _log?.Warning($"UI overlay '{resourceName}' failed to load: {exception.Message}");
            return null;
        }
        UiOverlayDocument overlay = new(backend, view, resourceName, sortOrder, ReleaseOverlay) { Visible = true };
        _overlays.Add(overlay);
        _system.InsertOverlayView(view);
        EnsureLayerSize();
        _needsCapture = true;
        return overlay;
    }

    private void ReleaseOverlay(UiOverlayDocument overlay)
    {
        _overlays.Remove(overlay);
        _needsCapture = true;
    }

    private void EnsureLayerSize()
    {
        if (_layer is null || _window is null)
            return;
        (uint width, uint height) = _layer.CurrentSize;
        if (width != 0 && height != 0)
            return;
        Size2D client = _window.ClientSize;
        if (client.Width > 0 && client.Height > 0)
            _layer.Resize((uint)client.Width, (uint)client.Height);
    }

    public void Update(in FrameTime frameTime)
    {
        if (!_initialized || !Enabled || _disposed)
            return;
        EnsureSystem();
        if (_system is null || _layer is null)
            return;
        SyncDocuments();
        ProcessReloads();
        UpdateWorldPanels(frameTime.UnscaledDeltaTime);
        if (_captureCooldown > 0f)
            _captureCooldown -= MathF.Max(frameTime.UnscaledDeltaTime, 0f);
        (uint width, uint height) = _layer.CurrentSize;
        if (width == 0 || height == 0)
            return;
        if (_systemWidth != width || _systemHeight != height)
        {
            _system.SetSize(width, height);
            _systemWidth = width;
            _systemHeight = height;
        }

        bool anyVisible = false;
        foreach (DocumentEntry entry in _documents)
        {
            if (entry.Surface is not null)
                continue;
            bool active = entry.Document.IsActiveInHierarchy;
            if (entry.View.Visible != active)
                _needsCapture = true;
            entry.View.Visible = active;
            anyVisible |= active;
        }
        foreach (UiOverlayDocument overlay in _overlays)
            anyVisible |= overlay.Visible;

        bool animating = _playMode && !_suspended;
        if (_input is not null)
        {
            _input.Target = _system.Target;
            _input.InputEnabled = animating && InputFocused && _window is { IsFocused: true };
        }

        _layer.Visible = anyVisible;
        _system.ConsumeLatestFrame(_layer.SetFrame);
        if (!anyVisible)
            return;
        bool dirty = _needsCapture || _layer.NeedsFrame;
        foreach (DocumentEntry entry in _documents)
            dirty |= entry.Surface is null && entry.Backend.Dirty;
        foreach (UiOverlayDocument overlay in _overlays)
            dirty |= overlay.Backend.Dirty;
        if (!dirty)
            return;
        bool smooth = false;
        foreach (DocumentEntry entry in _documents)
            smooth |= entry.Surface is null && entry.Backend.SmoothFramesRequested;
        foreach (UiOverlayDocument overlay in _overlays)
            smooth |= overlay.Backend.SmoothFramesRequested;
        if (_captureCooldown > 0f && !_needsCapture && !smooth)
            return;
        if (_system.FramePending)
            return;
        _system.RequestFrame();
        foreach (DocumentEntry entry in _documents)
            if (entry.Surface is null)
                entry.Backend.Dirty = false;
        foreach (UiOverlayDocument overlay in _overlays)
            overlay.Backend.Dirty = false;
        _needsCapture = false;
        _captureCooldown = CaptureInterval;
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
            _system = new AvaloniaUiSystem(_projectRoot, _log);
            _layer = new UiCompositeLayer(rhi.Device, (int)rhi.FramesInFlight);
            _renderer.GameUi = _layer;
            _renderer.WorldUiPanels = _worldPanels;
            if (_window is not null)
                _input = new AvaloniaInputRouter(_window, MapPointer) { AlternatePointer = MapWorldPointer };
            StartWatcher();
        }
        catch (Exception exception)
        {
            _log?.Error($"UI initialization failed: {exception}");
            _layer?.Dispose();
            _layer = null;
            _system?.Dispose();
            _system = null;
            _renderer.GameUi = null;
        }
    }

    private Point? MapPointer(Vector2 windowPosition)
    {
        if (_layer is null || _window is null)
            return null;
        (uint width, uint height) = _layer.CurrentSize;
        if (width == 0 || height == 0)
            return null;
        Vector2 minimum = Vector2.Zero;
        Vector2 size = new(_window.ClientSize.Width, _window.ClientSize.Height);
        if (InputViewport is { } viewport)
        {
            minimum = viewport.Minimum;
            size = viewport.Size;
        }
        if (size.X <= 0f || size.Y <= 0f)
            return null;
        Vector2 local = windowPosition - minimum;
        if (local.X < 0f || local.Y < 0f || local.X > size.X || local.Y > size.Y)
            return null;
        return new Point(local.X / size.X * width, local.Y / size.Y * height);
    }

    private void StartWatcher()
    {
        if (_watcher is not null || VirtualFileSystem.IsMounted || !Directory.Exists(_projectRoot))
            return;
        try
        {
            _watcher = new FileSystemWatcher(_projectRoot)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            };
            _watcher.Filters.Add("*.xaml");
            _watcher.Filters.Add("*.panel");
            _watcher.Changed += OnXamlFileChanged;
            _watcher.Deleted += OnXamlFileChanged;
            _watcher.Created += OnXamlFileChanged;
            _watcher.Renamed += OnXamlFileRenamed;
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher = null;
        }
    }

    private void OnXamlFileChanged(object? sender, FileSystemEventArgs args)
    {
        if (ReferenceEquals(sender, _watcher))
            QueueReload(args.FullPath);
    }

    private void OnXamlFileRenamed(object? sender, RenamedEventArgs args)
    {
        if (ReferenceEquals(sender, _watcher))
        {
            QueueReload(args.FullPath);
            if (args.OldFullPath.EndsWith(UiPanelSettings.Extension, StringComparison.OrdinalIgnoreCase))
                QueueReload(args.OldFullPath);
        }
    }

    private void QueueReload(string path)
    {
        if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(UiPanelSettings.Extension, StringComparison.OrdinalIgnoreCase))
            return;
        if (System.IO.Path.GetFullPath(path).StartsWith(System.IO.Path.Combine(_projectRoot, "Cache"), StringComparison.OrdinalIgnoreCase))
            return;
        _reloadQueue.Enqueue(path);
    }

    private void ProcessReloads()
    {
        if (_system is null || _reloadQueue.IsEmpty)
            return;
        for (int attempts = 0; attempts < 32 && _reloadQueue.TryDequeue(out string? path); attempts++)
        {
            bool panel = path.EndsWith(UiPanelSettings.Extension, StringComparison.OrdinalIgnoreCase);
            if (File.Exists(path) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalMilliseconds < 200)
            {
                _reloadQueue.Enqueue(path);
                continue;
            }
            if (panel)
            {
                InvalidatePanels();
                continue;
            }
            if (File.Exists(path))
                foreach (DocumentEntry entry in _documents.ToArray())
                    ReloadEntry(entry);
        }
    }

    private void ReloadEntry(DocumentEntry entry)
    {
        if (_system is null)
            return;
        int index = _documents.IndexOf(entry);
        if (index < 0)
            return;
        AvaloniaUiView replacement;
        try
        {
            replacement = _system.CreateView(entry.Source);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"[UI] Hot reload of '{entry.Source}' failed: {exception.Message}");
            return;
        }
        AvaloniaUiView previous = entry.View;
        entry.View = replacement;
        entry.Backend = new AvaloniaDocumentBackend(replacement.Root, _projectRoot);
        entry.Document.Backend = entry.Backend;
        replacement.Visible = entry.Document.IsActiveInHierarchy;
        previous.Dispose();
        AttachView(entry, index);
        _needsCapture = true;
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
            if (!current.Contains(entry.Document) || !DocumentExists(entry.Document.XamlSource))
                DestroyEntry(entry);
        }
        foreach (UIDocument document in current)
        {
            string source = document.XamlSource;
            DocumentEntry? entry = _documents.FirstOrDefault(candidate => ReferenceEquals(candidate.Document, document));
            UiPanelSettings settings = ResolvePanelSettings(document.PanelSettings);
            if (entry is not null && (entry.Source != source || entry.Settings != settings))
            {
                DestroyEntry(entry);
                entry = null;
            }
            if (entry is null)
            {
                entry = CreateEntry(document, settings);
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
                AttachView(entry, position);
            }
        }
    }

    private DocumentEntry? CreateEntry(UIDocument document, UiPanelSettings settings)
    {
        if (_system is null)
            return null;
        string source = document.XamlSource;
        DocumentEntry entry = new(document, source, settings);
        try
        {
            AvaloniaUiView view = _system.CreateView(source);
            entry.View = view;
            entry.Backend = new AvaloniaDocumentBackend(view.Root, _projectRoot);
            if (settings.Space == UiPanelSpace.WorldSpace && _rhi.Instance is { } rhi)
            {
                entry.Surface = new AvaloniaUiSystem(_projectRoot, _log);
                entry.Surface.SetSize((uint)settings.Width, (uint)settings.Height);
                entry.Layer = new UiCompositeLayer(rhi.Device, (int)rhi.FramesInFlight);
                entry.Layer.Resize((uint)settings.Width, (uint)settings.Height);
            }
            view.Visible = document.IsActiveInHierarchy;
            document.Backend = entry.Backend;
            _needsCapture = true;
            return entry;
        }
        catch (Exception exception)
        {
            entry.Dispose();
            _log?.Warning($"UI document '{source}' failed to load: {exception.Message}");
            return null;
        }
    }

    private void DestroyEntry(DocumentEntry entry)
    {
        _input?.ReleaseTarget(entry.Surface?.Target);
        entry.Document.Backend = null;
        _documents.Remove(entry);
        entry.Dispose();
        _needsCapture = true;
    }

    private bool DocumentExists(string source)
    {
        try
        {
            return VirtualFileSystem.Exists(ProjectPaths.Resolve(_projectRoot, source));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void StopWatcher()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnXamlFileChanged;
            _watcher.Deleted -= OnXamlFileChanged;
            _watcher.Created -= OnXamlFileChanged;
            _watcher.Renamed -= OnXamlFileRenamed;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    public void Shutdown()
    {
        _projectRootChange?.Rollback();
        StopWatcher();
        foreach (DocumentEntry entry in _documents.ToArray())
        {
            entry.Document.Backend = null;
            entry.Dispose();
        }
        _documents.Clear();
        foreach (UiOverlayDocument overlay in _overlays.ToArray())
            overlay.Dispose();
        _overlays.Clear();
        _scenes.Clear();
        _input?.Dispose();
        _input = null;
        _layer?.Dispose();
        _layer = null;
        _system?.Dispose();
        _system = null;
        InvalidatePanels();
        _renderer.WorldUiPanels = null;
        _renderer.GameUi = null;
        _initialized = false;
    }

    public void Dispose()
    {
        _disposed = true;
        Shutdown();
    }
}

internal sealed class DocumentEntry(UIDocument document, string source, UiPanelSettings settings) : IDisposable
{
    public UIDocument Document { get; } = document;
    public string Source { get; } = source;
    public UiPanelSettings Settings { get; } = settings;
    public AvaloniaUiView View { get; set; } = null!;
    public AvaloniaDocumentBackend Backend { get; set; } = null!;
    public AvaloniaUiSystem? Surface { get; set; }
    public UiCompositeLayer? Layer { get; set; }
    public bool NeedsCapture { get; set; }
    public float Cooldown { get; set; }

    public void Dispose()
    {
        View?.Dispose();
        Surface?.Dispose();
        Layer?.Dispose();
    }
}

public sealed class UiOverlayDocument : IDisposable
{
    private readonly Action<UiOverlayDocument> _release;
    private bool _visible;
    private bool _disposed;

    internal UiOverlayDocument(
        AvaloniaDocumentBackend backend,
        AvaloniaUiView view,
        string resourceName,
        int sortOrder,
        Action<UiOverlayDocument> release)
    {
        Backend = backend;
        View = view;
        ResourceName = resourceName;
        SortOrder = sortOrder;
        _release = release;
        Document = new UIDocument { XamlSource = resourceName };
        Document.Backend = backend;
    }

    public UIDocument Document { get; }

    public string ResourceName { get; }

    public int SortOrder { get; }

    public bool Visible
    {
        get => _visible;
        set
        {
            _visible = value;
            View.Visible = value;
        }
    }

    internal AvaloniaDocumentBackend Backend { get; private set; }

    internal AvaloniaUiView View { get; }

    internal void SetProjectRoot(string projectRoot)
    {
        Backend = new AvaloniaDocumentBackend(View.Root, projectRoot);
        Document.Backend = Backend;
    }

    internal void RestoreBackend(AvaloniaDocumentBackend backend)
    {
        Backend = backend;
        Document.Backend = backend;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _release(this);
        Document.Backend = null;
        View.Dispose();
    }
}

internal sealed class UiCompositeLayer : IGameUiLayer, IDisposable
{
    private readonly IDevice _device;
    private readonly int _framesInFlight;
    private ITexture? _color;
    private IBuffer[] _staging = [];
    private IBuffer? _pending;
    private uint _rowPitch;
    private int _stagingIndex;
    private uint _width;
    private uint _height;
    private ImageLayout _layout = ImageLayout.Undefined;
    private bool _frameReady;
    private bool _disposed;

    public UiCompositeLayer(IDevice device, int framesInFlight)
    {
        _device = device;
        _framesInFlight = Math.Max(1, framesInFlight);
    }

    public bool Enabled => true;

    public bool Visible { get; set; }

    public bool HasContent { get; private set; }

    public bool NeedsFrame { get; private set; }

    public ITexture Color => _color
        ?? throw new InvalidOperationException("Game UI layer has not been resized.");

    public ImageLayout CurrentLayout => _layout;

    public (uint Width, uint Height) CurrentSize => (_width, _height);

    public void Resize(uint width, uint height)
    {
        if (_color is not null && _width == width && _height == height)
            return;
        ReleaseResources();
        _width = width;
        _height = height;
        if (width == 0 || height == 0)
            return;
        _color = _device.CreateTexture(new TextureDescription
        {
            Extent = new Size2D((int)width, (int)height),
            Format = TextureFormat.R8G8B8A8UNorm,
            Usage = TextureUsage.Sampled | TextureUsage.TransferDestination,
        });
        _staging = new IBuffer[_framesInFlight];
        _rowPitch = TextureUploadValidation.AlignRowPitch(width, 4);
        for (int index = 0; index < _staging.Length; index++)
        {
            _staging[index] = _device.CreateBuffer(new BufferDescription
            {
                Size = (ulong)_rowPitch * height,
                Usage = BufferUsage.TransferSource,
                Memory = MemoryUsage.CpuToGpu,
            });
        }
        _layout = ImageLayout.Undefined;
        _frameReady = false;
        _pending = null;
        HasContent = false;
        NeedsFrame = true;
    }

    public void SetFrame(ReadOnlySpan<byte> pixels)
    {
        int expected = (int)(_width * _height * 4);
        if (_staging.Length == 0 || pixels.Length != expected)
            return;
        IBuffer buffer = _staging[_stagingIndex];
        _stagingIndex = (_stagingIndex + 1) % _staging.Length;
        unsafe
        {
            byte* destination = (byte*)buffer.Map();
            if (destination == null)
                return;
            int rowBytes = (int)_width * 4;
            if (_rowPitch == (uint)rowBytes)
            {
                pixels.CopyTo(new Span<byte>(destination, expected));
            }
            else
            {
                // Rows are stored at the 256-byte aligned pitch the backends use for buffer to image copies.
                for (int row = 0; row < (int)_height; row++)
                    pixels.Slice(row * rowBytes, rowBytes).CopyTo(new Span<byte>(destination + (nint)row * _rowPitch, rowBytes));
            }
            buffer.Unmap();
        }
        _pending = buffer;
        _frameReady = true;
        NeedsFrame = false;
    }

    public void Render(ICommandBuffer commandBuffer)
    {
        if (_color is null || !_frameReady || _pending is not { } staging)
            return;
        Transition(commandBuffer, ImageLayout.TransferDstOptimal,
            PipelineStages.FragmentShader, ResourceAccess.ShaderRead,
            PipelineStages.Transfer, ResourceAccess.TransferWrite);
        commandBuffer.CopyBufferToImage(staging, _color, 0);
        Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStages.Transfer, ResourceAccess.TransferWrite,
            PipelineStages.FragmentShader, ResourceAccess.ShaderRead);
        _pending = null;
        _frameReady = false;
        HasContent = true;
    }

    private void Transition(
        ICommandBuffer commandBuffer,
        ImageLayout target,
        PipelineStages sourceStages,
        ResourceAccess sourceAccess,
        PipelineStages destinationStages,
        ResourceAccess destinationAccess)
    {
        if (_color is null || _layout == target)
            return;
        commandBuffer.ImageBarrier(_color, _layout, target, sourceStages, sourceAccess, destinationStages, destinationAccess);
        _layout = target;
    }

    private void ReleaseResources()
    {
        _color?.Dispose();
        _color = null;
        foreach (IBuffer buffer in _staging)
            buffer.Dispose();
        _staging = [];
        _pending = null;
        _frameReady = false;
        _layout = ImageLayout.Undefined;
        HasContent = false;
        NeedsFrame = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ReleaseResources();
    }
}
