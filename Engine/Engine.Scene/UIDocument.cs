namespace Engine.Scene;

public interface IUIDocumentBackend
{
    bool HasElement(string id);
    string? GetText(string id);
    void SetText(string id, string value);
    void SetVisible(string id, bool visible);
    bool IsVisible(string id);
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
}
