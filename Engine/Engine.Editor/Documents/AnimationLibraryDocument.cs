using System.Text.Json;
using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Commands;
using Engine.Scene;

namespace Engine.Editor.Documents;

public sealed class AnimationLibraryDocument : IEditorObject, IDisposable
{
    bool IEditorObject.AllowsSceneEditing => true;
    void IEditorObject.Save() => Save();

    private readonly AnimationLibraryAssetStore _store;
    private AnimationLibraryAsset _asset;
    private string _diskContent;
    private bool _disposed;

    public AnimationLibraryDocument(AnimationLibraryAssetStore store, AssetReference reference)
    {
        _store = store;
        Reference = store.GetReference(store.ResolvePath(reference));
        _asset = store.Load(Reference);
        _diskContent = Read();
        History.Changed += OnChanged;
    }

    public AssetReference Reference { get; }

    public string Path => _store.ResolvePath(Reference);

    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path) + (IsDirty ? "*" : string.Empty);

    public CommandHistory History { get; } = new();

    public bool IsDirty => !History.IsAtSavePoint;

    public bool HasExternalConflict { get; private set; }

    public AnimationLibraryAsset Working => _asset;

    public int SelectedLayer { get; set; }

    public string SelectedNode { get; set; } = string.Empty;

    public event EventHandler? Changed;

    public void SelectLayer(int index) => SelectedLayer = Math.Clamp(index, 0, Math.Max(0, LayerCount - 1));

    public int LayerCount => 1 + _asset.Layers.Length;

    public AnimationGraph? LayerGraph(int index) => index <= 0 ? _asset.Graph : index - 1 < _asset.Layers.Length ? _asset.Layers[index - 1].Graph : null;

    public AnimationLibraryLayer? Layer(int index) => index > 0 && index - 1 < _asset.Layers.Length ? _asset.Layers[index - 1] : null;

    public string LayerName(int index) => index <= 0 ? _asset.Name : Layer(index)?.Name ?? string.Empty;

    public void EditGraph(int layer, string label, Action<AnimationGraph> edit)
    {
        Edit(label, asset =>
        {
            AnimationGraph graph = layer <= 0
                ? asset.Graph ??= new AnimationGraph()
                : asset.Layers[layer - 1].Graph ??= new AnimationGraph();
            edit(graph);
        });
    }

    public void SetLayerGraph(int index, Action<AnimationGraph> edit) => EditGraph(index, "Graph", edit);

    public void Edit(string label, Action<AnimationLibraryAsset> edit, bool allowMerge = false)
    {
        AnimationLibraryAsset before = _asset.Clone();
        AnimationLibraryAsset after = before.Clone();
        edit(after);
        after.Validate();
        if (Serialize(before) == Serialize(after))
            return;
        History.Execute(new PropertyCommand<AnimationLibraryAsset>(label, (Reference.Key, label),
            () => _asset.Clone(), ApplyAsset, before, after), allowMerge);
    }

    public void PushSnapshot(string label, AnimationLibraryAsset before)
    {
        AnimationLibraryAsset after = _asset.Clone();
        if (Serialize(before) == Serialize(after))
            return;
        History.Execute(new PropertyCommand<AnimationLibraryAsset>(label, (Reference.Key, label),
            () => _asset.Clone(), ApplyAsset, before, after), false);
    }

    public AnimationLibraryAsset Snapshot() => _asset.Clone();

    private void ApplyAsset(AnimationLibraryAsset asset)
    {
        _asset = asset;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Save(bool overwriteExternal = false)
    {
        if (HasExternalConflict && !overwriteExternal)
            return;
        _store.Save(Reference, _asset);
        _diskContent = Read();
        HasExternalConflict = false;
        History.MarkSavePoint();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Reload()
    {
        ApplyAsset(_store.Load(Reference));
        _diskContent = Read();
        HasExternalConflict = false;
        History.Reset();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Refresh()
    {
        try
        {
            string content = Read();
            if (content == _diskContent)
                return;
            HasExternalConflict = IsDirty;
            if (!IsDirty)
                Reload();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string Read()
    {
        try
        {
            return File.Exists(Path) ? File.ReadAllText(Path) : string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    private static string Serialize(AnimationLibraryAsset asset) =>
        JsonSerializer.Serialize(asset, AnimationLibraryAsset.JsonOptions);

    private void OnChanged(object? sender, EventArgs args) => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        History.Changed -= OnChanged;
    }
}
