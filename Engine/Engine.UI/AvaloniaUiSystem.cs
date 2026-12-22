using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Engine.Core;

namespace Engine.UI;

public delegate void UiFrameConsumer(ReadOnlySpan<byte> pixels);

public sealed class AvaloniaUiSystem : IDisposable
{
    private static readonly object Gate = new();
    private static bool _bootstrapped;

    internal static Dispatcher? Dispatcher { get; private set; }

    private string _projectRoot;
    private readonly ILogger? _log;
    private readonly Panel _host = new();
    private readonly Panel _overlayHost = new();
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly object _frameLock = new();
    private readonly bool _ownsThread;
    private CancellationTokenSource? _stop;
    private Thread? _thread;
    private Exception? _startupError;
    private Window? _window;
    private byte[] _front = [];
    private byte[] _back = [];
    private int _frontLength;
    private bool _frontReady;
    private int _frameRequests;
    private int _pumpRequests;
    private int _rendering;
    private bool _disposed;

    public AvaloniaUiSystem(string projectRoot, ILogger? log = null)
    {
        _projectRoot = Path.GetFullPath(projectRoot);
        _log = log;
        _ownsThread = Avalonia.Application.Current is null;
        if (_ownsThread)
        {
            _stop = new CancellationTokenSource();
            _thread = new Thread(RunThread)
            {
                IsBackground = true,
                Name = "Avalonia UI",
            };
            _thread.Start();
            _ready.Wait();
            if (_startupError is not null)
                throw new InvalidOperationException($"Avalonia UI thread failed to start: {_startupError.Message}", _startupError);
        }
        else
        {
            Bootstrap();
            UiDispatcher.Invoke(CreateWindow);
        }
    }

