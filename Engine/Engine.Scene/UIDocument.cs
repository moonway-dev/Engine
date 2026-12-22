using System.Collections;

namespace Engine.Scene;

public interface IUIDocumentBackend
{
    bool HasElement(string id);
    string? GetText(string id);
    void SetText(string id, string value);
    void SetItemsSource(string id, IEnumerable? items);
    void SetVisible(string id, bool visible);
    bool IsVisible(string id);
    float? GetWidth(string id);
    float? GetHeight(string id);
    float? GetActualWidth(string id);
    float? GetActualHeight(string id);
    void SetWidth(string id, float width);
    void SetHeight(string id, float height);
    void SetSize(string id, float width, float height);
    void SetPosition(string id, float x, float y);
    void SetMargin(string id, float left, float top, float right, float bottom);
    float? GetOpacity(string id);
    void SetOpacity(string id, float opacity);
    bool IsEnabled(string id);
    void SetEnabled(string id, bool enabled);
    void SetFontSize(string id, float size);
    float? GetValue(string id);
    void SetValue(string id, float value);
    bool AddElement(string parentId, string id, string kind);
    bool AddImage(string parentId, string id);
    void SetImageSource(string id, string source);
    bool RemoveElement(string id);
    void SetFill(string id, float red, float green, float blue, float alpha);
    void SetStroke(string id, float red, float green, float blue, float alpha, float thickness);
    void SetCornerRadius(string id, float radius);
    void SetRotation(string id, float degrees);
    void SetScale(string id, float scaleX, float scaleY);
    void SetPathData(string id, string data);
    void SetPoints(string id, ReadOnlySpan<float> points);
    void RequestSmoothFrames(float seconds);
    bool SmoothFramesRequested { get; }
    bool HasPointer { get; }
    float PointerX { get; }
    float PointerY { get; }
    bool PointerDown { get; }
}

[InspectorTooltip("XAML file path relative to the project folder. Drag a .xaml asset from the project browser here.")]
[InspectorCategory("UI", Order = 60)]
public sealed class UIDocument : Component
{
    private IUIDocumentBackend? _backend;

    [SceneIgnore]
    [InspectorHidden]
    public int BackendRevision { get; private set; }

    [InspectorTooltip("XAML file path relative to the project folder. Drag a .xaml asset from the project browser here.")]
    [InspectorAssetDrop("Xaml")]
    public string XamlSource { get; set; } = "Ui/HUD.xaml";

    [InspectorAssetDrop("PanelSettings")]
    public AssetReference PanelSettings { get; set; }

    [InspectorTooltip("Draw order between multiple UI documents. Higher values draw on top.")]
    [InspectorRange(0, 100)]
    public int SortOrder { get; set; }

    internal IUIDocumentBackend? Backend
    {
        get => _backend;
        set
        {
            if (ReferenceEquals(_backend, value))
                return;
            _backend = value;
            BackendRevision++;
        }
    }

    public bool HasElement(string id) => _backend?.HasElement(id) ?? false;

    public string? GetText(string id) => _backend?.GetText(id);

    public void SetText(string id, string value) => _backend?.SetText(id, value);

    public void SetItemsSource(string id, IEnumerable? items) => _backend?.SetItemsSource(id, items);

    public void SetVisible(string id, bool visible) => _backend?.SetVisible(id, visible);

    public bool IsVisible(string id) => _backend?.IsVisible(id) ?? false;

    public float? GetWidth(string id) => _backend?.GetWidth(id);

    public float? GetHeight(string id) => _backend?.GetHeight(id);

    public float? GetActualWidth(string id) => _backend?.GetActualWidth(id);

    public float? GetActualHeight(string id) => _backend?.GetActualHeight(id);

    public void SetWidth(string id, float width) => _backend?.SetWidth(id, width);

    public void SetHeight(string id, float height) => _backend?.SetHeight(id, height);

    public void SetSize(string id, float width, float height) => _backend?.SetSize(id, width, height);

    public void SetPosition(string id, float x, float y) => _backend?.SetPosition(id, x, y);

    public void SetMargin(string id, float left, float top, float right, float bottom) => _backend?.SetMargin(id, left, top, right, bottom);

    public float? GetOpacity(string id) => _backend?.GetOpacity(id);

    public void SetOpacity(string id, float opacity) => _backend?.SetOpacity(id, opacity);

    public bool IsEnabled(string id) => _backend?.IsEnabled(id) ?? false;

    public void SetEnabled(string id, bool enabled) => _backend?.SetEnabled(id, enabled);

    public void SetFontSize(string id, float size) => _backend?.SetFontSize(id, size);

    public float? GetValue(string id) => _backend?.GetValue(id);

    public void SetValue(string id, float value) => _backend?.SetValue(id, value);

    public bool AddRect(string parentId, string id) => _backend?.AddElement(parentId, id, "rect") ?? false;

    public bool AddEllipse(string parentId, string id) => _backend?.AddElement(parentId, id, "ellipse") ?? false;

    public bool AddPolygon(string parentId, string id) => _backend?.AddElement(parentId, id, "polygon") ?? false;

    public bool AddImage(string parentId, string id) => _backend?.AddImage(parentId, id) ?? false;

    public void SetImageSource(string id, string source) => _backend?.SetImageSource(id, source);

    public bool RemoveElement(string id) => _backend?.RemoveElement(id) ?? false;

    public void SetFill(string id, float red, float green, float blue, float alpha = 1f) =>
        _backend?.SetFill(id, red, green, blue, alpha);

    public void SetStroke(string id, float red, float green, float blue, float alpha, float thickness) =>
        _backend?.SetStroke(id, red, green, blue, alpha, thickness);

    public void SetCornerRadius(string id, float radius) => _backend?.SetCornerRadius(id, radius);

    public void SetRotation(string id, float degrees) => _backend?.SetRotation(id, degrees);

    public void SetScale(string id, float scaleX, float scaleY) => _backend?.SetScale(id, scaleX, scaleY);

    public void SetPathData(string id, string data) => _backend?.SetPathData(id, data);

    public void SetPoints(string id, ReadOnlySpan<float> points) => _backend?.SetPoints(id, points);

    public void RequestSmoothFrames(float seconds = 0.5f) => _backend?.RequestSmoothFrames(seconds);

    public bool HasPointer => _backend?.HasPointer ?? false;

    public float PointerX => _backend?.PointerX ?? 0f;

    public float PointerY => _backend?.PointerY ?? 0f;

    public bool PointerDown => _backend?.PointerDown ?? false;
}
