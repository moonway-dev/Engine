using Camera = Engine.Rendering.Camera;
using Light = Engine.Rendering.Light;
using Engine.Assets;
using Engine.Rendering;
using Engine.Editor.Commands;
using Engine.Editor.Documents;
using Engine.Scene;
using Engine.Mathematics;

namespace Engine.Editor;

public sealed class EditorContext : IDisposable
{
    private bool _disposed;

    public SceneDocument Document { get; }

    private readonly HashSet<IEditorObject> _editorObjects = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, MaterialDocument> _materials = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AnimationClipDocument> _clips = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AnimationLibraryDocument> _libraries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InputActionsDocument> _inputActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PanelSettingsDocument> _panels = new(StringComparer.OrdinalIgnoreCase);

    public MaterialAssetStore Materials { get; }
    public AnimationClipAssetStore Clips { get; }
    public AnimationLibraryAssetStore Libraries { get; }
    public AssetDatabase? ModelAssets { get; set; }
    internal RendererModule? TerrainRenderer { get; set; }
    public IEditorObject? SelectedEditorObject { get; private set; }
    public MaterialDocument? SelectedMaterial => SelectedEditorObject as MaterialDocument;
    public AnimationClipDocument? SelectedClip => SelectedEditorObject as AnimationClipDocument;
    public AnimationLibraryDocument? SelectedLibrary => SelectedEditorObject as AnimationLibraryDocument;
    internal bool CanEditSceneSelection => SelectedEditorObject?.AllowsSceneEditing ?? true;
    public CommandHistory History => SelectedEditorObject?.History ?? Document.History;
    public string ActiveTitle => SelectedEditorObject?.Title ?? Document.Title;
    public string? Error { get; set; }
    public bool ShowColliderGizmos { get; set; }
    public bool Undo() => History.Undo();
    public bool Redo() => History.Redo();

    public void SaveActive()
    {
        if (SelectedEditorObject is { } editorObject)
            editorObject.Save();
        else
            Document.Save();
    }

    public void SaveAll()
    {
        foreach (IEditorObject editorObject in _editorObjects.Where(value => !value.History.IsAtSavePoint))
            editorObject.Save();
        if (Document.IsDirty)
            Document.Save();
    }

    public void SelectMaterial(AssetReference reference)
    {
        AssetReference canonical = Materials.GetReference(Materials.ResolvePath(reference));
        if (!_materials.TryGetValue(canonical.Key, out MaterialDocument? document))
        {
            document = new MaterialDocument(Materials, canonical);
            _materials.Add(canonical.Key, document);
        }
        SelectEditorObject(document);
    }

    public void SelectClip(AssetReference reference)
    {
        AssetReference canonical = Clips.GetReference(Clips.ResolvePath(reference));
        if (!_clips.TryGetValue(canonical.Key, out AnimationClipDocument? document))
        {
            document = new AnimationClipDocument(Clips, canonical);
            _clips.Add(canonical.Key, document);
        }
        SelectEditorObject(document);
    }

    public void SelectLibrary(AssetReference reference)
    {
        AssetReference canonical = Libraries.GetReference(Libraries.ResolvePath(reference));
        if (!_libraries.TryGetValue(canonical.Key, out AnimationLibraryDocument? document))
        {
            document = new AnimationLibraryDocument(Libraries, canonical);
            _libraries.Add(canonical.Key, document);
        }
        SelectEditorObject(document);
    }

    public void SelectScene() => SelectEditorObject(null);

    public void SelectEditorObject(IEditorObject? editorObject)
    {
        History.EndMergeGroup();
        SelectedEditorObject = editorObject;
        if (editorObject is not null)
            _editorObjects.Add(editorObject);
    }

    internal void SelectInputActions(string path)
    {
        string fullPath = Materials.ResolvePath(path);
        if (!_inputActions.TryGetValue(fullPath, out InputActionsDocument? document))
        {
            document = new InputActionsDocument(fullPath);
            _inputActions.Add(fullPath, document);
        }
        SelectEditorObject(document);
    }

    internal void SelectPanelSettings(AssetReference reference)
    {
        string path = Materials.ResolvePath(reference);
        if (!_panels.TryGetValue(path, out PanelSettingsDocument? document))
        {
            document = new PanelSettingsDocument(path);
            _panels.Add(path, document);
        }
        SelectEditorObject(document);
    }