    public void SetProjectRoot(string projectRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectRoot);
        string root = Path.GetFullPath(projectRoot);
        UiDispatcher.Invoke(() => _projectRoot = root);
    }

    public uint Width { get; private set; }

    public uint Height { get; private set; }

    public TopLevel? Target => _window;

    public bool FramePending => Volatile.Read(ref _frameRequests) > 0 || Volatile.Read(ref _rendering) > 0;

    public static void Bootstrap()
    {
        lock (Gate)
        {
            if (_bootstrapped)
            {
                Dispatcher ??= Avalonia.Threading.Dispatcher.UIThread;
                return;
            }
            if (Avalonia.Application.Current is not null)
            {
                _bootstrapped = true;
                Dispatcher = Avalonia.Threading.Dispatcher.UIThread;
                return;
            }
            AppBuilder.Configure<EngineUiApplication>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .UseSkia()
                .WithInterFont()
                .SetupWithoutStarting();
            _bootstrapped = true;
            Dispatcher = Avalonia.Threading.Dispatcher.UIThread;
        }
    }

    private void RunThread()
    {
        UiDispatcher.UiThreadId = Environment.CurrentManagedThreadId;
        try
        {
            Bootstrap();
            CreateWindow();
        }
        catch (Exception exception)
        {
            _startupError = exception;
            _ready.Set();
            return;
        }
        UiDispatcher.Waker = Wake;
        UiDispatcher.ErrorSink = exception => _log?.Error($"Avalonia UI command failed: {exception}");
        _ready.Set();
        CancellationToken token = _stop!.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                _wake.Wait(50, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            _wake.Reset();
            try
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                UiDispatcher.Drain();
                if (Interlocked.Exchange(ref _pumpRequests, 0) != 0)
                    PumpCore();
                if (Interlocked.Exchange(ref _frameRequests, 0) != 0)
                {
                    Interlocked.Increment(ref _rendering);
                    try
                    {
                        PumpCore();
                        PublishFrame();
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _rendering);
                    }
                }
            }
            catch (Exception exception)
            {
                _log?.Error($"Avalonia UI loop failed: {exception}");
            }
        }
    }

    private void Wake() => _wake.Set();

    private void CreateWindow()
    {
        Grid root = new();
        root.Children.Add(_host);
        root.Children.Add(_overlayHost);
        _window = new Window
        {
            Background = null,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            ShowActivated = false,
            Width = 1,
            Height = 1,
            Content = root,
        };
        _window.Show();
        PumpCore();
        _log?.Information("Avalonia UI initialized");
    }

    public void SetSize(uint width, uint height)
    {
        if (width == 0 || height == 0 || (Width == width && Height == height))
            return;
        Width = width;
        Height = height;
        UiDispatcher.Invoke(() =>
        {
            if (_window is not { } window)
                return;
            window.Width = width;
            window.Height = height;
            if (!_ownsThread)
                PumpCore();
        });
    }

    public AvaloniaUiView CreateView(string source)
    {
        return UiDispatcher.Invoke(() =>
        {
            Control root = LoadDocument(source);
            RenderOptions.SetTextRenderingMode(root, TextRenderingMode.Antialias);
            return new AvaloniaUiView(root, source);
        });
    }

    internal void InsertView(AvaloniaUiView view, int index)
    {
        UiDispatcher.Post(() =>
        {
            Control root = view.PresentationRoot;
            if (root.Parent is Panel parent)
                parent.Children.Remove(root);
            _host.Children.Insert(Math.Clamp(index, 0, _host.Children.Count), root);
        });
    }

    public AvaloniaUiView CreateViewFromResource(string resourceName, string baseUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUri);
        return UiDispatcher.Invoke(() =>
        {
            Control root = LoadDocumentResource(resourceName, baseUri);
            RenderOptions.SetTextRenderingMode(root, TextRenderingMode.Antialias);
            return new AvaloniaUiView(root, resourceName);
        });
    }

    internal void InsertOverlayView(AvaloniaUiView view)
    {
        UiDispatcher.Post(() =>
        {
            if (view.Root.Parent is Panel parent)
                parent.Children.Remove(view.Root);
            _overlayHost.Children.Add(view.Root);
        });
    }

    public void RequestFrame()
    {
        if (!_ownsThread)
        {
            if (Interlocked.Exchange(ref _frameRequests, 1) != 0)
                return;
            UiDispatcher.Post(() =>
            {
                try
                {
                    if (!_disposed)
                    {
                        PumpCore();
                        PublishFrame();
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _frameRequests, 0);
                }
            });
            return;
        }
        Interlocked.Increment(ref _frameRequests);
        Wake();
    }

    public bool ConsumeLatestFrame(UiFrameConsumer consume)
    {
        ArgumentNullException.ThrowIfNull(consume);
        lock (_frameLock)
        {
            if (!_frontReady)
                return false;
            consume(_front.AsSpan(0, _frontLength));
            _frontReady = false;
            return true;
        }
    }

    private void PublishFrame()
    {
        byte[]? pixels = CaptureCore(out int length);
        if (pixels is null)
            return;
        lock (_frameLock)
        {
            (_front, _back) = (_back, _front);
            _frontLength = length;
            _frontReady = true;
        }
    }

    public void Pump()
    {
        if (!_ownsThread)
        {
            UiDispatcher.Invoke(PumpCore);
            return;
        }
        Interlocked.Increment(ref _pumpRequests);
        Wake();
    }

    private void PumpCore()
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    public ReadOnlySpan<byte> Capture()
    {
        if (UiDispatcher.CheckAccess())
            return CaptureSpan();
        byte[]? pixels = null;
        int length = 0;
        UiDispatcher.Invoke(() =>
        {
            pixels = CaptureCore(out length);
        });
        return pixels is null ? default : pixels.AsSpan(0, length);
    }

    private ReadOnlySpan<byte> CaptureSpan()
    {
        byte[]? pixels = CaptureCore(out int length);
        return pixels is null ? default : pixels.AsSpan(0, length);
    }

    private byte[]? CaptureCore(out int length)
    {
        length = 0;
        if (_window is null)
            return null;
        WriteableBitmap? frame = _window.CaptureRenderedFrame();
        if (frame is null)
            return null;
        PixelSize size = frame.PixelSize;
        int stride = size.Width * 4;
        int total = stride * size.Height;
        if (total == 0)
            return null;
        if (_back.Length < total)
            _back = new byte[total];
        unsafe
        {
            fixed (byte* pointer = _back)
                frame.CopyPixels(new PixelRect(0, 0, size.Width, size.Height), (nint)pointer, total, stride);
        }
        if (frame.Format != PixelFormat.Rgba8888)
        {
            Span<uint> words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(_back.AsSpan(0, total));
            for (int index = 0; index < words.Length; index++)
            {
                uint value = words[index];
                words[index] = (value & 0xFF00FF00u) | ((value & 0x000000FFu) << 16) | ((value >> 16) & 0x000000FFu);
            }
        }
        length = total;
        return _back;
    }

    private Control LoadDocument(string source)
    {
        if (CompiledUiDocuments.TryCreate(source, out Control? control))
            return control!;
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            throw new InvalidOperationException($"UI document '{source}' was not compiled into the Player.");
#if ENGINE_NATIVE_AOT
        throw new InvalidOperationException($"UI document '{source}' was not compiled into the Player.");
#else
        byte[]? bytes = ProjectPaths.ReadAllBytes(_projectRoot, source)
            ?? throw new InvalidOperationException($"UI document '{source}' was not found in '{_projectRoot}'.");
        string xaml = ExpandIncludes(Encoding.UTF8.GetString(bytes), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source });
        object? loaded = AvaloniaRuntimeXamlLoader.Load(
            xaml,
            localAssembly: typeof(AvaloniaUiSystem).Assembly,
            uri: new Uri(ProjectPaths.Resolve(_projectRoot, source)));
        return loaded as Control
            ?? throw new InvalidOperationException($"UI document '{source}' did not load as a control.");
