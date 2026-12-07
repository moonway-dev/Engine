using Engine.Editor.Commands;
using Engine.Editor.Panels;
using Engine.Scripting;

namespace Engine.Editor.Documents;

internal sealed class InputActionsDocument : IEditorObject
{
    void IEditorObject.DrawInspector(EditorContext context) => InputActionsInspector.Draw(this);

    private Dictionary<string, string[]> _actions;

    public InputActionsDocument(string path)
    {
        Path = path;
        InputActionAsset asset = InputActionAsset.Load(path);
        _actions = asset.ActionNames.ToDictionary(name => name, asset.GetBindings, StringComparer.OrdinalIgnoreCase);
    }

    public string Path { get; }
    public string Title => System.IO.Path.GetFileName(Path) + (IsDirty ? "*" : string.Empty);
    public CommandHistory History { get; } = new();
    public bool IsDirty => !History.IsAtSavePoint;
    public IReadOnlyDictionary<string, string[]> Actions => _actions;

    public void Edit(Action<Dictionary<string, string[]>> change)
    {
        Dictionary<string, string[]> next = new(_actions, StringComparer.OrdinalIgnoreCase);
        change(next);
        History.Execute(new PropertyCommand<Dictionary<string, string[]>>("Edit Input Actions", Path,
            () => _actions, value => _actions = value, next), allowMerge: false);
    }

    public void Save()
    {
        string temporary = $"{Path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, InputActionAsset.Serialize(_actions));
            File.Move(temporary, Path, overwrite: true);
            History.MarkSavePoint();
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
