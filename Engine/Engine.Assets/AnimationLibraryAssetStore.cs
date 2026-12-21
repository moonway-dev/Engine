using System.Text.Json;
using Engine.Animation;
using Engine.Core;
using Engine.Scene;

namespace Engine.Assets;

public sealed class AnimationLibraryAssetStore
{
    private sealed record Document(AnimationLibraryAsset Asset, string Content, long Revision);
    private readonly Dictionary<string, Document> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _diagnostics = [];
    private DateTime _nextRefresh;
    private long _revision;

    public AnimationLibraryAssetStore(string assetsRoot) : this(new AssetCatalog(assetsRoot)) { }

    public AnimationLibraryAssetStore(AssetCatalog catalog)
    {
        Catalog = catalog;
        Catalog.Diagnostic += Report;
    }

    public AssetCatalog Catalog { get; }
    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromMilliseconds(250);
    public IReadOnlyList<string> Diagnostics => _diagnostics;
    public event Action<string>? Diagnostic;

    public AssetReference GetReference(string path) => Catalog.GetReference(path);

    public string ResolvePath(AssetReference reference) => Catalog.ResolvePath(reference);

    public AnimationLibraryAsset Load(AssetReference reference)
    {
        Refresh();
        return GetDocument(Key(reference)).Asset.Clone();
    }

    public AssetReference Create(string path, AnimationLibraryAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        asset.Validate();
        string fullPath = Catalog.Contain(path);
        if (File.Exists(fullPath))
            throw new IOException($"Asset '{path}' already exists.");
        WriteAtomic(fullPath, asset);
        AssetReference reference = Catalog.GetReference(fullPath);
        UpdateDocument(reference.Key, asset);
        return reference;
    }

    public void Save(AssetReference reference, AnimationLibraryAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        asset.Validate();
        string key = Key(reference);
        WriteAtomic(Catalog.ResolvePath(key), asset);
        UpdateDocument(key, asset);
    }

    public bool Exists(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            if (path.StartsWith("guid:", StringComparison.OrdinalIgnoreCase))
                return File.Exists(Catalog.ResolvePath(new AssetReference(path)));
            return File.Exists(Catalog.Contain(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    public void Refresh()
    {
        if (VirtualFileSystem.IsMounted)
            return;
        DateTime now = DateTime.UtcNow;
        if (now < _nextRefresh)
            return;
        _diagnostics.Clear();
        bool refreshedCatalog = false;
        foreach (string key in _documents.Keys.ToArray())
        {
            try
            {
                string path = Catalog.ResolvePath(key);
                if (!File.Exists(path) && !refreshedCatalog)
                {
                    refreshedCatalog = true;
                    Catalog.RefreshForMissingAsset();
                    path = Catalog.ResolvePath(key);
                }
                string content = VirtualFileSystem.ReadAllText(path);
                if (content == _documents[key].Content)
                    continue;
                _documents[key] = new Document(Deserialize(content), content, ++_revision);
            }
            catch (Exception exception) when (IsAssetError(exception))
            {
                Report($"Animation library '{key}': {exception.Message}");
            }
        }
        _nextRefresh = DateTime.UtcNow + RefreshInterval;
    }

    public AnimationLibraryAsset? Resolve(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        try
        {
            return Load(new AssetReference(reference));
        }
        catch (Exception exception) when (IsAssetError(exception))
        {
            Report($"Animation library '{reference}': {exception.Message}");
            return null;
        }
    }

    private Document GetDocument(string key)
    {
        if (_documents.TryGetValue(key, out Document? document))
            return document;
        string content = VirtualFileSystem.ReadAllText(Catalog.ResolvePath(key));
        document = new Document(Deserialize(content), content, ++_revision);
        _documents[key] = document;
        return document;
    }

    private string Key(AssetReference reference)
    {
        if (reference.Key?.StartsWith("guid:", StringComparison.OrdinalIgnoreCase) == true && Guid.TryParse(reference.Key[5..], out Guid id))
            return "guid:" + id.ToString("N");
        return Catalog.GetReference(Catalog.ResolvePath(reference)).Key;
    }

    private void UpdateDocument(string key, AnimationLibraryAsset asset)
    {
        _documents[key] = new Document(asset.Clone(), JsonSerializer.Serialize(asset, AnimationAssetJsonContext.Library.AnimationLibraryAsset), ++_revision);
    }

    private static AnimationLibraryAsset Deserialize(string content)
    {
        AnimationLibraryAsset asset = JsonSerializer.Deserialize(content, AnimationAssetJsonContext.Library.AnimationLibraryAsset)
            ?? throw new InvalidDataException("Animation library document is null.");
        asset.Validate();
        return asset;
    }

    private static void WriteAtomic(string path, AnimationLibraryAsset asset)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(asset, AnimationAssetJsonContext.Library.AnimationLibraryAsset));
            File.Move(temporary, path, true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static bool IsAssetError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or ArgumentException or InvalidOperationException;

    private void Report(string message)
    {
        if (_diagnostics.Contains(message))
            return;
        _diagnostics.Add(message);
        Diagnostic?.Invoke(message);
    }
}