#endif
    }

    private string ExpandIncludes(string xaml, HashSet<string> stack)
    {
        return System.Text.RegularExpressions.Regex.Replace(xaml, @"<\?include\s+([^?\s]+)\s*\?>", match =>
        {
            string source = match.Groups[1].Value;
            if (!stack.Add(source))
                throw new InvalidOperationException($"Circular UI include: '{source}'.");
            byte[] bytes = ProjectPaths.ReadAllBytes(_projectRoot, source)
                ?? throw new InvalidOperationException($"UI include '{source}' was not found.");
            string result = ExpandIncludes(Encoding.UTF8.GetString(bytes), stack);
            stack.Remove(source);
            return result;
        });
    }

    private static Control LoadDocumentResource(string resourceName, string baseUri)
    {
        if (resourceName == "Engine.UI.Splash.Splash.xaml")
            return new SplashView();
        if (CompiledUiDocuments.TryCreate(resourceName, out Control? compiled))
            return compiled!;
#if ENGINE_NATIVE_AOT
        throw new InvalidOperationException($"UI resource '{resourceName}' was not compiled into the Player.");
#else
        Assembly assembly = typeof(AvaloniaUiSystem).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException(
                $"UI resource '{resourceName}' was not found in '{assembly.GetName().Name}'.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        string xaml = reader.ReadToEnd();
        object? loaded = AvaloniaRuntimeXamlLoader.Load(
            xaml,
            localAssembly: assembly,
            uri: new Uri(baseUri));
        return loaded as Control
            ?? throw new InvalidOperationException($"UI resource '{resourceName}' did not load as a control.");
#endif
    }

    private void Teardown()
    {
        _host.Children.Clear();
        _overlayHost.Children.Clear();
        if (_window is not { } window)
            return;
        window.Content = null;
        window.Close();
        _window = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_ownsThread)
        {
            if (_startupError is null && _thread is { IsAlive: true })
            {
                try
                {
                    UiDispatcher.Invoke(Teardown);
                }
                catch (Exception)
                {
                }
            }
            UiDispatcher.Waker = null;
            UiDispatcher.ErrorSink = null;
            _stop?.Cancel();
            _wake.Set();
            _thread?.Join(2000);
            _thread = null;
            _stop?.Dispose();
            _stop = null;
        }
        else
        {
            UiDispatcher.Invoke(Teardown);
        }
        _ready.Dispose();
        _wake.Dispose();
        lock (_frameLock)
        {
            _front = [];
            _back = [];
            _frontLength = 0;
            _frontReady = false;
        }
        Width = 0;
        Height = 0;
    }
}

internal static class UiDispatcher
{
    private const int MaxRenderPassRetries = 240;
    private static readonly System.Collections.Concurrent.ConcurrentQueue<Command> Commands = new();
    private static readonly List<Command> Retries = [];
    private static readonly object RetryGate = new();

    public static Action? Waker { get; set; }

    public static Action<Exception>? ErrorSink { get; set; }

    private static int _uiThreadId;

    public static int UiThreadId
    {
        get => Volatile.Read(ref _uiThreadId);
        set => Volatile.Write(ref _uiThreadId, value);
    }