    public void RefreshLibraries()
    {
        Libraries.Refresh();
        foreach (AnimationLibraryDocument document in _libraries.Values)
            document.Refresh();
    }

    public AssetReference CreateAnimationLibrary(string path, AnimationLibraryAsset asset, bool select = true)
    {
        AssetReference reference = Libraries.Create(path, asset);
        if (select)
            SelectLibrary(reference);
        return reference;
    }

    public void RefreshMaterials()
    {
        Materials.Refresh();
        foreach (MaterialDocument document in _materials.Values)
            document.Refresh();
    }

    public void RefreshClips()
    {
        Clips.Refresh();
        foreach (AnimationClipDocument document in _clips.Values)
            document.Refresh();
    }

    public AssetReference CreateMaterial(string path, AssetReference parent = default, MaterialProperties? properties = null)
    {
        MaterialAsset asset = new() { Parent = parent };
        if (properties is not null)
            foreach (string name in MaterialSchema.PropertyNames)
            {
                object? value = typeof(MaterialProperties).GetProperty(name)!.GetValue(properties);
                asset.SetOverride(name, value);
            }
        AssetReference reference = Materials.Create(path, asset);
        SelectMaterial(reference);
        return reference;
    }

    public void AssignMaterial(Guid componentId, AssetReference reference)
    {
        MeshRenderer Resolve() => Document.Scene.FindComponentById(componentId) as MeshRenderer
            ?? throw new InvalidOperationException("Mesh renderer no longer exists.");
        AssetReference value = reference.IsEmpty ? reference : Materials.GetReference(Materials.ResolvePath(reference));
        Document.Execute(new PropertyCommand<AssetReference>("Assign Material", (componentId, "MaterialAsset"),
            () => Resolve().MaterialAsset, next => Resolve().MaterialAsset = next, Resolve().MaterialAsset, value), false);
    }

    public HierarchyCommands Hierarchy { get; }

    public TransformMode TransformMode { get; set; } = TransformMode.Translate;

    public TransformSpace TransformSpace { get; set; } = TransformSpace.Local;

    public const float MinimumScaleMagnitude = 0.01f;

    public static Vector3 ClampScale(Vector3 scale) => new(
        ClampScaleComponent(scale.X),
        ClampScaleComponent(scale.Y),
        ClampScaleComponent(scale.Z));

    private static float ClampScaleComponent(float value)
    {
        if (!float.IsFinite(value))
            return value < 0f ? -MinimumScaleMagnitude : MinimumScaleMagnitude;
        if (MathF.Abs(value) >= MinimumScaleMagnitude)
            return value;
        return value < 0f ? -MinimumScaleMagnitude : MinimumScaleMagnitude;
    }

    public string AssetsRoot { get; }
    internal Engine.Audio.AudioModule? Audio { get; init; }

    public EditorContext(SceneDocument document, string assetsRoot, MaterialAssetStore? materials = null)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        AssetsRoot = materials?.Catalog.RootDirectory ?? Path.GetFullPath(assetsRoot ?? throw new ArgumentNullException(nameof(assetsRoot)));
        Materials = materials ?? new MaterialAssetStore(AssetsRoot);
        Clips = materials is not null ? new AnimationClipAssetStore(materials.Catalog) : new AnimationClipAssetStore(AssetsRoot);
        Libraries = materials is not null ? new AnimationLibraryAssetStore(materials.Catalog) : new AnimationLibraryAssetStore(AssetsRoot);
        Hierarchy = new HierarchyCommands(document);
        Document.SelectionChanged += OnSceneSelectionChanged;
        Document.SceneChanged += OnSceneChanged;
    }

    private void OnSceneSelectionChanged(object? sender, EventArgs args) => SelectScene();
    private void OnSceneChanged(object? sender, SceneChangedEventArgs args) => SelectScene();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Document.SelectionChanged -= OnSceneSelectionChanged;
        Document.SceneChanged -= OnSceneChanged;
        foreach (MaterialDocument document in _materials.Values)
            document.Dispose();
        foreach (AnimationClipDocument clip in _clips.Values)
            clip.Dispose();
        foreach (AnimationLibraryDocument library in _libraries.Values)
            library.Dispose();
        Document.Dispose();
    }
}

public enum TransformMode
{
    Translate,
    Rotate,
    Scale,
}
