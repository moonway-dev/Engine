namespace Engine.Scene;

public interface IUIDocumentBackend
{
    bool HasElement(string id);
    string? GetText(string id);
    void SetText(string id, string value);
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
}

[InspectorTooltip("Renders a XAML document from the project UI folder and exposes its elements to scripts by id.")]
public sealed class UIDocument : Component
{
    private IUIDocumentBackend? _backend;

    [InspectorTooltip("XAML file path relative to the project folder. Drag a .xaml asset from the project browser here.")]
    [InspectorAssetDrop("Xaml")]
    public string XamlSource { get; set; } = "Ui/HUD.xaml";

    [InspectorTooltip("Draw order between multiple UI documents. Higher values draw on top.")]
    [InspectorRange(0, 100)]
    public int SortOrder { get; set; }

    internal IUIDocumentBackend? Backend
    {
        get => _backend;
        set => _backend = value;
    }

    public bool HasElement(string id) => _backend?.HasElement(id) ?? false;

    public string? GetText(string id) => _backend?.GetText(id);

    public void SetText(string id, string value) => _backend?.SetText(id, value);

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
}