    public static bool CheckAccess()
    {
        int threadId = Volatile.Read(ref _uiThreadId);
        return threadId != 0
            ? Environment.CurrentManagedThreadId == threadId
            : AvaloniaUiSystem.Dispatcher?.CheckAccess() ?? false;
    }

    internal static void Drain()
    {
        lock (RetryGate)
        {
            if (Retries.Count > 0)
            {
                foreach (Command retry in Retries)
                    Commands.Enqueue(retry);
                Retries.Clear();
            }
        }
        while (Commands.TryDequeue(out Command? command))
        {
            try
            {
                command.Action();
                command.Done?.Set();
            }
            catch (Exception exception) when (IsRenderPassConflict(exception) && command.Retries++ < MaxRenderPassRetries)
            {
                lock (RetryGate)
                    Retries.Add(command);
                Waker?.Invoke();
            }
            catch (Exception exception)
            {
                command.Error = exception;
                command.Done?.Set();
                if (command.Done is null)
                    ErrorSink?.Invoke(exception);
            }
        }
    }

    private static bool IsRenderPassConflict(Exception exception) =>
        exception is InvalidOperationException
        && exception.Message.Contains("render pass", StringComparison.OrdinalIgnoreCase);

    private static void Enqueue(Action action)
    {
        Commands.Enqueue(new Command(action));
        Waker?.Invoke();
    }

    private static void Enqueue(Command command)
    {
        Commands.Enqueue(command);
        Waker?.Invoke();
    }

    public static void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (CheckAccess())
        {
            try
            {
                action();
            }
            catch (Exception exception) when (IsRenderPassConflict(exception))
            {
                Enqueue(new Command(action) { Retries = 1 });
            }
            return;
        }
        Enqueue(action);
    }

    public static void Invoke(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (CheckAccess())
        {
            action();
            return;
        }
        using ManualResetEventSlim done = new(false);
        Command command = new(action) { Done = done };
        Enqueue(command);
        done.Wait();
        if (command.Error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(command.Error).Throw();
    }

    private sealed class Command(Action action)
    {
        public Action Action { get; } = action;

        public ManualResetEventSlim? Done { get; init; }

        public Exception? Error { get; set; }

        public int Retries { get; set; }
    }

    public static T Invoke<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        T result = default!;
        Invoke((Action)(() => result = function()));
        return result;
    }
}

internal sealed class EngineUiApplication : Avalonia.Application
{
}

public sealed class AvaloniaUiView : IDisposable
{
    private bool _disposed;
    private Panel? _detachedParent;
    private int _detachedIndex;

    internal AvaloniaUiView(Control root, string xamlPath)
    {
        Root = root;
        PresentationRoot = root;
        XamlPath = xamlPath;
    }

    public Control Root { get; }

    public string XamlPath { get; }

    internal Control PresentationRoot { get; private set; }

    internal void ConfigureLayout(float scale, int width = 0, int height = 0)
    {
        if (scale == 1f && (width <= 0 || height <= 0))
            return;
        UiDispatcher.Invoke(() =>
        {
            Control root = Root;
            if (scale != 1f)
                root = new LayoutTransformControl { Child = root, LayoutTransform = new ScaleTransform(scale, scale) };
            if (width > 0 && height > 0)
                root = new Viewbox { Stretch = Stretch.Uniform, Child = new Border { Width = width, Height = height, Child = root } };
            PresentationRoot = root;
        });
    }

    internal void Detach()
    {
        UiDispatcher.Invoke(() =>
        {
            if (PresentationRoot.Parent is Panel parent)
            {
                _detachedParent = parent;
                _detachedIndex = parent.Children.IndexOf(PresentationRoot);
                parent.Children.Remove(PresentationRoot);
            }
        });
    }

    internal void Attach()
    {
        UiDispatcher.Invoke(() =>
        {
            if (_detachedParent is { } parent && PresentationRoot.Parent is null)
                parent.Children.Insert(Math.Clamp(_detachedIndex, 0, parent.Children.Count), PresentationRoot);
            _detachedParent = null;
        });
    }

    public bool Visible
    {
        get => PresentationRoot.IsVisible;
        set
        {
            bool target = value;
            UiDispatcher.Post(() => PresentationRoot.IsVisible = target);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        UiDispatcher.Post(() =>
        {
            if (PresentationRoot.Parent is Panel panel)
                panel.Children.Remove(PresentationRoot);
            Root.DataContext = null;
        });
    }
}
