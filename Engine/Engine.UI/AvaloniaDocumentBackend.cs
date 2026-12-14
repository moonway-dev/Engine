using System.Collections;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Collections;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Engine.Scene;

namespace Engine.UI;

internal sealed class AvaloniaDocumentBackend : IUIDocumentBackend
{
    private readonly Control _root;
    private readonly string _projectRoot;
    private readonly Dictionary<string, (long Stamp, Bitmap? Image)> _images = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _dirty;
    private volatile bool _hasPointer;
    private volatile bool _pointerDown;
    private volatile float _pointerX;
    private volatile float _pointerY;
    private long _smoothUntil;

    public AvaloniaDocumentBackend(Control root, string projectRoot)
    {
        _root = root;
        _projectRoot = projectRoot;
        root.PointerMoved += OnPointerMoved;
        root.PointerPressed += OnPointerPressed;
        root.PointerReleased += OnPointerReleased;
        root.PointerExited += OnPointerExited;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs args) => TrackPointer(args);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        TrackPointer(args);
        if (args.GetCurrentPoint(_root).Properties.IsLeftButtonPressed)
            _pointerDown = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs args)
    {
        TrackPointer(args);
        _pointerDown = false;
    }

    private void OnPointerExited(object? sender, PointerEventArgs args)
    {
        if (!_pointerDown)
            _hasPointer = false;
    }

    private void TrackPointer(PointerEventArgs args)
    {
        Point position = args.GetPosition(_root);
        _pointerX = (float)position.X;
        _pointerY = (float)position.Y;
        _hasPointer = true;
    }

    public bool HasPointer => _hasPointer;

    public float PointerX => _pointerX;

    public float PointerY => _pointerY;

    public bool PointerDown => _pointerDown;

    public bool Dirty
    {
        get => _dirty;
        set => _dirty = value;
    }

    public bool SmoothFramesRequested => Environment.TickCount64 < _smoothUntil;

    public void RequestSmoothFrames(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds <= 0f)
            return;
        _smoothUntil = Math.Max(_smoothUntil, Environment.TickCount64 + (long)(seconds * 1000f));
    }

    public bool HasElement(string id) => UiDispatcher.Invoke(() => Find(id) is not null);

    public string? GetText(string id) => UiDispatcher.Invoke(() => Find(id) switch
    {
        TextBlock text => text.Text,
        TextBox input => input.Text,
        _ => null,
    });

    public void SetText(string id, string value) => UiDispatcher.Post(() =>
    {
        switch (Find(id))
        {
            case TextBlock text when text.Text != value:
                text.Text = value;
                _dirty = true;
                break;
            case TextBox input when input.Text != value:
                input.Text = value;
                _dirty = true;
                break;
        }
    });

    public void SetItemsSource(string id, IEnumerable? items) => UiDispatcher.Post(() =>
    {
        if (Find(id) is ItemsControl control && !ReferenceEquals(control.ItemsSource, items))
        {
            control.ItemsSource = items;
            _dirty = true;
        }
    });

    public void SetVisible(string id, bool visible) => UiDispatcher.Post(() =>
    {
        if (Find(id) is { IsVisible: var current } element && current != visible)
        {
            element.IsVisible = visible;
            _dirty = true;
        }
    });

    public bool IsVisible(string id) => UiDispatcher.Invoke(() => Find(id)?.IsVisible ?? false);

    public float? GetWidth(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not { } element || !double.IsFinite(element.Width))
            return (float?)null;
        return (float)element.Width;
    });

    public float? GetHeight(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not { } element || !double.IsFinite(element.Height))
            return (float?)null;
        return (float)element.Height;
    });

    public float? GetActualWidth(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not { } element || element.GetVisualRoot() is null)
            return (float?)null;
        return (float)element.Bounds.Width;
    });

    public float? GetActualHeight(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not { } element || element.GetVisualRoot() is null)
            return (float?)null;
        return (float)element.Bounds.Height;
    });

    public void SetWidth(string id, float width)
    {
        if (!IsLayoutSize(width))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is { Width: var current } element && !current.Equals(width))
            {
                element.Width = width;
                _dirty = true;
            }
        });
    }

    public void SetHeight(string id, float height)
    {
        if (!IsLayoutSize(height))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is { Height: var current } element && !current.Equals(height))
            {
                element.Height = height;
                _dirty = true;
            }
        });
    }

    public void SetSize(string id, float width, float height)
    {
        if (!IsLayoutSize(width) || !IsLayoutSize(height))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not { } element)
                return;
            if (element.Width.Equals(width) && element.Height.Equals(height))
                return;
            element.Width = width;
            element.Height = height;
            _dirty = true;
        });
    }

    public void SetPosition(string id, float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not { } element)
                return;
            if (Canvas.GetLeft(element).Equals(x) && Canvas.GetTop(element).Equals(y))
                return;
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            _dirty = true;
        });
    }

    public void SetMargin(string id, float left, float top, float right, float bottom)
    {
        if (!float.IsFinite(left) || !float.IsFinite(top) || !float.IsFinite(right) || !float.IsFinite(bottom))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not { } element)
                return;
            Thickness margin = new(left, top, right, bottom);
            if (element.Margin.Equals(margin))
                return;
            element.Margin = margin;
            _dirty = true;
        });
    }

    public float? GetOpacity(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not { } element)
            return (float?)null;
        return (float)element.Opacity;
    });

    public void SetOpacity(string id, float opacity)
    {
        if (!float.IsFinite(opacity))
            return;
        float clamped = Math.Clamp(opacity, 0f, 1f);
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not { } element || element.Opacity.Equals((double)clamped))
                return;
            element.Opacity = clamped;
            _dirty = true;
        });
    }

    public bool IsEnabled(string id) => UiDispatcher.Invoke(() => Find(id)?.IsEnabled ?? false);

    public void SetEnabled(string id, bool enabled) => UiDispatcher.Post(() =>
    {
        if (Find(id) is { IsEnabled: var current } element && current != enabled)
        {
            element.IsEnabled = enabled;
            _dirty = true;
        }
    });

    public void SetFontSize(string id, float size)
    {
        if (!float.IsFinite(size) || size <= 0f)
            return;
        UiDispatcher.Post(() =>
        {
            switch (Find(id))
            {
                case TextBlock text when !text.FontSize.Equals(size):
                    text.FontSize = size;
                    _dirty = true;
                    break;
                case TemplatedControl control when !control.FontSize.Equals(size):
                    control.FontSize = size;
                    _dirty = true;
                    break;
            }
        });
    }

    public float? GetValue(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not RangeBase range)
            return (float?)null;
        return (float)range.Value;
    });

    public void SetValue(string id, float value)
    {
        if (!float.IsFinite(value))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not RangeBase range)
                return;
            double target = Math.Clamp(value, range.Minimum, range.Maximum);
            if (range.Value.Equals(target))
                return;
            range.Value = target;
            _dirty = true;
        });
    }

    private static bool IsLayoutSize(float size) => float.IsNaN(size) || (float.IsFinite(size) && size >= 0f);

    public bool AddElement(string parentId, string id, string kind) => UiDispatcher.Invoke(() =>
    {
        if (string.IsNullOrEmpty(id) || Find(id) is not null)
            return false;
        if (Find(parentId) is not Panel panel)
            return false;
        Shape element = kind.ToLowerInvariant() switch
        {
            "ellipse" => new Ellipse(),
            "polygon" => new Polygon(),
            _ => new Rectangle(),
        };
        element.Name = id;
        panel.Children.Add(element);
        _dirty = true;
        return true;
    });

    public bool AddImage(string parentId, string id) => UiDispatcher.Invoke(() =>
    {
        if (string.IsNullOrEmpty(id) || Find(id) is not null)
            return false;
        if (Find(parentId) is not Panel panel)
            return false;
        Border frame = new()
        {
            Name = id,
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0),
            ClipToBounds = true,
            Child = new Image { Stretch = Stretch.Uniform },
        };
        panel.Children.Add(frame);
        _dirty = true;
        return true;
    });

    public void SetImageSource(string id, string source) => UiDispatcher.Post(() =>
    {
        Control? element = Find(id);
        Image? image = element switch
        {
            Image direct => direct,
            Border { Child: Image nested } => nested,
            Panel panel => FindImage(panel),
            _ => null,
        };
        if (image is null)
            return;
        Bitmap? bitmap = LoadImage(source);
        if (ReferenceEquals(image.Source, bitmap))
            return;
        image.Source = bitmap;
        _dirty = true;
    });

    private static Image? FindImage(Panel panel)
    {
        foreach (Visual visual in panel.GetVisualDescendants())
        {
            if (visual is Image image)
                return image;
        }
        return null;
    }

    private Bitmap? LoadImage(string source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;
        string path = ProjectPaths.Resolve(_projectRoot, source);
        long stamp = 0;
        try
        {
            if (File.Exists(path))
                stamp = File.GetLastWriteTimeUtc(path).Ticks;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            stamp = 0;
        }
        if (_images.TryGetValue(path, out (long Stamp, Bitmap? Image) cached) && cached.Stamp == stamp)
            return cached.Image;
        byte[]? bytes = ProjectPaths.ReadAllBytes(_projectRoot, source);
        Bitmap? bitmap = null;
        if (bytes is not null)
        {
            try
            {
                using MemoryStream stream = new(bytes, writable: false);
                bitmap = new Bitmap(stream);
            }
            catch (Exception)
            {
                bitmap = null;
            }
        }
        cached.Image?.Dispose();
        _images[path] = (stamp, bitmap);
        return bitmap;
    }

    public void SetPoints(string id, ReadOnlySpan<float> points)
    {
        if (points.Length < 6 || (points.Length & 1) != 0)
            return;
        float[] copy = points.ToArray();
        UiDispatcher.Post(() => SetPointsCore(id, copy));
    }

    private void SetPointsCore(string id, float[] points)
    {
        if (Find(id) is not Polygon polygon)
            return;
        IList<Point>? current = polygon.Points;
        bool unchanged = current is not null && current.Count * 2 == points.Length;
        for (int index = 0; index < points.Length; index += 2)
        {
            float x = points[index];
            float y = points[index + 1];
            if (!float.IsFinite(x) || !float.IsFinite(y))
                return;
            if (unchanged && (current![index / 2].X != x || current[index / 2].Y != y))
                unchanged = false;
        }
        if (unchanged)
            return;
        AvaloniaList<Point> list = [];
        for (int index = 0; index < points.Length; index += 2)
            list.Add(new Point(points[index], points[index + 1]));
        polygon.Points = list;
        _dirty = true;
    }

    public bool RemoveElement(string id) => UiDispatcher.Invoke(() =>
    {
        if (Find(id) is not { } element)
            return false;
        switch (element.Parent)
        {
            case Panel panel:
                panel.Children.Remove(element);
                break;
            case ContentControl content when ReferenceEquals(content.Content, element):
                content.Content = null;
                break;
            case Decorator decorator when ReferenceEquals(decorator.Child, element):
                decorator.Child = null;
                break;
            default:
                return false;
        }
        _dirty = true;
        return true;
    });

    public void SetFill(string id, float red, float green, float blue, float alpha) => UiDispatcher.Post(() =>
    {
        if (Find(id) is not Shape shape)
            return;
        Color color = ColorOf(red, green, blue, alpha);
        if (shape.Fill is ISolidColorBrush current && current.Color == color)
            return;
        shape.Fill = new SolidColorBrush(color);
        _dirty = true;
    });

    public void SetStroke(string id, float red, float green, float blue, float alpha, float thickness) => UiDispatcher.Post(() =>
    {
        if (Find(id) is not Shape shape)
            return;
        Color color = ColorOf(red, green, blue, alpha);
        double strokeThickness = float.IsFinite(thickness) && thickness > 0f ? thickness : 0d;
        if (shape.Stroke is ISolidColorBrush current && current.Color == color && shape.StrokeThickness.Equals(strokeThickness))
            return;
        shape.Stroke = new SolidColorBrush(color);
        shape.StrokeThickness = strokeThickness;
        _dirty = true;
    });

    private static Color ColorOf(float red, float green, float blue, float alpha) =>
        Color.FromArgb(
            (byte)Math.Clamp(MathF.Round(alpha * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(red * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(green * 255f), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(blue * 255f), 0f, 255f));

    public void SetCornerRadius(string id, float radius)
    {
        if (!float.IsFinite(radius) || radius < 0f)
            return;
        UiDispatcher.Post(() => SetCornerRadiusCore(id, radius));
    }

    private void SetCornerRadiusCore(string id, float radius)
    {
        CornerRadius corners = new(radius);
        switch (Find(id))
        {
            case Rectangle rectangle when !rectangle.RadiusX.Equals(radius) || !rectangle.RadiusY.Equals(radius):
                rectangle.RadiusX = radius;
                rectangle.RadiusY = radius;
                break;
            case Border border when !border.CornerRadius.Equals(corners):
                border.CornerRadius = corners;
                break;
            case TemplatedControl control when !control.CornerRadius.Equals(corners):
                control.CornerRadius = corners;
                break;
            default:
                return;
        }
        _dirty = true;
    }

    public void SetRotation(string id, float degrees)
    {
        if (!float.IsFinite(degrees))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not { } element)
                return;
            if (element.RenderTransform is RotateTransform current && current.Angle.Equals(degrees))
                return;
            element.RenderTransformOrigin = RelativePoint.Center;
            element.RenderTransform = new RotateTransform(degrees);
            _dirty = true;
        });
    }

    public void SetScale(string id, float scaleX, float scaleY)
    {
        if (!float.IsFinite(scaleX) || !float.IsFinite(scaleY))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not { } element)
                return;
            if (element.RenderTransform is ScaleTransform current
                && current.ScaleX.Equals(scaleX) && current.ScaleY.Equals(scaleY))
                return;
            element.RenderTransformOrigin = RelativePoint.Center;
            element.RenderTransform = new ScaleTransform(scaleX, scaleY);
            _dirty = true;
        });
    }

    public void SetPathData(string id, string data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return;
        UiDispatcher.Post(() =>
        {
            if (Find(id) is not Avalonia.Controls.Shapes.Path path)
                return;
            try
            {
                path.Data = Geometry.Parse(data);
                _dirty = true;
            }
            catch (FormatException)
            {
            }
        });
    }

    private Control? Find(string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        if (_root.Name == id)
            return _root;
        foreach (ILogical element in _root.GetLogicalDescendants())
        {
            if (element is Control control && control.Name == id)
                return control;
        }
        foreach (Visual visual in _root.GetVisualDescendants())
        {
            if (visual is Control control && control.Name == id)
                return control;
        }
        return null;
    }
}
